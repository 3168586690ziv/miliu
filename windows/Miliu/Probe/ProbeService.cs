// ProbeService.cs — 双腿合并编排 + HLS/DASH 画质解析（对齐 RDHybridPageProbe / RDManifestParser / RDQualityTier 语义）
using System.Net;
using System.Net.Http;
using System.IO;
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

        // ── X（推特）专用通道 ──
        // 匿名抓 x.com 只能拿到要求 JavaScript 的通用壳页，媒体地址只出现在登录后的页面请求里。
        // 先走公开解析（不携带任何登录态）；公开解析拿不到媒体且本机确有 X 登录态时，
        // 再放行给下面通用的静态腿 + 已登录 WebView2 动态腿，兼顾仅登录可见的内容。
        XResolveResult? xMiss = null;
        var isXUrl = XResolver.TryParse(url, out var xRef);
        if (isXUrl)
        {
            var xr = await XResolver.ResolveAsync(xRef, ct);
            if (xr.Candidates.Count > 0)
            {
                result.Status = "OK";
                result.FinalUrl = url;
                result.Title = xr.Title;
                result.Candidates = xr.Candidates.ToList();
                result.Reason = null;
                RdLog.Info("probe", $"X 公开解析 {url} → 候选 {result.Candidates.Count}（视频档位与图片已规范化）");
                return result;
            }
            xMiss = xr;
            bool hasXSession = false;
            try { hasXSession = await _dynamic.HasXSessionAsync(ct); }
            catch (Exception ex) { RdLog.Warn("xauth", "检查 X 登录态异常: " + ex.Message); }
            if (!hasXSession)
            {
                result.Status = "FAILED";
                result.Reason = xr.Kind == XResolveKind.Error
                    ? xr.Message + "；Rip 当前也未检测到 X 登录态，可在「设置 → 登录 X」后重试。"
                    : xr.Message;
                RdLog.Warn("probe", $"X 未取得媒体 {url} :: {xr.Kind} {xr.Message}");
                return result;
            }
            RdLog.Info("probe", $"X 公开解析未取得媒体（{xr.Kind}），改用 Rip 内已登录的 WebView2 会话探测 {xRef.Id}");
        }

        // ── 双腿并发：动态腿先起（导航最慢），静态腿并行跑；合并顺序仍是静态→动态 ──
        // 实测静态腿 0.7–4.8s、动态腿 10–25s，串行等于白等静态那几秒。
        Task<DynamicResult> dynTask;
        try { dynTask = _dynamic.ProbeAsync(url, ct); }
        catch (Exception ex)
        {
            RdLog.Warn("probe", $"动态腿启动异常 {url} :: {ex.GetType().Name}: {ex.Message}");
            dynTask = Task.FromResult(new DynamicResult(false, null, new List<string>(), ex.Message, 0));
        }

        // ── 静态腿 ──
        List<MediaCandidate> merged = new();
        string? pageHtml = null, baseUrl = url;
        try
        {
            var st = await _static.FetchWithPolicyAsync(url, ct);
            result.StaticMs = sw.ElapsedMilliseconds;
            result.StaticOk = st.Ok;
            if (!st.Ok) result.Error = st.Error;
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

        // ── 动态腿（WebView2 离屏，失败或零媒体时重试一次——douyin 类站点常一击不中）──
        int xAuthMediaCount = 0;
        try
        {
            var dyn = await dynTask;
            if (!dyn.Ok && dyn.MediaUrls.Count == 0 && (dyn.XMedia?.Count ?? 0) == 0)
            {
                RdLog.Warn("probe", $"动态腿未定稿（{dyn.Error}），重试一次 {url}");
                dyn = await _dynamic.ProbeAsync(url, ct, 20);   // 重试是第二机会：预热后渲染更快，20s 足够；死主机不再白等满额
            }
            result.DynamicMs = dyn.NavMs;
            result.DynamicOk = dyn.Ok;
            if (!dyn.Ok && result.Error == null) result.Error = dyn.Error;
            if (dyn.Ok)
            {
                if (string.IsNullOrEmpty(result.FinalUrl)) result.FinalUrl = dyn.FinalUrl ?? "";
                baseUrl = string.IsNullOrEmpty(result.FinalUrl) ? baseUrl : result.FinalUrl;
            }
            if (string.IsNullOrEmpty(result.Title) && !string.IsNullOrEmpty(dyn.Title))
                result.Title = dyn.Title;
            if (isXUrl)
            {
                // 登录态通道只采用 XGraphqlParser 从目标推文 JSON 提取的媒体；整页/推荐时间线的 URL 一律丢弃。
                merged.Clear();
                xAuthMediaCount = dyn.XMedia?.Count ?? 0;
                foreach (var c in dyn.XMedia ?? new List<MediaCandidate>())
                {
                    if (string.IsNullOrEmpty(c.Title)) c.Title = dyn.Title;
                    merged.Add(c);
                }
                RdLog.Info("probe", $"X 登录态结构化提取 {url} -> 目标推文自身媒体 {xAuthMediaCount} 条（已丢弃整页杂项）");
            }
            else
            {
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
                    merged.Add(new MediaCandidate
                    {
                        Url = noFrag,
                        Ext = ext,
                        Kind = MediaExt.KindOf(ext),
                        Source = "dyn",
                        PlayerFamily = dyn.Families != null && dyn.Families.TryGetValue(raw, out var fam) ? fam : null,
                    });
                }
            }
            if (!isXUrl && dyn.PrimaryUrls is { Count: > 0 } primaryHints)
            {
                // 页面明确声明了主播放器（如 Jable 的 var hlsUrl）：只保留该地址对应的媒体。
                // 同页的广告 iframe、推荐卡片 hover 预览 mp4、站点 logo/缩略图全部不属于输入视频。
                var hinted = merged.Where(c => primaryHints.Any(p => SameMediaUrl(c.Url, p))).ToList();
                if (hinted.Count == 0)
                {
                    foreach (var p in primaryHints)
                    {
                        var u = p.Replace("\\/", "/");
                        if (!UrlPolicy.EvaluateTextUrl(u).Allowed) continue;
                        var ext = StaticProbe.PathExtensionOf(u.Split('#')[0]);
                        var kind = MediaExt.KindOf(ext);
                        if (kind == "Unknown") continue;
                        hinted.Add(new MediaCandidate { Url = u.Split('#')[0], Ext = ext, Kind = kind, Source = "dyn" });
                    }
                }
                if (hinted.Count > 0)
                {
                    merged = hinted;
                    foreach (var c in merged)
                    {
                        if (string.IsNullOrEmpty(c.ThumbnailUrl) && !string.IsNullOrEmpty(dyn.PrimaryPoster)) c.ThumbnailUrl = dyn.PrimaryPoster;
                        // 单档 HLS 的媒体清单没有 EXT-X-STREAM-INF：用主播放器实际渲染出的
                        // videoWidth×videoHeight 补真实档位（取短边，竖屏同样成立），不伪造清晰度。
                        if (c.Tiers.Count == 0 && dyn.PrimaryWidth > 0 && dyn.PrimaryHeight > 0
                            && QualityFamily.TierOf(Math.Min(dyn.PrimaryWidth, dyn.PrimaryHeight)) is { } measuredTier)
                            c.Tiers.Add(measuredTier);
                    }
                    RdLog.Info("probe", $"主播放器收口 {url} -> {merged.Count} 条（只留主播放器声明的媒体，广告/推荐预览已丢弃；实测画面 {dyn.PrimaryWidth}×{dyn.PrimaryHeight}）");
                }
                else
                {
                    RdLog.Warn("probe", $"检测到主播放器线索 {primaryHints.Count} 个，但未能与网络媒体对应；保留常规候选");
                }
            }
            RdLog.Info("probe", $"动态腿 {url} -> 合并后 {merged.Count} 候选");

            // ── 探测期预取首行缩略图 ──
            // 与后面的清单富化/同族聚合并行：主人感知的「封面出现」从 探测+抽帧 降到 max(两者)。
            // 预取按 URL 身份缓存（ThumbnailService.UrlCache），聚合后 UI 要整族时直接命中。
            // 预取对象：带签名的链优先（无签名静态链实测 403，抽了白抽），其次**档位低者**
            // —— 缩略图只要一帧，小文件抽帧快；实测挑 2160p 那条抽了 9s 还没完，白白错过重叠窗口
            // X 自带真实封面图，UI 直接加载 pbs.twimg.com 缩略图；不再用 ffmpeg 对视频 URL 盲抽第一帧。
            var pre = isXUrl ? null : merged
                .Where(m => m.Kind is "Video" or "Manifest")
                .OrderByDescending(m => LinkExpiryEpoch(m.Url) > 0)
                .ThenBy(m => QualityFamily.TierFromUrl(m.Url) is { } t ? TierRank(t) : int.MaxValue)
                .FirstOrDefault();
            if (pre != null && string.IsNullOrEmpty(pre.ThumbnailUrl) && !string.IsNullOrEmpty(result.FinalUrl)
                && Environment.GetEnvironmentVariable("MILIU_NO_PREFETCH") != "1")
            {
                RdLog.Info("probe", $"预取缩略图 {pre.Kind} {pre.Url}");
                _ = Miliu.Preview.ThumbnailService.PrefetchAsync(pre.Url, result.FinalUrl, ct);
            }
            else
            {
                RdLog.Info("probe", $"预取跳过（视频候选={pre?.Kind ?? "无"} finalUrl={result.FinalUrl}）");
            }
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

        // 清理前先补一轮档位推断：静态腿的 Tiers 原本要等 AggregateFamilies 才填，
        // 这里提前补上，否则「静态腿已覆盖该档位」这条证据永远不成立。
        foreach (var m in merged.Where(m => m.Kind != "Image" && m.Tiers.Count == 0))
        {
            var inferred = QualityFamily.TierFromUrl(m.Url);
            if (inferred != null) m.Tiers.Add(inferred);
        }

        // ── 冗余 dyn 清除（关键：hanime2 这类站点会在多个镜像域名重复提供同一段视频）──
        // 证据要求三条同时成立，绝不因为同名就乱删：
        //   ① dyn 条目的末段文件名主干与某个静态视频相同（409661-720p.mp4 → 409661）
        //   ② dyn 的档位非空，且该档位在静态腿那一行里已经存在
        //   ③ 静态腿那一行档位更全（覆盖 dyn 的档位）
        // 满足即为备用镜像，丢弃 dyn 条目。
        var staticVids = merged.Where(m => m.Kind == "Video" && !m.Source.Contains("dyn")).ToList();
        if (staticVids.Count > 0)
        {
            foreach (var d in merged.Where(m => m.Source.Contains("dyn") && m.Kind == "Video").ToList())
            {
                var dStem = FileStemOf(d.Url);
                var dTiers = d.Tiers.Count > 0 ? d.Tiers : (QualityFamily.TierFromUrl(d.Url) is { } t ? new List<string> { t } : new List<string>());
                if (dStem == null || dTiers.Count == 0) continue;
                var hit = staticVids.FirstOrDefault(s =>
                    FileStemOf(s.Url) == dStem &&
                    s.Tiers.Count > 0 &&
                    dTiers.All(t => s.Tiers.Contains(t)));
                if (hit != null)
                {
                    // 关键：不要把镜像链彻底丢掉 —— 静态链常无签名（实测 403），
                    // 带 secure 的镜像链才是能抽帧/能下的那条。挂到保留行的备用链上。
                    hit.FamilyUrls ??= new List<string>();
                    if (!hit.FamilyUrls.Contains(d.Url)) hit.FamilyUrls.Add(d.Url);
                    merged.Remove(d);
                    RdLog.Info("probe", $"归并冗余镜像 {d.Url}（主干={dStem} 档位={string.Join(",", dTiers)}）到保留行备用链");
                }
            }
        }

        // ── 分片收口与同族聚合（对齐 Mac 版 segment-filter 语义）──
        merged = AggregateFamilies(merged);
        merged = FilterPageJunk(merged, result.FinalUrl);

        merged = merged
            .OrderByDescending(c => c.Tiers.Count)
            .ThenByDescending(c => c.Kind == "Manifest" ? 2 : c.Kind == "Video" ? 1 : 0)
            .ToList();

        result.Candidates = merged;
        result.Status = merged.Count > 0 ? "OK" : "FAILED";
        if (merged.Count == 0)
            result.Reason = xMiss != null
                ? (xMiss.Kind == XResolveKind.Error
                    ? xMiss.Message + "；已用 Rip 内 X 登录态探测目标推文，仍未提取到媒体。"
                    : "公开解析没有返回这条推文的媒体（通常是仅登录可见或受限内容）。已用 Rip 内 X 登录态探测目标推文，但未提取到视频或图片；该推文可能没有媒体或页面尚未加载完整。")
                : "未发现媒体资源";
        if (string.IsNullOrWhiteSpace(result.Title) && pageHtml != null)
            result.Title = StaticProbe.ExtractTitle(pageHtml);
        if (string.IsNullOrWhiteSpace(result.Title)) result.Title = TitleFromInputUrl(url);
        RdLog.Info("probe", $"完成 {url} 状态={result.Status} 候选={merged.Count} 总耗时={sw.ElapsedMilliseconds}ms");
        return result;
    }

    /// 直接探测媒体直链时，浏览器把 m3u8/mp4 当文档打开往往没有 document.title；
    /// 用输入地址的末段文件名（如 13468-720p）兜底，不再给用户显示「无标题」。
    private static string? TitleFromInputUrl(string url)
    {
        try
        {
            var u = new Uri(url);
            var name = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath)).Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                var stem = Path.GetFileNameWithoutExtension(name).Trim();
                if (!string.IsNullOrWhiteSpace(stem)) return stem;
            }
            return string.IsNullOrWhiteSpace(u.Host) ? null : u.Host;
        }
        catch { return null; }
    }

    /// 解析 master playlist / MPD：画质档位、AES-128、DRM（METHOD=NONE 不误报）。
    public static void EnrichManifest(MediaCandidate man, string body, string manifestUrl)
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
            // 媒体清单（无 STREAM-INF）没有多档声明；保留主播放器实测出的单档，不能清空成「无档位」。
            if (man.Variants.Count > 0)
                man.Tiers = man.Variants.Select(v => TierOf(v.Height)).Distinct().ToList();
        }
        else if (man.Ext == "mpd")
        {
            var variants = new List<QualityVariant>();
            // 同时支持自闭合 <Representation .../> 与配对 <Representation ...>...</Representation>
            foreach (Match m in Regex.Matches(body,
                @"<Representation\b[^>]*?(?:/>|>(?:(?!</Representation>).)*?</Representation>)",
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
            if (man.Variants.Count > 0)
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

    /// 总站模式（MultiPageResourceProbe 语义）：首页双腿 → 提取同源子页 + 翻页形态
    /// → 静态扫描每个子页（动态腿仅首页，控制时长）→ 跨页按资源身份去重聚合。
    public async Task<ProbeResult> ProbeSiteAsync(string url, int maxSubPages = 6, CancellationToken ct = default)
    {
        var result = await ProbeAsync(url, ct);
        // X 单条推文只走专用解析；「总站」不再拿匿名壳页去抓同源子页。
        if (result.Status == "BLOCKED" || XResolver.TryParse(url, out _)) return result;

        var baseUrl = string.IsNullOrEmpty(result.FinalUrl) ? url : result.FinalUrl;
        var seenIds = result.Candidates.Select(c => IdentityKey(c.Url)).ToHashSet(StringComparer.Ordinal);
        var sourcePages = 1;

        try
        {
            var st = await _static.FetchWithPolicyAsync(url, ct);
            if (!st.Ok || st.Html == null) return result;
            var links = SubpageLinks.Extract(st.Html, baseUrl);
            var pages = new List<string>();
            pages.AddRange(links);
            foreach (var p in SubpageLinks.PaginationCandidates(baseUrl)) pages.Add(p);
            var uniq = pages.Distinct().Take(maxSubPages).ToList();
            RdLog.Info("probe", $"总站模式 {url}：候选子页 {links.Count} + 翻页 {pages.Count - links.Count}，实取 {uniq.Count}");

            foreach (var page in uniq)
            {
                try
                {
                    var ps = await _static.FetchWithPolicyAsync(page, ct);
                    if (!ps.Ok || ps.Html == null) continue;
                    var pageCands = _static.Scan(ps.Html, ps.FinalUrl!, ps.FinalUrl!);
                    var fresh = 0;
                    foreach (var c in pageCands)
                    {
                        var id = IdentityKey(c.Url);
                        if (!seenIds.Add(id)) continue;
                        result.Candidates.Add(c);
                        fresh++;
                    }
                    if (fresh > 0) sourcePages++;
                }
                catch (Exception ex)
                {
                    RdLog.Warn("probe", $"子页扫描失败 {page} :: {ex.Message}");
                }
            }
            result.Candidates = result.Candidates
                .OrderByDescending(c => c.Tiers.Count)
                .ThenByDescending(c => c.Kind == "Manifest" ? 2 : c.Kind == "Video" ? 1 : 0)
                .ToList();
            RdLog.Info("probe", $"总站完成 {url}：{result.Candidates.Count} 候选，跨 {sourcePages} 页");
        }
        catch (Exception ex)
        {
            RdLog.Warn("probe", $"总站模式异常 {url} :: {ex.Message}");
        }
        return result;
    }

    /// 下载用候选排名（Mac 版 DownloadLinkRefresher 语义）：
    /// 新鲜签名 > 未知 > 过期；同档位内档位多者优先、最高档大者优先、直链优先。
    public static IEnumerable<MediaCandidate> RankForDownload(ProbeResult r, long now)
    {
        static int FreshRank(MediaCandidate c, long n)
        {
            var e = LinkExpiryEpoch(c.Url);
            if (e > n) return 1;   // Fresh
            if (e == 0) return 0;  // Unknown：不参与让位，也不因此拒绝
            return -1;             // Expired：让位
        }
        return r.Candidates
            .Where(c => c.Kind is "Video" or "Manifest")
            .OrderByDescending(c => FreshRank(c, now))
            .ThenByDescending(c => c.Tiers.Count)
            .ThenByDescending(c => c.Tiers
                .Select(t => int.TryParse(t.TrimEnd('p'), out var n) ? n : 0)
                .DefaultIfEmpty(0).Max())
            .ThenBy(c => c.Ext == "m3u8" ? 0 : 1);
    }

    /// 链接过期时刻：只认 expires/expire/expiry/exp 四键，以及 token/secure/signature/sig
    /// 逗号后的纯十进制尾缀（9–12 位、>1e9）；解析不出一律 0（Unknown），绝不猜。
    public static long LinkExpiryEpoch(string url)
    {
        var m = Regex.Match(url, @"[?&](?:expires|expire|expiry|exp)=(\d{9,12})\b", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var e1) && e1 > 1_000_000_000) return e1;
        // secure / token 等签名参数的形式是 `<base64>,<unix秒>`，base64 本身可能含 = 填充，
        // 所以不能用 [^&=]+（会在第一个 = 处断开，实测漏判全部 secure 链）。
        m = Regex.Match(url, @"[?&](?:token|secure|signature|sig)=[^&]*,(\d{9,12})\b", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var e2) && e2 > 1_000_000_000) return e2;
        return 0;
    }

    private static long RangeEnd(string url)
    {
        var m = Regex.Match(url, @"[?&](?:end|bre)=(\d{1,15})\b", RegexOptions.IgnoreCase);
        return m.Success && long.TryParse(m.Groups[1].Value, out var v) ? v : 0;
    }

    /// 直链文件名里的画质段（-720p. / -1080p. 等）→ 六档之一。
    public static string? TierFromUrl(string url)
    {
        var m = Regex.Match(url, @"-(\d{3,4})p\.(?:mp4|m4v|mov|webm|ts|m3u8)", RegexOptions.IgnoreCase);
        return m.Success ? TierOf(int.Parse(m.Groups[1].Value)) : null;
    }

    private static readonly string[] IdentityStripKeys =
        { "secure", "token", "signature", "sig", "expires", "expire", "expiry", "exp",
          "index", "start", "end", "brs", "bre" };

    /// 资源身份键：去掉签名/会话/分片范围参数后的 URL（同一视频的多分片/多签名归为一族）。
    public static string IdentityKey(string url)
    {
        try
        {
            var u = new Uri(url);
            var kept = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var qs = u.Query.StartsWith('?') ? u.Query[1..] : "";
            foreach (var kv in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = kv.IndexOf('=');
                var k = eq >= 0 ? kv[..eq] : kv;
                if (Array.IndexOf(IdentityStripKeys, k.ToLowerInvariant()) >= 0) continue;
                kept[k] = eq >= 0 ? kv[(eq + 1)..] : "";
            }
            var rebuilt = string.Join("&", kept.Select(p => $"{p.Key}={p.Value}"));
            return $"{u.Scheme}://{u.Host}{u.AbsolutePath}" + (rebuilt.Length > 0 ? "?" + rebuilt : "");
        }
        catch { return url; }
    }

    /// 过滤「页面杂物」：页面自己（FinalUrl 同 host）有带档位的正片时，第三方 host 的
    /// 无档位视频行不可能是镜像（镜像在聚合时已并入主行），只能是广告/站点推广片——过滤。
    /// 实测 hanime2 409661：playhubconnect.com/bn/...（bn=banner 广告，含 -alt 备选）×3、
    /// bkcdn.net/library/895482（全站推广片，100063 与 409661 两页同 id）——4 行全中。
    /// 安全阀：页面没有「同 host 带档位」的正片时一律不过滤（有些站正片就放在第三方 CDN，
    /// 没档位信息；此时任何第三方行都可能是正片，宁多勿杀）。
    public static List<MediaCandidate> FilterPageJunk(List<MediaCandidate> rows, string finalUrl)
    {
        string? pageHost = null;
        try { if (!string.IsNullOrEmpty(finalUrl)) pageHost = new Uri(finalUrl).Host; } catch { }
        if (pageHost == null) return rows;
        if (!rows.Any(r => r.Kind == "Video" && r.Tiers.Count > 0 && HostOf(r.Url) == pageHost)) return rows;
        var kept = new List<MediaCandidate>(rows.Count);
        foreach (var r in rows)
        {
            if (r.Kind == "Video" && r.Tiers.Count == 0 && HostOf(r.Url) is string h && h != pageHost)
            {
                RdLog.Info("probe", $"过滤页面杂物（第三方无档位视频行）{r.Url}");
                continue;
            }
            kept.Add(r);
        }
        return kept;
    }

    private static string? HostOf(string url)
    {
        try { return new Uri(url).Host; } catch { return null; }
    }

    private static bool SameMediaUrl(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        try { return string.Equals(IdentityKey(a), IdentityKey(b), StringComparison.Ordinal); }
        catch { return false; }
    }

    private static List<MediaCandidate> AggregateFamilies(List<MediaCandidate> list)
    {
        // 第一层：按 URL 身份去重（同 URL 不同签名参数合为一条，保留最新签名的）
        var byIdentity = new List<MediaCandidate>();
        foreach (var g in list.GroupBy(c => IdentityKey(c.Url)))
        {
            var items = g.ToList();
            if (items.Count == 1)
            {
                var solo = items[0];
                if (solo.Tiers.Count == 0)
                {
                    var t = QualityFamily.TierFromUrl(solo.Url);
                    if (t != null) solo.Tiers.Add(t);
                }
                byIdentity.Add(solo);
                continue;
            }
            // 代表选取：新鲜签名优先（RDLinkExpiryEpoch 大者），其次分片范围终点大者
            var best = items
                .OrderByDescending(c => LinkExpiryEpoch(c.Url))
                .ThenByDescending(c => RangeEnd(c.Url))
                .First();
            if (best.Tiers.Count == 0)
            {
                var t2 = QualityFamily.TierFromUrl(best.Url);
                if (t2 != null) best.Tiers.Add(t2);
            }
            // 关键：被去重掉的同身份行不能整条丢——它们可能带着「冗余镜像归并」挂上的备用链
            // （带签名的镜像链才是能抽帧的那条），以及签名更新的同路径链、档位、播放器身份。
            // 实测 409202：静态行挂了 2 条镜像链，去重只留 best 后族里只剩 1 条链，抽帧全灭。
            foreach (var dropped in items.Where(c => c != best))
            {
                best.FamilyUrls ??= new List<string>();
                if (!best.FamilyUrls.Contains(dropped.Url)) best.FamilyUrls.Add(dropped.Url);
                if (dropped.FamilyUrls is { Count: > 0 } fu)
                    foreach (var u in fu) if (!best.FamilyUrls.Contains(u)) best.FamilyUrls.Add(u);
                foreach (var t in dropped.Tiers) if (!best.Tiers.Contains(t)) best.Tiers.Add(t);
                if (best.PlayerFamily == null && dropped.PlayerFamily != null) best.PlayerFamily = dropped.PlayerFamily;
            }
            best.Tiers = best.Tiers.Distinct(StringComparer.Ordinal).OrderByDescending(TierRank).ToList();
            var freshCount = items.Count(c => LinkExpiryEpoch(c.Url) > 0);
            best.Source = items[0].Source + $"(族{items.Count}" + (freshCount > 0 ? $"·新签{freshCount}" : "") + ")";
            byIdentity.Add(best);
        }

        // 第二层：同族画质变体聚合（Mac RDSameQualityVariantFamily 语义）
        //   同一段视频的 …/480x852/a.mp4 与 …/720x1280/a.mp4 合成一行，
        //   各成员档位汇总到 Tiers，档位切换仍在界面的「画质档位」下拉里完成。
        var outList = new List<MediaCandidate>();
        var claimed = new bool[byIdentity.Count];
        for (int i = 0; i < byIdentity.Count; i++)
        {
            if (claimed[i]) continue;
            var head = byIdentity[i];
            // 图片不参与同族合并（图片没有画质变体概念）
            if (head.Kind == "Image" || !Uri.TryCreate(head.Url, UriKind.Absolute, out var headUri))
            {
                outList.Add(head);
                claimed[i] = true;
                continue;
            }

            var family = new List<MediaCandidate> { head };
            for (int j = i + 1; j < byIdentity.Count; j++)
            {
                if (claimed[j]) continue;
                var other = byIdentity[j];
                if (other.Kind == "Image") continue;

                // ① 播放器身份优先（Mac videoFamilyID 语义）：同一个 <video> 元素声明的所有源，
                //    哪怕跨 CDN 域名不同，也必然是同一段视频的不同画质。
                bool samePlayer = !string.IsNullOrEmpty(head.PlayerFamily)
                               && head.PlayerFamily == other.PlayerFamily;
                // ② URL 形态判据（静态腿/无播放器身份的候选）
                bool sameShape = !samePlayer
                              && Uri.TryCreate(head.Url, UriKind.Absolute, out var headUri2)
                              && Uri.TryCreate(other.Url, UriKind.Absolute, out var otherUri)
                              && QualityFamily.Same(headUri2, otherUri);
                // ③ 跨 CDN 镜像（同一文件在不同域名下；要求末段文件名+路径结构+档位三重一致）
                bool sameMirror = !samePlayer && !sameShape && QualityFamily.SameMirror(head, other);

                if (samePlayer || sameShape || sameMirror) family.Add(other);
            }

            if (family.Count == 1)
            {
                outList.Add(head);
                claimed[i] = true;
                continue;
            }

            // 代表：档位最多者优先，其次 Tiers 最高档优先，保证「有档位的那条」当行
            var rep = family
                .OrderByDescending(c => c.Tiers.Count > 0)
                .ThenByDescending(c => c.Tiers.Count)
                .ThenByDescending(c => c.Tiers.Select(TierRank).DefaultIfEmpty(0).Max())
                .First();
            // 关键：代表行的备用链可能已由「冗余镜像归并」填好（带签名的镜像链），
            // 换代表时不能丢 —— 否则又退回无签名的静态链（实测 403）。
            var carriedUrls = family.SelectMany(f => f.FamilyUrls ?? new List<string>()).ToList();
            carriedUrls.AddRange(rep.FamilyUrls ?? new List<string>());
            var mergedTiers = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var m in family)
            {
                foreach (var t in m.Tiers) mergedTiers.Add(t);
                if (m.Tiers.Count == 0)
                {
                    var inferred = QualityFamily.TierFromUrl(m.Url);
                    if (inferred != null) mergedTiers.Add(inferred);
                }
            }
            rep.Tiers = mergedTiers.OrderByDescending(TierRank).ToList();
            // 保留整族 URL：带签名的链优先（实测无签名的静态链 403，带 secure 的镜像链可抽帧/可下载）
            var priorUrls = family.Select(f => f.Url).ToList();
            priorUrls.AddRange(carriedUrls);
            rep.FamilyUrls = priorUrls
                .Distinct(StringComparer.Ordinal)
                .OrderByDescending(u => LinkExpiryEpoch(u) > 0)   // 带签名/未过期的排前面
                .ThenByDescending(u => QualityFamily.TierFromUrl(u) is { } t ? TierRank(t) : 0)
                .ToList();
            rep.Source = (rep.Source.Contains("(族") ? rep.Source : rep.Source) + $"(画质族{family.Count})";
            outList.Add(rep);
            foreach (var m in family) claimed[byIdentity.IndexOf(m)] = true;
            claimed[i] = true;
        }
        return outList;
    }

    /// 媒体 ID：从 URL 末段取出与站点无关的身份主干。
    /// 剥掉分辨率后缀（-720p / _1080p / 720x1280 段）与扩展名，剩下的就是媒体标识。
    /// 例：409661-720p.mp4 → 409661；movie-1080p.mp4 → movie；abc/720x1280/a.mp4 → abc/a
    private static string? MediaIdOf(string url)
    {
        try
        {
            var u = new Uri(url);
            var segs = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !QualityFamily.TryResolutionToken(s, out _, out _))
                .ToList();
            if (segs.Count == 0) return null;
            var last = segs[^1];
            var dot = last.LastIndexOf('.');
            if (dot > 0) last = last[..dot];
            last = System.Text.RegularExpressions.Regex.Replace(last, @"[-_]\d{3,4}p$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            segs[^1] = last;
            return string.Join("/", segs);
        }
        catch { return null; }
    }

    /// 文件名主干（去掉扩展名与分辨率后缀）：409661-720p.mp4 → 409661；movie-1080p.mp4 → movie
    /// 只用末段，不掺目录（镜像站点的目录结构常不同，末段文件名才是稳定标识）。
    public static string? FileStemOfPublic(string url) => FileStemOf(url);

    /// 链接是否带未过期签名（供缩略图/下载选链时优先用带签名的）
    public static long LinkExpiryEpochPublic(string url) => LinkExpiryEpoch(url);

    private static string? FileStemOf(string url)
    {
        try
        {
            var path = new Uri(url).AbsolutePath;
            var last = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (string.IsNullOrEmpty(last)) return null;
            var dot = last.LastIndexOf('.');
            if (dot > 0) last = last[..dot];
            last = System.Text.RegularExpressions.Regex.Replace(last, @"[-_]\d{3,4}p$", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return last.Length > 0 ? last : null;
        }
        catch { return null; }
    }

    /// 档位排序权重（数字越大越高清）
    private static int TierRank(string tier)
    {
        var digits = new string(tier.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var v) ? v : 0;
    }
}
