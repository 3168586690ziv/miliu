// ProbeService.cs — 双腿合并编排 + HLS/DASH 画质解析（对齐 RDHybridPageProbe / RDManifestParser / RDQualityTier 语义）
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Miliu.Infra;
using Miliu.Policy;

namespace Miliu.Probe;

public sealed class ProbeService
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        UseProxy = true,
    });

    static ProbeService()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
        Http.Timeout = TimeSpan.FromSeconds(20);
    }

    private readonly StaticProbe _static = new();
    private readonly DynamicProbe _dynamic;

    public ProbeService(DynamicProbe dynamic) => _dynamic = dynamic;

    public async Task<ProbeResult> ProbeAsync(string url, CancellationToken ct)
    {
        var result = new ProbeResult { InputUrl = url };
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // ── 边界先行：文本阶段 URL 策略 ──
        var textDecision = UrlPolicy.EvaluateTextUrl(url);
        if (!textDecision.Allowed)
        {
            result.Status = "BLOCKED";
            result.Reason = textDecision.UserMessage;
            RdLog.Warn("probe", $"BLOCKED {url} :: {textDecision.Verdict}");
            return result;
        }

        // ── 静态腿 ──
        List<MediaCandidate> merged = new();
        string? pageHtml = null, baseUrl = url;
        try
        {
            var st = await _static.FetchWithPolicyAsync(url, ct);
            result.StaticMs = sw.ElapsedMilliseconds;
            if (st.Ok)
            {
                baseUrl = st.FinalUrl!;
                result.FinalUrl = st.FinalUrl!;
                pageHtml = st.Html;
                merged.AddRange(_static.Scan(pageHtml!, baseUrl, result.FinalUrl));
                RdLog.Info("probe", $"静态腿 {url} -> {merged.Count} 候选");
            }
            else
            {
                RdLog.Warn("probe", $"静态腿失败 {url} :: {st.Error}");
            }
        }
        catch (Exception ex)
        {
            RdLog.Warn("probe", $"静态腿异常 {url} :: {ex.GetType().Name}: {ex.Message}");
        }

        // ── 动态腿（WebView2 离屏）──
        try
        {
            var dyn = await _dynamic.ProbeAsync(url, ct);
            result.DynamicMs = dyn.NavMs;
            if (dyn.Ok)
            {
                if (string.IsNullOrEmpty(result.FinalUrl)) result.FinalUrl = dyn.FinalUrl ?? "";
                baseUrl = string.IsNullOrEmpty(result.FinalUrl) ? baseUrl : result.FinalUrl;
            }
            foreach (var raw in dyn.MediaUrls)
            {
                string abs;
                try
                {
                    var u = raw.Replace("\\/", "/");
                    abs = u.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? new Uri(u).AbsoluteUri
                        : new Uri(new Uri(baseUrl), u).AbsoluteUri;
                }
                catch { continue; }
                if (!UrlPolicy.EvaluateTextUrl(abs).Allowed) continue;
                var noFrag = abs.Split('#')[0];
                var ext = StaticProbe.PathExtensionOf(noFrag);
                if (ext.Length == 0) continue;
                if (MediaExt.KindOf(ext) == "Unknown") continue;   // 只保留已知媒体类型（防 html/js/字体混入）
                if (merged.Any(m => m.Url == noFrag))
                {
                    var hit = merged.First(m => m.Url == noFrag);
                    if (hit.Source.Length < 4) hit.Source += "+dyn";
                    continue;
                }
                merged.Add(new MediaCandidate { Url = noFrag, Ext = ext, Kind = MediaExt.KindOf(ext), Source = "dyn" });
            }
            RdLog.Info("probe", $"动态腿 {url} -> 合并后 {merged.Count} 候选");
        }
        catch (Exception ex)
        {
            RdLog.Warn("probe", $"动态腿异常 {url} :: {ex.GetType().Name}: {ex.Message}");
        }

        // ── 画质富化：master manifest 拉取（≤5 个，逐个 10s）──
        var manifests = merged.Where(m => m.Kind == "Manifest").Take(5).ToList();
        foreach (var man in manifests)
        {
            try
            {
                var fetch = await _static.FetchViaAsync(man.Url, result.FinalUrl, ct);
                if (fetch.Ok && fetch.Html != null)
                    EnrichManifest(man, fetch.Html, man.Url);
                else
                    RdLog.Warn("probe", $"manifest 拉取失败 {man.Url} :: {fetch.Error}");
            }
            catch (Exception ex)
            {
                RdLog.Warn("probe", $"manifest 拉取失败 {man.Url} :: {ex.Message}");
            }
        }

        merged = merged
            .OrderByDescending(c => c.Tiers.Count)
            .ThenByDescending(c => c.Kind == "Manifest" ? 2 : c.Kind == "Video" ? 1 : 0)
            .ToList();

        result.Candidates = merged;
        result.Status = merged.Count > 0 ? "OK" : "FAILED";
        if (merged.Count == 0) result.Reason = "未发现媒体资源";
        if (string.IsNullOrEmpty(result.Title) && pageHtml != null)
            result.Title = StaticProbe.ExtractTitle(pageHtml);
        RdLog.Info("probe", $"完成 {url} 状态={result.Status} 候选={merged.Count} 总耗时={sw.ElapsedMilliseconds}ms");
        return result;
    }

    /// 解析 master playlist / MPD：画质档位、AES-128、DRM（METHOD=NONE 不误报）。
    private static void EnrichManifest(MediaCandidate man, string body, string manifestUrl)
    {
        if (man.Ext == "m3u8")
        {
            var variants = new List<QualityVariant>();
            var lines = body.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
                {
                    var res = Regex.Match(line, @"RESOLUTION=(\d+)x(\d+)", RegexOptions.IgnoreCase);
                    var bw = Regex.Match(line, @"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase);
                    var uri = lines.Skip(i + 1).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#'))?.Trim();
                    if (uri != null)
                    {
                        var abs = uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            ? uri : new Uri(new Uri(manifestUrl), uri).AbsoluteUri;
                        variants.Add(new QualityVariant(
                            res.Success ? int.Parse(res.Groups[1].Value) : 0,
                            res.Success ? int.Parse(res.Groups[2].Value) : 0,
                            bw.Success ? long.Parse(bw.Groups[1].Value) : 0, abs));
                    }
                }
                // AES-128 显式加密（KEYFORMAT 默认 identity；FairPlay 属 DRM）
                var key = Regex.Match(line, @"#EXT-X-KEY:METHOD=([A-Za-z0-9-]+)", RegexOptions.IgnoreCase);
                if (key.Success)
                {
                    if (key.Groups[1].Value.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
                        man.Encrypted = true;
                    if (key.Groups[1].Value.Equals("SAMPLE-AES", StringComparison.OrdinalIgnoreCase))
                        man.Drm = true;   // SAMPLE-AES 常伴随 FairPlay
                    // METHOD=NONE：HLS 标准的「明确不加密」，不误报
                }
                if (line.Contains("KEYFORMAT=", StringComparison.OrdinalIgnoreCase) &&
                    line.Contains("com.apple.streamingkeydelivery", StringComparison.OrdinalIgnoreCase))
                    man.Drm = true;
            }
            man.Variants = variants
                .OrderByDescending(v => v.Height)
                .ThenByDescending(v => v.Bandwidth)
                .ToList();
            man.Tiers = man.Variants.Select(v => TierOf(v.Height)).Distinct().ToList();
        }
        else if (man.Ext == "mpd")
        {
            var variants = new List<QualityVariant>();
            foreach (Match m in Regex.Matches(body,
                @"<Representation\b[^>]*>(?:(?!</Representation>).)*?</Representation>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                var seg = m.Value;
                var h = Regex.Match(seg, @"(?:height=""(\d+)""|<Height>(\d+)</Height>)", RegexOptions.IgnoreCase);
                var w = Regex.Match(seg, @"(?:width=""(\d+)""|<Width>(\d+)</Width>)", RegexOptions.IgnoreCase);
                var bw = Regex.Match(seg, @"bandwidth=""(\d+)""", RegexOptions.IgnoreCase);
                if (h.Success)
                    variants.Add(new QualityVariant(
                        w.Success ? int.Parse(w.Groups[1].Value) : 0,
                        int.Parse(h.Groups[1].Value),
                        bw.Success ? long.Parse(bw.Groups[1].Value) : 0, manifestUrl));
            }
            if (body.Contains("ContentProtection", StringComparison.OrdinalIgnoreCase)) man.Drm = true;
            man.Variants = variants.OrderByDescending(v => v.Height).ToList();
            man.Tiers = man.Variants.Select(v => TierOf(v.Height)).Distinct().ToList();
        }
    }

    /// 六档画质映射（360p / 480p / 720p / 1080p / 1440p / 2160p）。
    public static string TierOf(int height) => height switch
    {
        >= 2000 => "2160p",
        >= 1300 => "1440p",
        >= 900 => "1080p",
        >= 650 => "720p",
        >= 450 => "480p",
        _ => "360p",
    };
}
