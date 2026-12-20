// XSelfTest.cs — X 专用解析的离线自检（`Rip xtest`，无窗口、不触网）。
using System;
using System.Linq;

namespace Miliu.Probe;

public static class XSelfTest
{
    public static int Run()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=x-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }

        // ---------- 1. 链接识别 ----------
        var accepted = new (string Url, string Id)[]
        {
            ("https://x.com/QlQovTeT/status/2134689738661765405", "2134689738661765405"),
            ("https://twitter.com/jack/status/20?s=20", "20"),
            ("https://www.x.com/demo/status/123456/", "123456"),
            ("https://mobile.twitter.com/i/web/status/12345678901234567890", "12345678901234567890"),
            ("https://fxtwitter.com/demo/status/77/video/1", "77"),
            ("https://fixupx.com/demo/status/88/photo/1?x=1", "88"),
            ("http://x.com/i/status/99", "99"),
        };
        foreach (var (url, id) in accepted)
            Check(XResolver.TryParse(url, out var r) && r.Id == id, "parse-accept", $"{url} → {(r?.Id ?? "null")}（应 {id}）");

        var rejected = new[]
        {
            "https://example.com/demo/status/123",
            "https://x.com.evil.example/demo/status/123",
            "https://evilx.com/demo/status/123",
            "https://x.com/demo",
            "https://x.com/demo/statuses/123",
            "https://x.com/demo/status/abc",
            "https://x.com/demo/status/",
            "https://x.com/demo/status/00000",
            "https://x.com/demo/status/123456789012345678901",
            "https://x.com@evil.example/demo/status/123",
            "javascript:alert(1)//x.com/demo/status/123",
            "ftp://x.com/demo/status/123",
            "",
        };
        foreach (var url in rejected)
            Check(!XResolver.TryParse(url, out _), "parse-reject", $"不应识别：{url}");

        // ---------- 2. 正常多档视频 + 图片 ----------
        const string Rich = """
        {
          "code": 200,
          "status": {
            "type": "status", "id": "123", "text": "fixture",
            "author": {"name": "Demo User", "screen_name": "demo", "protected": false},
            "media": {
              "all": [
                {"type":"video","id":"vid1","width":1920,"height":1080,
                 "url":"https://video.twimg.com/amplify_video/1/vid/avc1/1920x1080/best.mp4?tag=29",
                 "thumbnail_url":"https://pbs.twimg.com/ext_tw_video_thumb/1/pu/img/poster.jpg?name=small",
                 "formats":[
                   {"container":"m3u8","codec":null,"bitrate":null,"url":"https://video.twimg.com/amplify_video/1/pl/master.m3u8?tag=29"},
                   {"container":"mp4","codec":"h264","bitrate":256000,"url":"https://video.twimg.com/amplify_video/1/vid/avc1/480x270/low.mp4?tag=29"},
                   {"container":"mp4","codec":"h264","bitrate":2176000,"url":"https://video.twimg.com/amplify_video/1/vid/avc1/1280x720/mid.mp4?tag=29"},
                   {"container":"mp4","codec":"h264","bitrate":10368000,"url":"https://video.twimg.com/amplify_video/1/vid/avc1/1920x1080/best.mp4?tag=29"},
                   {"container":"mp4","codec":"h264","bitrate":10368000,"url":"https://video.twimg.com/amplify_video/1/vid/avc1/1920x1080/best.mp4?tag=29"}
                 ]},
                {"type":"photo","id":"p1","width":3000,"height":2000,"url":"https://pbs.twimg.com/media/p1.jpg?name=orig"},
                {"type":"photo","id":"p2","format":"png","width":100,"height":100,"url":"https://pbs.twimg.com/media/p2.png?name=orig"}
              ],
              "videos": [],
              "photos": []
            }
          }
        }
        """;
        var rich = XResolver.ParseApiPayload(Rich, "123");
        Check(rich.Kind == XResolveKind.Ok && rich.Candidates.Count == 3, "rich-kind", $"{rich.Kind}，候选 {rich.Candidates.Count}（应 OK/3）");
        var v = rich.Candidates.FirstOrDefault(c => c.Kind == "Video");
        Check(v != null && v.Ext == "mp4" && v.Url.EndsWith("/1920x1080/best.mp4?tag=29", StringComparison.Ordinal),
            "best-variant", $"最高档应选 1080p：{v?.Url}");
        Check(v != null && string.Join(",", v.Tiers) == "1080p,720p", "tiers-desc", $"档位：{(v == null ? "null" : string.Join(",", v.Tiers))}（应 1080p,720p；480x270 的短边 270 非标准档不伪造，三个直链仍保留在档位表）");
        Check(v != null && v.Variants?.Count == 3 && v.FamilyUrls?.Count == 2, "variants-dedup",
            $"档位表 {v?.Variants?.Count}（应 3，重复项去重），备用链 {v?.FamilyUrls?.Count}（应 2）");
        Check(rich.Candidates.Count(c => c.Kind == "Image" && c.Ext == "jpg" || c.Kind == "Image" && c.Ext == "png") == 2, "photos-kind", "两张图片应为 Image/jpg 与 Image/png");
        Check(rich.Title == "Demo User (@demo)" && v?.Source == "x-public", "title-source", $"标题={rich.Title}；来源={v?.Source}");
        Check(v != null && !v.Tiers.Contains("2160p") && v.Variants!.All(q => q.Url.Contains("twimg.com") && !q.Url.Contains("m3u8")),
            "direct-mp4-only", "直链档位全部是 twimg MP4，不混入 m3u8");
        Check(v?.ThumbnailUrl == "https://pbs.twimg.com/ext_tw_video_thumb/1/pu/img/poster.jpg?name=small",
            "poster-kept", $"公开解析的视频封面应保留给缩略图直载：{v?.ThumbnailUrl}");

        // ---------- 3. 编码偏好：H.264 优先于更高清的 VP9/AV1 ----------
        const string Codecs = """
        {"code":200,"status":{"type":"status","id":"2","author":{"name":"C","screen_name":"c"},"media":{"all":[
          {"type":"video","id":"v","width":1920,"height":1080,"url":"https://video.twimg.com/x/vid/av1/1920x1080/a.mp4?tag=1",
           "formats":[
             {"container":"mp4","codec":"av1","bitrate":9000000,"url":"https://video.twimg.com/x/vid/av1/1920x1080/a.mp4?tag=1"},
             {"container":"mp4","codec":"h264","bitrate":2176000,"url":"https://video.twimg.com/x/vid/avc1/1280x720/h.mp4?tag=1"}
           ]}]}}}
        """;
        var codecs = XResolver.ParseApiPayload(Codecs);
        var cv = codecs.Candidates.FirstOrDefault(c => c.Kind == "Video");
        Check(cv != null && cv.Url.EndsWith("/1280x720/h.mp4?tag=1", StringComparison.Ordinal) && cv.Variants?.Count == 1,
            "prefer-h264", $"应选 H.264 720p 而不是 AV1 1080p：{cv?.Url}（档位数 {cv?.Variants?.Count}）");

        // ---------- 4. 竖屏单档（tweet_video 无分辨率段，用条目宽高）----------
        const string Gif = """
        {"code":200,"status":{"type":"status","id":"3","author":{"name":"G","screen_name":"g"},"media":{"all":[
          {"type":"gif","id":"g1","url":"https://video.twimg.com/tweet_video/abc.mp4","width":800,"height":800,
           "formats":[{"container":"mp4","codec":"h264","bitrate":0,"url":"https://video.twimg.com/tweet_video/abc.mp4"}]}]}}}
        """;
        var gif = XResolver.ParseApiPayload(Gif);
        var gv = gif.Candidates.FirstOrDefault(c => c.Kind == "Video");
        Check(gv != null && gv.Ext == "mp4" && gv.Tiers.SequenceEqual(new[] { "720p" }) && gv.Variants![0].Width == 800,
            "gif-single", $"单档 GIF：{gv?.Kind}/{gv?.Ext} 档位={string.Join(",", gv?.Tiers ?? new())} 宽={gv?.Variants?[0].Width}");

        // ---------- 5. 仅 m3u8 时交回 Manifest ----------
        const string HlsOnly = """
        {"code":200,"status":{"type":"status","id":"4","author":{"name":"H","screen_name":"h"},"media":{"videos":[
          {"type":"video","id":"h1","url":"https://video.twimg.com/amplify_video/4/pl/only.m3u8?tag=29","width":1280,"height":720,
           "formats":[{"container":"m3u8","codec":"h264","url":"https://video.twimg.com/amplify_video/4/pl/only.m3u8?tag=29"}]}]}}}
        """;
        var hls = XResolver.ParseApiPayload(HlsOnly);
        var hv = hls.Candidates.FirstOrDefault();
        Check(hv != null && hv.Kind == "Manifest" && hv.Ext == "m3u8" && hv.Tiers.SequenceEqual(new[] { "720p" }),
            "hls-fallback", $"无 MP4 时：{hv?.Kind}/{hv?.Ext} 档位={string.Join(",", hv?.Tiers ?? new())}");

        // ---------- 6. 墓碑/不可用/无媒体/异常 ----------
        const string Tomb = """{"code":404,"status":{"type":"tombstone","reason":"unavailable","message":"This post is unavailable"},"thread":null,"author":null}""";
        var tomb = XResolver.ParseApiPayload(Tomb, "2134689738661765405");
        Check(tomb.Kind == XResolveKind.Unavailable && tomb.Message.Contains("不可用") && tomb.Candidates.Count == 0,
            "tombstone", $"{tomb.Kind}：{tomb.Message}");
        const string Suspended = """{"code":404,"status":{"type":"tombstone","reason":"suspended","message":"x"}}""";
        Check(XResolver.ParseApiPayload(Suspended).Message.Contains("停用"), "tombstone-suspended", XResolver.ParseApiPayload(Suspended).Message);
        const string NoMedia = """{"code":200,"status":{"type":"status","id":"6","author":{"name":"N","screen_name":"n"},"media":{}}}""";
        var none = XResolver.ParseApiPayload(NoMedia);
        Check(none.Kind == XResolveKind.NoMedia && none.Candidates.Count == 0 && none.Title == "N (@n)", "no-media", $"{none.Kind}：{none.Message}");
        var bad = XResolver.ParseApiPayload("not json");
        Check(bad.Kind == XResolveKind.Error && bad.Candidates.Count == 0, "malformed", $"{bad.Kind}：{bad.Message}");
        var err = XResolver.ParseApiPayload("""{"code":429,"message":"rate limited"}""");
        Check(err.Kind == XResolveKind.Error && err.Message.Contains("429"), "api-error", $"{err.Kind}：{err.Message}");

        // ---------- 7. 媒体 URL 安全边界：只信 twimg.com 的 HTTPS ----------
        const string Hostile = """
        {"code":200,"status":{"type":"status","id":"7","author":{"name":"S","screen_name":"s"},"media":{"all":[
          {"type":"video","id":"bad1","url":"https://127.0.0.1/private.mp4","formats":[{"container":"mp4","codec":"h264","url":"https://127.0.0.1/private.mp4"}]},
          {"type":"video","id":"bad2","url":"https://video.twimg.com.evil.example/a.mp4","formats":[{"container":"mp4","codec":"h264","url":"https://video.twimg.com.evil.example/a.mp4"}]},
          {"type":"photo","id":"bad3","url":"http://pbs.twimg.com/media/http.jpg"},
          {"type":"photo","id":"bad4","url":"javascript:alert(1)//pbs.twimg.com/a.jpg"},
          {"type":"photo","id":"good","url":"https://pbs.twimg.com/media/ok.jpg?name=orig"}
        ]}}}
        """;
        var hostile = XResolver.ParseApiPayload(Hostile);
        Check(hostile.Kind == XResolveKind.Ok && hostile.Candidates.Count == 1 &&
              hostile.Candidates[0].Url == "https://pbs.twimg.com/media/ok.jpg?name=orig" && hostile.Candidates[0].Kind == "Image",
            "url-allowlist", $"恶意/非法媒体链接应全部丢弃，仅留合法 twimg 图片：{string.Join(" | ", hostile.Candidates.Select(c => c.Url))}");

        Console.WriteLine($"[Info/xtest] {total - fail}/{total} 通过");
        return fail == 0 ? 0 : 1;
    }
}
