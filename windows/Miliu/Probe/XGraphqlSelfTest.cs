// XGraphqlSelfTest.cs — 登录态 X GraphQL 结构化提取的离线回归（`Rip xtest` 调用，不触网）。
using System;
using System.Linq;
using System.Text.Json;

namespace Miliu.Probe;

public static class XGraphqlSelfTest
{
    public static int Run()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=xg-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }

        const string Timeline = """
        {
          "data": {"threaded_conversation_with_injections_v2": {"instructions": [{"type":"TimelineAddEntries","entries":[
            {"entryId":"tweet-111","content":{"itemContent":{"tweet_results":{"result":{
              "__typename":"Tweet","rest_id":"111",
              "core":{"user_results":{"result":{"legacy":{"screen_name":"demo","name":"Demo"}}}},
              "legacy":{"id_str":"111","full_text":"fixture text must never be used",
                "extended_entities":{"media":[
                  {"id_str":"v1","type":"video",
                   "media_url_https":"https://pbs.twimg.com/ext_tw_video_thumb/1/pu/img/poster.jpg?name=small",
                   "original_info":{"width":1920,"height":1080},
                   "video_info":{"variants":[
                     {"bitrate":256000,"content_type":"video/mp4","url":"https://video.twimg.com/amplify_video/1/vid/avc1/480x270/low.mp4?tag=29"},
                     {"content_type":"application/x-mpegURL","url":"https://video.twimg.com/amplify_video/1/pl/master.m3u8?tag=29"},
                     {"bitrate":10368000,"content_type":"video/mp4","url":"https://video.twimg.com/amplify_video/1/vid/avc1/1920x1080/best.mp4?tag=29\u0026v=abc"},
                     {"bitrate":2176000,"content_type":"video/mp4","url":"https://video.twimg.com/amplify_video/1/vid/avc1/1280x720/mid.mp4?tag=29"}
                   ]}},
                  {"id_str":"p1","type":"photo","media_url_https":"https://pbs.twimg.com/media/photo1.jpg","original_info":{"width":3000,"height":2000}}
                ]}
              },
              "quoted_status_result":{"result":{"__typename":"Tweet","rest_id":"999","legacy":{"id_str":"999",
                "extended_entities":{"media":[{"id_str":"q1","type":"video","video_info":{"variants":[
                  {"bitrate":888000,"content_type":"video/mp4","url":"https://video.twimg.com/quoted/999.mp4?tag=29"}]}}]}}}}
            }}}}},
            {"entryId":"tweet-222","content":{"itemContent":{"tweet_results":{"result":{
              "__typename":"Tweet","rest_id":"222","legacy":{"id_str":"222",
                "extended_entities":{"media":[{"id_str":"other","type":"video","video_info":{"variants":[
                  {"bitrate":888000,"content_type":"video/mp4","url":"https://video.twimg.com/amplify_video/222/vid/avc1/1280x720/other.mp4?tag=29"}]}}]}}
            }}}}}
          ]}]}}
        }
        """;

        var got = XGraphqlParser.ExtractFocalMedia(Timeline, "111", "Target Title");
        Check(got.Count == 2, "only-focal", $"整页有目标推文、引用推文和另一条推荐：只应返回目标自己的 1 视频 + 1 图片，实际 {got.Count} 条");
        Check(!got.Any(c => c.Url.Contains("quoted/999") || c.Url.Contains("other.mp4") || c.Url.Contains("222")),
            "drop-recommended-quote", "推荐时间线里的 other.mp4 与目标推文内引用的 quoted/999.mp4 都不得混入");
        var v = got.FirstOrDefault(c => c.Kind == "Video");
        Check(v != null && v.Source == "x-auth" && v.Ext == "mp4", "video-kind", $"目标视频来源={v?.Source}/{v?.Ext}");
        Check(v != null && v.Url.EndsWith("/1920x1080/best.mp4?tag=29&v=abc", StringComparison.Ordinal) &&
              !v.Url.Contains('\\') && !v.Url.Contains("%5C"), "json-escaped-url-clean", $"最高档直链应干净无转义残渣：{v?.Url}");
        Check(v != null && string.Join(",", v.Tiers) == "1080p,720p", "video-tiers", $"档位：{string.Join(",", v?.Tiers ?? new())}");
        Check(v?.Variants?.Count == 3 && v.FamilyUrls?.Count == 2 && v.Variants.All(q => !q.Url.EndsWith(".m3u8?tag=29")),
            "mp4-variants", $"应保留 3 个 MP4 直链档位，排除 m3u8；实际 {v?.Variants?.Count}");
        Check(v?.ThumbnailUrl == "https://pbs.twimg.com/ext_tw_video_thumb/1/pu/img/poster.jpg?name=small",
            "poster-from-graphql", $"应取媒体自带的真实封面：{v?.ThumbnailUrl}");
        Check(got.Any(c => c.Kind == "Image" && c.Ext == "jpg" && c.Url.StartsWith("https://pbs.twimg.com/media/photo1.jpg", StringComparison.Ordinal)),
            "photo-from-focal", "目标推文自带的图片应保留");
        Check(v?.Title == "Target Title" && v.PlayerFamily == "x-111-v1", "title-family", $"标题={v?.Title} family={v?.PlayerFamily}");

        // TweetWithVisibilityResults 包装：真正的 Tweet 在 .tweet 下，仍须命中。
        const string Wrapped = """
        {"data":{"x":{"result":{"__typename":"TweetWithVisibilityResults","tweet":{"__typename":"Tweet","rest_id":"321","legacy":{"id_str":"321","extended_entities":{"media":[
          {"id_str":"w1","type":"video","original_info":{"width":1280,"height":720},"video_info":{"variants":[
            {"bitrate":2176000,"content_type":"video/mp4","url":"https://video.twimg.com/amplify_video/321/vid/avc1/1280x720/w.mp4?tag=29"}]}}]}}}}}}}
        """;
        var wrapped = XGraphqlParser.ExtractFocalMedia(Wrapped, "321");
        Check(wrapped.Count == 1 && wrapped[0].Url.EndsWith("/w.mp4?tag=29") && wrapped[0].Tiers.SequenceEqual(new[] { "720p" }),
            "visibility-wrapper", $"TweetWithVisibilityResults 嵌套仍可提取：{wrapped.Count} 条 / {string.Join(",", wrapped.FirstOrDefault()?.Tiers ?? new())}");

        Check(XGraphqlParser.ExtractFocalMedia(Timeline, "333").Count == 0, "absent-target", "响应里没有目标 ID 时必须返回空，不得拿别的推文充数");
        Check(XGraphqlParser.ExtractFocalMedia("not json", "111").Count == 0, "malformed", "非 JSON 安全返回空");
        const string TextOnly = """{"data":{"tweet":{"rest_id":"111","legacy":{"id_str":"111","full_text":"no media"}}}}""";
        Check(XGraphqlParser.ExtractFocalMedia(TextOnly, "111").Count == 0, "text-only", "目标推文没有媒体时返回空");
        const string Hostile = """
        {"data":{"tweet":{"rest_id":"111","legacy":{"extended_entities":{"media":[{"type":"video","video_info":{"variants":[
          {"content_type":"video/mp4","url":"https://127.0.0.1/private.mp4"},
          {"content_type":"video/mp4","url":"http://video.twimg.com/plain-http.mp4"},
          {"content_type":"video/mp4","url":"https://video.twimg.com.evil.example/fake.mp4"}]}}]}}}}}
        """;
        Check(XGraphqlParser.ExtractFocalMedia(Hostile, "111").Count == 0, "url-allowlist", "非 twimg HTTPS 的变体全部丢弃");

        // 2026-12-21 真机结构：完整媒体在 result.media_entities2，而 legacy.entities.media 只剩 expanded_url；
        // 已登录 X 把整个 JSON 再作为转义字符串嵌在服务端 HTML 的 <script> 里。
        const string ModernInner = """
        {"data":{"tweet_result_by_rest_id":{"id":"VHdlZXRSZXN1bHRzOjExMQ==","rest_id":"111","result":{
          "__typename":"Tweet","rest_id":"111",
          "legacy":{"id_str":"111","entities":{"media":[{"expanded_url":"https://x.com/demo/status/111/video/1"}]}},
          "media_entities2":[{"__typename":"ApiMediaEntity","id_str":"9001","type":"video",
            "media_url_https":"https://pbs.twimg.com/amplify_video_thumb/9001/img/poster.jpg",
            "original_info":{"width":1280,"height":720},
            "video_info":{"duration_millis":69766,"variants":[
              {"content_type":"application/x-mpegURL","url":"https://video.twimg.com/amplify_video/9001/pl/master.m3u8?tag=29"},
              {"content_type":"video/mp4","bitrate":256000,"url":"https://video.twimg.com/amplify_video/9001/vid/avc1/480x270/low.mp4?tag=29"},
              {"content_type":"video/mp4","bitrate":2176000,"url":"https://video.twimg.com/amplify_video/9001/vid/avc1/1280x720/high.mp4?tag=29\u0026v=xyz"}
            ]}}
          ]
        }}}}
        """;
        var modern = XGraphqlParser.ExtractFocalMedia(ModernInner, "111", "Modern");
        var mv = modern.FirstOrDefault(c => c.Kind == "Video");
        Check(modern.Count == 1 && mv != null && mv.Url.EndsWith("/high.mp4?tag=29&v=xyz", StringComparison.Ordinal),
            "modern-media-entities2", $"新版 media_entities2：候选 {modern.Count} 最高档 {mv?.Url}");
        Check(mv != null && mv.Variants?.Count == 2 && string.Join(",", mv.Tiers) == "720p" &&
              mv.ThumbnailUrl == "https://pbs.twimg.com/amplify_video_thumb/9001/img/poster.jpg",
            "modern-poster-variants", $"新版封面={mv?.ThumbnailUrl} 档位={string.Join(",", mv?.Tiers ?? new())} 直链数={mv?.Variants?.Count}");

        var literal = JsonSerializer.Serialize(ModernInner);
        var noiseLiteral = JsonSerializer.Serialize("""{"data":{"tweet":{"rest_id":"222","legacy":{"extended_entities":{"media":[{"type":"video","video_info":{"variants":[{"content_type":"video/mp4","url":"https://video.twimg.com/noise/222.mp4"}]}}]}}}}}""");
        var html = "<html><head><meta property=\"og:url\" content=\"https://x.com/demo/status/111\"></head><body>" +
                   "<script>self.$R = " + literal + ";</script><script>const noise=" + noiseLiteral + ";</script></body></html>";
        var embedded = XGraphqlParser.ExtractFocalMediaFromHtml(html, "111");
        Check(embedded.Count == 1 && embedded[0].Url.EndsWith("/high.mp4?tag=29&v=xyz", StringComparison.Ordinal) &&
              embedded[0].ThumbnailUrl != null && embedded[0].Source == "x-auth",
            "decode-html-embedded-json", $"从服务端 HTML 的转义字符串提取目标媒体：{embedded.Count} 条，封面={embedded[0].ThumbnailUrl != null}，未混入另一段 JSON 的噪声");
        Check(XGraphqlParser.ExtractFocalMediaFromHtml("<html>broken <script>\"{\\\"rest_id\\\":\\\"111\\\"</script></html>", "111").Count == 0,
            "html-malformed-safe", "坏转义/截断 HTML 安全返回空");

        Console.WriteLine($"[Info/xgtest] {total - fail}/{total} 通过");
        return fail == 0 ? 0 : 1;
    }
}
