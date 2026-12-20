// XResolver.cs — X（推特）推文专用解析：公开解析兜底 + 媒体候选规范化。
//   只接受 x.com / twitter.com 及其公开镜像域名的单条推文网址，统一按推文数字 ID 查询。
//   公共通道只发送推文 ID 到 api.fxtwitter.com，不携带任何 Rip 登录态。
//   返回的媒体 URL 仍要过 UrlPolicy + twimg.com 域名白名单；解析失败如实返回原因。
using System.Net;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Miliu.Infra;
using Miliu.Policy;

namespace Miliu.Probe;

public enum XResolveKind { Ok, NoMedia, Unavailable, Error }

public sealed record XStatusRef(string Id);

public sealed record XResolveResult(
    XResolveKind Kind,
    IReadOnlyList<MediaCandidate> Candidates,
    string Message,
    string? Title = null);

public static class XResolver
{
    private static readonly HashSet<string> XHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "x.com", "www.x.com", "mobile.x.com", "m.x.com",
        "twitter.com", "www.twitter.com", "mobile.twitter.com", "m.twitter.com",
        "fxtwitter.com", "www.fxtwitter.com", "fixupx.com", "www.fixupx.com",
        "vxtwitter.com", "www.vxtwitter.com",
    };

    // /user/status/123、/i/status/123、/i/web/status/123、/status/123，允许 /video/1 等尾段与查询串。
    private static readonly Regex StatusPath = new(
        @"^/(?:(?:i/web|[A-Za-z0-9_]{1,15})/)?status/(?<id>[0-9]{1,20})(?:/|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UrlResolution = new(
        @"/(?<w>[0-9]{3,4})x(?<h>[0-9]{3,4})(?:/|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseProxy = true,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        CheckCertificateRevocationList = true,
        ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
        {
            var ok = Miliu.Policy.TlsTrust.Validate(cert, chain, errors, out var verdict, out var reason);
            if (!ok && verdict != TlsVerdict.Trust)
                RdLog.Warn("tls", $"证书拒绝 verdict={verdict} :: {reason}");
            return ok;
        },
    });

    static XResolver()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Rip/1.0 (Windows NT 10.0; Win64; x64)");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        Http.Timeout = TimeSpan.FromSeconds(15);
    }

    /// 识别 X/Twitter 单条推文链接并取数字 ID；其他网址一律不处理。
    public static bool TryParse(string? url, out XStatusRef reference)
    {
        reference = new XStatusRef("");
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!XHosts.Contains(uri.Host)) return false;
        var m = StatusPath.Match(uri.AbsolutePath);
        if (!m.Success) return false;
        var id = m.Groups["id"].Value;
        if (id.Length == 0 || id.All(c => c == '0')) return false;
        reference = new XStatusRef(id);
        return true;
    }

    /// 读取公开解析（fxtwitter API v2）。网络/协议失败返回 Error，不抛出到 UI。
    public static async Task<XResolveResult> ResolveAsync(XStatusRef reference, CancellationToken ct)
    {
        var api = "https://api.fxtwitter.com/2/status/" + Uri.EscapeDataString(reference.Id);
        XResolveResult last = new(XResolveKind.Error, Array.Empty<MediaCandidate>(), "公开解析请求失败。");
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, api);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024)
                {
                    last = new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(),
                        $"公开解析返回空响应或响应过大（HTTP {(int)resp.StatusCode}）。");
                }
                else
                {
                    var text = System.Text.Encoding.UTF8.GetString(bytes);
                    var parsed = ParseApiPayload(text, reference.Id);
                    if (parsed.Kind == XResolveKind.Error && !resp.IsSuccessStatusCode && parsed.Message.StartsWith("公开解析结构异常", StringComparison.Ordinal))
                        parsed = parsed with { Message = $"公开解析暂时不可用（HTTP {(int)resp.StatusCode}）。" };
                    RdLog.Info("xapi", $"推文 {reference.Id} 公开解析 HTTP {(int)resp.StatusCode}（第{attempt}次）→ {parsed.Kind} 候选={parsed.Candidates.Count}");
                    last = parsed;
                    // 上游偶尔对刚发布的推文短暂返回墓碑/限流；非确定结果给一次短间隔重试，仍失败如实上报。
                    if (parsed.Kind is XResolveKind.Ok or XResolveKind.NoMedia) return parsed;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var why = ex is TaskCanceledException ? "请求超时" : ex.InnerException?.Message ?? ex.Message;
                RdLog.Warn("xapi", $"推文 {reference.Id} 公开解析失败（第{attempt}次）:: {ex.GetType().Name}: {why}");
                last = new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(), "公开解析请求失败：" + why);
            }
            if (attempt < 2) await Task.Delay(700, ct);
        }
        return last;
    }

    /// 纯函数：解析 fxtwitter v2 单条推文 JSON。离线自测直接调用，不触网。
    public static XResolveResult ParseApiPayload(string json, string statusId = "")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            return new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(), "公开解析结构异常：返回的不是有效 JSON。");
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(), "公开解析结构异常：顶层不是对象。");
            var code = Int(root, "code") ?? 0;
            if (!root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Object)
                return new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(),
                    code >= 400 ? $"公开解析暂时不可用（code {code}）。" : "公开解析结构异常：缺少 status。");
            var type = Str(status, "type");
            if (type == "tombstone")
            {
                var reason = Str(status, "reason") ?? "unavailable";
                return new XResolveResult(XResolveKind.Unavailable, Array.Empty<MediaCandidate>(), UnavailableMessage(reason));
            }
            if (type != "status")
            {
                if (code >= 400)
                    return new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(), $"公开解析暂时不可用（code {code}）。");
                return new XResolveResult(XResolveKind.Error, Array.Empty<MediaCandidate>(), "公开解析返回了未识别的状态类型。");
            }

            var title = BuildTitle(status);
            var candidates = new List<MediaCandidate>();
            if (!status.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Object)
                return new XResolveResult(XResolveKind.NoMedia, candidates, "该推文不含可下载的视频或图片。", title);

            var items = new List<JsonElement>();
            if (media.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Array)
                items.AddRange(all.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object));
            if (items.Count == 0)
            {
                foreach (var key in new[] { "videos", "photos" })
                    if (media.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                        items.AddRange(arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object));
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var videoIndex = 0;
            foreach (var item in items)
            {
                var kind = (Str(item, "type") ?? "").ToLowerInvariant();
                if (kind is "video" or "gif")
                {
                    videoIndex++;
                    var cand = BuildVideoCandidate(item, statusId, videoIndex, title);
                    if (cand != null && seen.Add(cand.Url)) candidates.Add(cand);
                }
                else if (kind == "photo")
                {
                    var raw = Str(item, "url");
                    if (!TrySafeMediaUrl(raw, out var url)) continue;
                    var ext = Path.GetExtension(new Uri(url).AbsolutePath).TrimStart('.').ToLowerInvariant();
                    if (!MediaExt.IsImage(ext) || !seen.Add(url)) continue;
                    candidates.Add(new MediaCandidate { Url = url, Ext = ext, Kind = "Image", Source = "x-public", Title = title });
                }
            }
            if (candidates.Count == 0)
                return new XResolveResult(XResolveKind.NoMedia, candidates, "该推文不含可下载的视频或图片。", title);
            return new XResolveResult(XResolveKind.Ok, candidates, "", title);
        }
    }

    private static MediaCandidate? BuildVideoCandidate(JsonElement item, string statusId, int index, string? title)
    {
        // (format, isH264)：优先 H.264 的 MP4（Windows 兼容性最好），没有 H.264 再接受其它编码的 MP4。
        var formats = new List<(QualityVariant Q, bool H264)>();
        var listedMp4 = new HashSet<string>(StringComparer.Ordinal);
        if (item.TryGetProperty("formats", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in arr.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object) continue;
                var container = (Str(f, "container") ?? "").ToLowerInvariant();
                var raw = Str(f, "url");
                if (container != "mp4" || !TrySafeMediaUrl(raw, out var url)) continue;
                if (!url.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
                    !new Uri(url).AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
                var (w, h) = ResolutionFromUrl(url);
                var bitrate = Long(f, "bitrate") ?? 0;
                var codec = (Str(f, "codec") ?? "").ToLowerInvariant();
                var h264 = codec is "" or "h264" or "avc1";
                formats.Add((new QualityVariant(w, h, bitrate, url), h264));
                listedMp4.Add(url);
            }
        }

        var variants = new List<QualityVariant>();
        if (formats.Count > 0)
        {
            var picked = formats.Any(x => x.H264) ? formats.Where(x => x.H264).ToList() : formats;
            variants.AddRange(picked.Select(x => x.Q).DistinctBy(q => q.Url));
        }

        // item.url 是最高档直链：formats 缺失时作为唯一档位；formats 未列出它时也补进来。
        if (TrySafeMediaUrl(Str(item, "url"), out var primary) &&
            new Uri(primary).AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
            !listedMp4.Contains(primary))
        {
            var (pw, ph) = ResolutionFromUrl(primary);
            if (pw == 0 || ph == 0) { pw = (int)(Long(item, "width") ?? 0); ph = (int)(Long(item, "height") ?? 0); }
            variants.Add(new QualityVariant(pw, ph, 0, primary));
        }

        if (variants.Count == 0)
        {
            // 只有 HLS 清单时按 Manifest 交回，由既有 HLS 下载器处理。
                if (TrySafeMediaUrl(Str(item, "url"), out var m3u8) &&
                new Uri(m3u8).AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var tiers = new List<string>();
                var wh = (int)(Long(item, "width") ?? 0);
                var hh = (int)(Long(item, "height") ?? 0);
                if (wh > 0 && hh > 0 && QualityFamily.TierOf(Math.Min(wh, hh)) is { } tier) tiers.Add(tier);
                return new MediaCandidate
                {
                    Url = m3u8, Ext = "m3u8", Kind = "Manifest", Source = "x-public", Tiers = tiers, Title = title,
                    ThumbnailUrl = TrySafeMediaUrl(Str(item, "thumbnail_url"), out var poster) ? poster : null,
                    PlayerFamily = $"x-{statusId}-v{index}",
                };
            }
            return null;
        }

        // 单档 GIF 之类 URL 不带分辨率：采用条目声明的宽高，档位判定才有依据。
        if (variants.Count == 1 && (variants[0].Width == 0 || variants[0].Height == 0))
        {
            var iw = (int)(Long(item, "width") ?? 0);
            var ih = (int)(Long(item, "height") ?? 0);
            if (iw > 0 && ih > 0) variants[0] = variants[0] with { Width = iw, Height = ih };
        }

        var ordered = variants
            .OrderByDescending(v => (long)v.Width * v.Height)
            .ThenByDescending(v => v.Bandwidth)
            .ToList();
        var tiersOrdered = ordered
            .Select(v => v.Width > 0 && v.Height > 0 ? QualityFamily.TierOf(Math.Min(v.Width, v.Height)) : null)
            .Where(t => t != null).Select(t => t!).Distinct(StringComparer.Ordinal).ToList();
        var best = ordered[0];
        var mediaId = Str(item, "id") ?? $"v{index}";
        return new MediaCandidate
        {
            Url = best.Url,
            Ext = "mp4",
            Kind = "Video",
            Source = "x-public",
            Tiers = tiersOrdered,
            Variants = ordered,
            Title = title,
            ThumbnailUrl = TrySafeMediaUrl(Str(item, "thumbnail_url"), out var posterUrl) ? posterUrl : null,
            PlayerFamily = $"x-{statusId}-{mediaId}",
            FamilyUrls = ordered.Skip(1).Select(v => v.Url).ToList() is { Count: > 0 } rest ? rest : null,
        };
    }

    private static string UnavailableMessage(string reason) => reason switch
    {
        "deleted" => "该推文已被删除。",
        "suspended" => "发布该推文的账号已被停用。",
        "private" => "该账号受保护，只有获批的关注者可见。",
        "blocked" => "该内容被平台屏蔽，当前不可见。",
        _ => "该推文当前不可用（可能已被删除、账号被停用/不存在，或内容受限）。",
    };

    private static string? BuildTitle(JsonElement status)
    {
        if (!status.TryGetProperty("author", out var author) || author.ValueKind != JsonValueKind.Object) return null;
        var name = Str(author, "name")?.Trim() ?? "";
        var screen = Str(author, "screen_name")?.Trim() ?? "";
        string title;
        if (name.Length > 0 && screen.Length > 0) title = $"{name} (@{screen})";
        else if (screen.Length > 0) title = "@" + screen;
        else title = name;
        return title.Length > 100 ? title[..100] : title.Length > 0 ? title : null;
    }

    /// 媒体只允许来自 X 的 twimg CDN，且必须通过 URL 安全策略；防止解析结果被注入内网/危险链接。
    internal static bool TrySafeMediaUrl(string? raw, out string url)
    {
        url = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!(uri.Host.Equals("twimg.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".twimg.com", StringComparison.OrdinalIgnoreCase))) return false;
        if (!UrlPolicy.EvaluateTextUrl(uri.AbsoluteUri).Allowed) return false;
        url = uri.AbsoluteUri;
        return true;
    }

    internal static (int W, int H) ResolutionFromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (0, 0);
        var m = UrlResolution.Match(uri.AbsolutePath);
        if (!m.Success) return (0, 0);
        return (int.Parse(m.Groups["w"].Value), int.Parse(m.Groups["h"].Value));
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static long? Long(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (long)d;
        return null;
    }

    private static int? Int(JsonElement obj, string name)
    {
        var n = Long(obj, name);
        return n.HasValue && n.Value is >= int.MinValue and <= int.MaxValue ? (int)n.Value : null;
    }
}
