// XGraphqlParser.cs — 从已登录 X 页面实际收到的 GraphQL JSON 里只提取「目标推文」自己的媒体。
//   目的：登录后的首页/详情响应常夹带推荐时间线里几十条别的推文；之前按正则扫整个响应体，
//   会把整页视频都当成候选。这里按 rest_id 精确匹配目标推文，只读它的 extended_entities.media，
//   不读取正文、不保存响应体，纯函数便于离线回归。
using System.IO;
using System.Text.Json;
using Miliu.Infra;

namespace Miliu.Probe;

public static class XGraphqlParser
{
    /// 从已登录 X 的服务端渲染 HTML 中提取：页面把 TweetResultByRestId / TweetDetail JSON
    /// 作为转义后的 JavaScript 字符串字面量内嵌在 <script> 里。只解码包含目标 ID 的字符串字面量，
    /// 再交给同一套 JSON 结构化解析，不执行页面脚本、不扫描整页 URL。
    public static List<MediaCandidate> ExtractFocalMediaFromHtml(string html, string statusId, string? title = null)
    {
        var results = new List<MediaCandidate>();
        if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(statusId)) return results;
        var seenLiterals = new HashSet<int>();
        var seenUrls = new HashSet<string>(StringComparer.Ordinal);
        int from = 0;
        while (true)
        {
            int at = html.IndexOf(statusId, from, StringComparison.Ordinal);
            if (at < 0) break;
            from = at + statusId.Length;
            int q1 = PrevRawQuote(html, at), q2 = NextRawQuote(html, at);
            if (q1 < 0 || q2 <= at || q2 - q1 > 2 * 1024 * 1024 || !seenLiterals.Add(q1)) continue;
            string decoded;
            try
            {
                var literal = html.Substring(q1, q2 - q1 + 1);
                decoded = JsonSerializer.Deserialize<string>(literal) ?? "";
            }
            catch { continue; }
            var trimmed = decoded.TrimStart();
            if (!trimmed.StartsWith('{')) continue;
            foreach (var c in ExtractFocalMedia(decoded, statusId, title))
                if (seenUrls.Add(c.Url)) results.Add(c);
        }
        return results;
    }

    private static int PrevRawQuote(string s, int pos)
    {
        for (int i = pos - 1; i >= 0; i--)
            if (s[i] == '"' && BackslashesBefore(s, i) % 2 == 0) return i;
        return -1;
    }

    private static int NextRawQuote(string s, int pos)
    {
        for (int i = pos + 1; i < s.Length; i++)
            if (s[i] == '"' && BackslashesBefore(s, i) % 2 == 0) return i;
        return -1;
    }

    private static int BackslashesBefore(string s, int pos)
    {
        int n = 0;
        for (int i = pos - 1; i >= 0 && s[i] == '\\'; i--) n++;
        return n;
    }

    /// 解析一条响应文本；不是 JSON、没出现目标推文或解析失败都返回空列表，不抛异常。
    public static List<MediaCandidate> ExtractFocalMedia(string json, string statusId, string? title = null)
    {
        var results = new List<MediaCandidate>();
        if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(statusId) || !json.Contains(statusId, StringComparison.Ordinal))
            return results;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128, AllowTrailingCommas = true }); }
        catch (JsonException) { return results; }
        using (doc)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Walk(doc.RootElement, statusId, title, results, seen);
        }
        return results;
    }

    private static void Walk(JsonElement el, string statusId, string? title, List<MediaCandidate> results, HashSet<string> seen)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (IsFocalTweet(el, statusId))
            {
                ExtractFromTweet(el, statusId, title, results, seen);
                return;   // 目标推文内部的引用推文不属于本次输入，不向下误采
            }
            foreach (var p in el.EnumerateObject())
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    Walk(p.Value, statusId, title, results, seen);
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    Walk(item, statusId, title, results, seen);
        }
    }

    private static bool IsFocalTweet(JsonElement obj, string statusId)
    {
        var rest = Str(obj, "rest_id") ?? Scalar(obj, "rest_id");
        if (!string.Equals(rest, statusId, StringComparison.Ordinal)) return false;
        return obj.TryGetProperty("legacy", out var legacy) && legacy.ValueKind == JsonValueKind.Object;
    }

    private static void ExtractFromTweet(JsonElement tweet, string statusId, string? title, List<MediaCandidate> results, HashSet<string> seen)
    {
        var legacy = tweet.GetProperty("legacy");
        var lists = new List<JsonElement>();
        // 2026-12 已登录 X 的 TweetResult 把完整媒体（含 video_info）放在 result.media_entities2；
        // legacy.extended_entities 用于较旧/其他响应形态；两者都没有时才退回 legacy.entities.media。
        if (tweet.TryGetProperty("media_entities2", out var modern) && modern.ValueKind == JsonValueKind.Array && modern.GetArrayLength() > 0)
            lists.Add(modern);
        if (legacy.TryGetProperty("extended_entities", out var ext) && ext.ValueKind == JsonValueKind.Object &&
            ext.TryGetProperty("media", out var extMedia) && extMedia.ValueKind == JsonValueKind.Array)
            lists.Add(extMedia);
        if (lists.Count == 0 && legacy.TryGetProperty("entities", out var ent) && ent.ValueKind == JsonValueKind.Object &&
            ent.TryGetProperty("media", out var entMedia) && entMedia.ValueKind == JsonValueKind.Array)
            lists.Add(entMedia);
        if (lists.Count == 0) return;
        int idx = 0;
        foreach (var item in lists.SelectMany(l => l.EnumerateArray()))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            idx++;
            var type = (Str(item, "type") ?? "").ToLowerInvariant();
            if (type is "video" or "animated_gif")
            {
                var cand = BuildVideo(tweet, item, statusId, idx, title);
                if (cand != null && seen.Add(cand.Url)) results.Add(cand);
            }
            else if (type == "photo")
            {
                var raw = Str(item, "media_url_https") ?? Str(item, "media_url");
                if (!XResolver.TrySafeMediaUrl(raw, out var url)) continue;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) continue;
                var extName = Path.GetExtension(u.AbsolutePath).TrimStart('.').ToLowerInvariant();
                if (!MediaExt.IsImage(extName)) continue;
                // 图片要原图；视频封面则用较轻的小图。
                var full = string.IsNullOrEmpty(u.Query) ? url + "?name=orig" : url;
                if (seen.Add(full))
                    results.Add(new MediaCandidate { Url = full, Ext = extName, Kind = "Image", Source = "x-auth", Title = title, ThumbnailUrl = full });
            }
        }
    }

    private static MediaCandidate? BuildVideo(JsonElement tweet, JsonElement item, string statusId, int index, string? title)
    {
        var (iw, ih) = Dimensions(item);
        var posterRaw = Str(item, "media_url_https") ?? Str(item, "media_url");
        string? poster = XResolver.TrySafeMediaUrl(posterRaw, out var p) ? p : null;

        var mp4 = new List<QualityVariant>();
        var hls = new List<string>();
        if (item.TryGetProperty("video_info", out var vi) && vi.ValueKind == JsonValueKind.Object &&
            vi.TryGetProperty("variants", out var vars) && vars.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in vars.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Object) continue;
                var raw = Str(v, "url");
                if (!XResolver.TrySafeMediaUrl(raw, out var url)) continue;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) continue;
                var path = u.AbsolutePath;
                var ct = (Str(v, "content_type") ?? "").ToLowerInvariant();
                if (path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    var (w, h) = XResolver.ResolutionFromUrl(url);
                    var bitrate = Long(v, "bitrate") ?? 0;
                    mp4.Add(new QualityVariant(w, h, bitrate, url));
                }
                else if (ct.Contains("mpegurl", StringComparison.Ordinal) || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    hls.Add(url);
                }
            }
        }
        var mediaId = Str(item, "id_str") ?? Scalar(item, "id_str") ?? $"v{index}";

        if (mp4.Count == 0)
        {
            if (hls.Count > 0)
            {
                var tiers = new List<string>();
                if (iw > 0 && ih > 0 && QualityFamily.TierOf(Math.Min(iw, ih)) is { } t) tiers.Add(t);
                return new MediaCandidate
                {
                    Url = hls[0], Ext = "m3u8", Kind = "Manifest", Source = "x-auth", Tiers = tiers,
                    Title = title, ThumbnailUrl = poster, PlayerFamily = $"x-{statusId}-{mediaId}",
                };
            }
            return null;
        }

        var distinct = mp4.GroupBy(v => v.Url, StringComparer.Ordinal).Select(g => g.First()).ToList();
        if (distinct.Count == 1 && (distinct[0].Width == 0 || distinct[0].Height == 0) && iw > 0 && ih > 0)
            distinct[0] = distinct[0] with { Width = iw, Height = ih };
        var ordered = distinct
            .OrderByDescending(v => (long)v.Width * v.Height)
            .ThenByDescending(v => v.Bandwidth)
            .ToList();
        var tiersOrdered = ordered
            .Select(v => v.Width > 0 && v.Height > 0 ? QualityFamily.TierOf(Math.Min(v.Width, v.Height)) : null)
            .Where(v => v != null).Select(v => v!).Distinct(StringComparer.Ordinal).ToList();
        return new MediaCandidate
        {
            Url = ordered[0].Url, Ext = "mp4", Kind = "Video", Source = "x-auth",
            Tiers = tiersOrdered, Variants = ordered, Title = title, ThumbnailUrl = poster,
            PlayerFamily = $"x-{statusId}-{mediaId}",
            FamilyUrls = ordered.Skip(1).Select(v => v.Url).ToList() is { Count: > 0 } rest ? rest : null,
        };
    }

    private static (int W, int H) Dimensions(JsonElement media)
    {
        if (media.TryGetProperty("original_info", out var oi) && oi.ValueKind == JsonValueKind.Object)
        {
            var w = (int)(Long(oi, "width") ?? 0);
            var h = (int)(Long(oi, "height") ?? 0);
            if (w > 0 && h > 0) return (w, h);
        }
        if (media.TryGetProperty("sizes", out var sizes) && sizes.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "large", "medium", "small" })
                if (sizes.TryGetProperty(key, out var s) && s.ValueKind == JsonValueKind.Object)
                {
                    var w = (int)(Long(s, "w") ?? 0);
                    var h = (int)(Long(s, "h") ?? 0);
                    if (w > 0 && h > 0) return (w, h);
                }
        }
        return (0, 0);
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string? Scalar(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
    }

    private static long? Long(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (long)d;
        return null;
    }
}
