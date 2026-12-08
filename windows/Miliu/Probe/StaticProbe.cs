// StaticProbe.cs — 静态 HTML 分析腿（移植自 StaticHTMLDiscoveryPageProbe.m 的发现面核心）
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Miliu.Policy;
using Miliu.Infra;

namespace Miliu.Probe;

public static class MediaExt
{
    public static readonly string[] Video = { "mp4", "webm", "mkv", "mov", "m4v", "avi", "flv", "ts", "m4s" };
    public static readonly string[] Manifest = { "m3u8", "mpd" };
    public static readonly string[] Audio = { "mp3", "m4a", "aac", "ogg", "wav", "flac", "opus" };
    public static readonly string[] Image = { "jpg", "jpeg", "png", "gif", "webp", "avif" };

    public static bool IsVideo(string e) => Video.Contains(e);
    public static bool IsManifest(string e) => Manifest.Contains(e);
    public static bool IsAudio(string e) => Audio.Contains(e);
    public static bool IsImage(string e) => Image.Contains(e);

    public static string KindOf(string ext) =>
        IsManifest(ext) ? "Manifest" :
        IsVideo(ext) ? "Video" :
        IsAudio(ext) ? "Audio" :
        IsImage(ext) ? "Image" : "Unknown";
}

public sealed record StaticResult(bool Ok, string? FinalUrl, string? Html, string? Error, int Redirects);

public sealed class StaticProbe
{
    /// 进程级代理（环境变量 MILIU_PROXY）：批量实测用，不改系统设置；未设置时沿用系统代理行为。
    internal static string? ForcedProxy =>
        Environment.GetEnvironmentVariable("MILIU_PROXY") is { Length: > 0 } p ? p : null;

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,      // 重定向逐跳过安全策略（对齐 Mac 版语义）
        AutomaticDecompression = DecompressionMethods.All,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        UseProxy = true,                // 跟随系统代理
        CheckCertificateRevocationList = true,   // 平台层吊销检查（.NET 默认 false → 已吊销证书曾被放行）
        Proxy = ForcedProxy != null ? new WebProxy(ForcedProxy) : null,   // 进程级代理（未设置则用系统代理）
        ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
        {
            var ok = Miliu.Policy.TlsTrust.Validate(cert, chain, errors, out var verdict, out var reason);
            if (!ok && verdict != TlsVerdict.Trust)
                RdLog.Warn("tls", $"证书拒绝 verdict={verdict} :: {reason}");
            return ok;
        },
    });

    static StaticProbe()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        Http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// 逐跳重定向（≤8 跳）：每跳过 EvaluateRedirect（scheme/降级/主机校验）。
    /// 传输后端链：HttpClient（系统代理）→ curl.exe 回退栈（Mac 版 RDCurlFallbackBackend 语义）。
    public async Task<StaticResult> FetchWithPolicyAsync(string url, CancellationToken ct)
        => await FetchViaAsync(url, referer: null, ct);

    public async Task<StaticResult> FetchViaAsync(string url, string? referer, CancellationToken ct)
    {
        var first = await FetchViaHttpAsync(url, referer, ct);
        if (first.Ok) return first;
        // curl 回退条件：传输层失败（SSL/连接被重置等）或 403/429/503（指纹拦截语义，对齐 Mac 版）
        bool worthCurl = first.Error != null &&
                         (first.FinalUrl == null ||
                          first.Error.StartsWith("传输失败", StringComparison.Ordinal) ||
                          Regex.IsMatch(first.Error, @"HTTP (403|429|503)\b"));
        if (!worthCurl) return first;
        RdLog.Warn("static", $"HttpClient 失败（{first.Error}），curl 回退 {url}");
        var second = await FetchViaCurlAsync(url, referer, SystemProxyArg(), ct);
        if (!second.Ok && second.Error != null && second.Error.Contains("curl 传输失败"))
        {
            // 代理路径也失败：再试直连（mux.dev 类站点代理节点反而握手失败）
            var direct = await FetchViaCurlAsync(url, referer, null, ct);
            if (direct.Ok) return direct;
        }
        if (second.Ok) return second;
        return first;   // 保留原始失败原因，不掩盖主栈错误
    }

    private async Task<StaticResult> FetchViaHttpAsync(string url, string? referer, CancellationToken ct)
    {
        var current = new Uri(url);
        for (int hop = 0; hop < 8; hop++)
        {
            var d = UrlPolicy.EvaluateTextUrl(current.AbsoluteUri);
            if (!d.Allowed) return new StaticResult(false, null, null, d.UserMessage, hop);
            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                if (!string.IsNullOrEmpty(referer))
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException?.Message ?? ex.Message;
                RdLog.Warn("static", $"HttpClient 传输失败 {current.AbsoluteUri} :: {inner}");
                return new StaticResult(false, current.AbsoluteUri, null, "传输失败: " + inner, hop);
            }
            using (resp)
            {
                if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var loc = resp.Headers.Location;
                    if (loc == null) return new StaticResult(false, null, null, $"重定向 {hop + 1} 缺少 Location", hop);
                    var target = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                    var rd = UrlPolicy.EvaluateRedirect(target, current);
                    if (!rd.Allowed) return new StaticResult(false, null, null, rd.UserMessage, hop);
                    current = target;
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                    return new StaticResult(false, current.AbsoluteUri, null, $"HTTP {(int)resp.StatusCode} {resp.StatusCode}", hop);
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                var html = System.Text.Encoding.UTF8.GetString(bytes);
                RdLog.Info("static", $"GET {current.AbsoluteUri} -> {(int)resp.StatusCode} len={html.Length} hops={hop} backend=http");
                return new StaticResult(true, current.AbsoluteUri, html, null, hop);
            }
        }
        return new StaticResult(false, null, null, "重定向超过 8 跳", 8);
    }

    // ---- curl.exe 回退栈（系统 curl 8.13，逐跳重定向 + 策略）----
    private static readonly object CurlTmpGate = new();
    private static int _curlSeq;

    private static string? SystemProxyArg()
    {
        if (ForcedProxy != null) return "-x " + ForcedProxy;   // 进程级代理优先（批量实测）
        if (!UrlPolicy.SystemProxyIsActive()) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            var server = key?.GetValue("ProxyServer") as string;
            if (string.IsNullOrWhiteSpace(server)) return null;
            // ProxyServer 可能是 "host:port" 或 "http=...;https=..." 形式
            var addr = server.Contains('=') ? server : "http=" + server;
            foreach (var part in addr.Split(';'))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 && (kv[0] == "http" || kv[0] == "https") && !string.IsNullOrWhiteSpace(kv[1]))
                    return "-x http://" + kv[1];
            }
            return addr.Contains('=') ? null : "-x http://" + server;
        }
        catch { return null; }
    }

    private async Task<StaticResult> FetchViaCurlAsync(string url, string? referer, string? proxyArg, CancellationToken ct)
    {
        var current = new Uri(url);
        for (int hop = 0; hop < 8; hop++)
        {
            var d = UrlPolicy.EvaluateTextUrl(current.AbsoluteUri);
            if (!d.Allowed) return new StaticResult(false, null, null, d.UserMessage, hop);
            int seq;
            lock (CurlTmpGate) { seq = ++_curlSeq; }
            var tmp = Path.Combine(Miliu.Infra.AppPaths.TmpDir, $"curl-{seq}-*");
            Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
            var hdrFile = tmp.Replace("*", "hdr");
            var bodyFile = tmp.Replace("*", "body");
            var args = $"-sS -m 30 --connect-timeout 8 --compressed -A \"{CurlUa}\" -H \"Accept-Language: zh-CN,zh;q=0.9,en;q=0.8\" " +
                       (referer != null ? $"-e \"{referer}\" " : "") +
                       (proxyArg != null ? proxyArg + " " : "") +
                       $"-D \"{hdrFile}\" -o \"{bodyFile}\" \"{current.AbsoluteUri}\"";
            var (exit, stderr) = await RunCurlAsync(args, ct);
            var statusLine = File.Exists(hdrFile)
                ? (File.ReadLines(hdrFile).FirstOrDefault(l => l.StartsWith("HTTP/")) ?? "")
                : "";
            var mStatus = Regex.Match(statusLine, @"HTTP/[0-9.]+\s+(\d{3})");
            int status = mStatus.Success ? int.Parse(mStatus.Groups[1].Value) : 0;
            if (status == 0 || exit != 0)
            {
                RdLog.Warn("static", $"curl 传输失败 exit={exit} :: {stderr.Trim()}");
                return new StaticResult(false, current.AbsoluteUri, null, "curl 传输失败: " + (stderr.Trim() is { Length: > 0 } s ? s : $"exit {exit}"), hop);
            }
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var loc = File.ReadAllLines(hdrFile)
                    .Where(l => l.StartsWith("Location:", StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.Substring(9).Trim()).FirstOrDefault();
                if (loc == null) return new StaticResult(false, null, null, $"重定向 {hop + 1} 缺少 Location", hop);
                var target = Uri.IsWellFormedUriString(loc, UriKind.Absolute) ? new Uri(loc) : new Uri(current, loc);
                var rd = UrlPolicy.EvaluateRedirect(target, current);
                if (!rd.Allowed) return new StaticResult(false, null, null, rd.UserMessage, hop);
                current = target;
                continue;
            }
            if (status < 200 || status >= 300)
                return new StaticResult(false, current.AbsoluteUri, null, $"HTTP {status}", hop);
            var bytes = await File.ReadAllBytesAsync(bodyFile, ct);
            var html = System.Text.Encoding.UTF8.GetString(bytes);
            RdLog.Info("static", $"GET {current.AbsoluteUri} -> {status} len={html.Length} hops={hop} backend=curl");
            try { File.Delete(hdrFile); File.Delete(bodyFile); } catch { }
            return new StaticResult(true, current.AbsoluteUri, html, null, hop);
        }
        return new StaticResult(false, null, null, "重定向超过 8 跳", 8);
    }

    private static string CurlUa =>
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static async Task<(int exit, string stderr)> RunCurlAsync(string args, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "curl.exe"),
            Arguments = args,
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(ct);
        var err = await errTask;
        return (p.ExitCode, err);
    }

    public List<MediaCandidate> Scan(string html, string baseUrl, string pageUrl)
    {
        var found = new List<(string url, string source)>();
        var baseUri = new Uri(baseUrl);

        // 1) og:video / og:video:secure_url / twitter:player:stream
        foreach (Match m in Regex.Matches(html,
            @"<meta[^>]+property=[""'](?:og:video(?::secure_url)?|twitter:player:stream)[""'][^>]+content=[""']([^""']+)[""']",
            RegexOptions.IgnoreCase))
            found.Add((m.Groups[1].Value, "static-og"));
        foreach (Match m in Regex.Matches(html,
            @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""'](?:og:video(?::secure_url)?)[""']",
            RegexOptions.IgnoreCase))
            found.Add((m.Groups[1].Value, "static-og"));

        // 2) src/href 属性里的媒体扩展名
        foreach (Match m in Regex.Matches(html,
            @"(?:src|href|data-src|data-video|data-url|content)=[""']([^""']+\.(?:m3u8|mpd|mp4|webm|mkv|mov|m4v|flv|ts|mp3|m4a|aac|ogg|wav))(?:\?[^""']*)?[""']",
            RegexOptions.IgnoreCase))
            found.Add((m.Groups[1].Value, "static-attr"));

        // 3) JSON-LD contentUrl
        foreach (Match m in Regex.Matches(html,
            @"""contentUrl""\s*:\s*""([^""]+\.(?:m3u8|mpd|mp4|webm|mkv|ts))""",
            RegexOptions.IgnoreCase))
            found.Add((m.Groups[1].Value, "static-jsonld"));

        // 4) 全文兜底：任意绝对/协议相对媒体 URL（含内嵌脚本字符串）
        foreach (Match m in Regex.Matches(html,
            @"(?:(?:https?:)?//)[\w\-.~:/?#\[\]@!$&'()*+,;=%]+?\.(?:m3u8|mpd|mp4|webm|mkv|mov|m4v|flv|ts|mp3|m4a|aac|ogg|wav)(?:\?[\w\-.~:/?#\[\]@!$&'()*+,;=%]*)?",
            RegexOptions.IgnoreCase))
            found.Add((m.Value, "static-scan"));

        // 5) 相对路径 m3u8/mpd（很多站把 master 放在相对路径）
        foreach (Match m in Regex.Matches(html,
            @"[""'](/[^""']*\.(?:m3u8|mpd)(?:\?[^""']*)?)[""']", RegexOptions.IgnoreCase))
            found.Add((m.Groups[1].Value, "static-rel"));

        var outList = new List<MediaCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (raw, source) in found)
        {
            string abs;
            try
            {
                // HTML 实体必须解码：实测 100063 页 src 里的 &amp; 不解码会毁掉签名识别（expires 断开）
                // 与同族合并（身份键多出 amp;expires 参数），多出一行「无档位」
                var cleaned = SubpageLinks.DecodeBasicEntities(raw.Replace("\\/", "/").Trim());
                if (cleaned.StartsWith("//")) cleaned = baseUri.Scheme + ":" + cleaned;
                abs = new Uri(pageUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? new Uri(pageUrl) : baseUri, cleaned).AbsoluteUri;
            }
            catch { continue; }
            if (!UrlPolicy.EvaluateTextUrl(abs).Allowed) continue;
            var noFrag = abs.Split('#')[0];
            if (!seen.Add(noFrag)) continue;
            var ext = PathExtensionOf(noFrag);
            if (ext.Length == 0 || MediaExt.KindOf(ext) == "Unknown") continue;   // 只保留已知媒体类型
            outList.Add(new MediaCandidate
            {
                Url = noFrag,
                Ext = ext,
                Kind = MediaExt.KindOf(ext),
                Source = source,
            });
        }
        // Manifest 与视频优先
        return outList
            .OrderByDescending(c => c.Kind == "Manifest" ? 2 : c.Kind == "Video" ? 1 : 0)
            .ToList();
    }

    public static string PathExtensionOf(string url)
    {
        try
        {
            var u = new Uri(url);
            var seg = u.AbsolutePath;
            var dot = seg.LastIndexOf('.');
            return dot >= 0 ? seg[(dot + 1)..].ToLowerInvariant() : "";
        }
        catch { return ""; }
    }

    public static string? ExtractTitle(string? html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        var t = Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim();
        return t.Length > 300 ? t[..300] : t;
    }
}
