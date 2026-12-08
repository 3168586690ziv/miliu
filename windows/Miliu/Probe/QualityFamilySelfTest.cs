// 临时自检：同族判据的用例（验证后由调用方决定去留）
using System;

namespace Miliu.Probe;

public static class QualityFamilySelfTest
{
    public static int Run()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=qf-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        bool Same(string a, string b) =>
            QualityFamily.Same(new Uri(a), new Uri(b));

        // 1. 分辨率目录形态：必须同族
        Check(Same("https://x.com/vid/480x852/a.mp4", "https://x.com/vid/720x1280/a.mp4"),
            "res-dir", "480x852 vs 720x1280 同段视频");

        // 2. 文件名后缀形态：必须同族
        Check(Same("https://x.com/v/movie-720p.mp4", "https://x.com/v/movie-1080p.mp4"),
            "res-suffix", "movie-720p vs movie-1080p");

        // 3. 不同视频：不得误并
        Check(!Same("https://x.com/v/movie1-720p.mp4", "https://x.com/v/movie2-1080p.mp4"),
            "no-false-merge", "主干名不同不得合并");

        // 4. 不同 host：不得合并
        Check(!Same("https://a.com/vid/720x1280/a.mp4", "https://b.com/vid/480x852/a.mp4"),
            "diff-host", "不同 host 不得合并");

        // 5. 不同扩展名：不得合并
        Check(!Same("https://x.com/vid/720x1280/a.mp4", "https://x.com/vid/480x852/a.webm"),
            "diff-ext", "不同扩展名不得合并");

        // 6. 共同前缀为空：不得合并
        Check(!Same("https://x.com/480x852/a.mp4", "https://x.com/720x1280/b.mp4"),
            "no-prefix", "首段就是分辨率、共同前缀为空");

        // 7. 清单与直链同族
        Check(Same("https://x.com/media/abc/index.m3u8", "https://x.com/media/abc/index.mp4"),
            "manifest-direct", "同目录 m3u8 vs mp4");

        // 8. 档位推断
        Check(QualityFamily.TierFromUrl("https://x.com/vid/720x1280/a.mp4") == "720p",
            "tier-dir", "目录 720x1280 → 720p");
        Check(QualityFamily.TierFromUrl("https://x.com/v/movie-1080p.mp4") == "1080p",
            "tier-suffix", "后缀 1080p → 1080p");

        // 9. 非标准档不伪造
        Check(QualityFamily.TierFromUrl("https://x.com/vid/320x568/a.mp4") == null,
            "no-fake-tier", "320x568 低清不生成档位");

        // 10-13. 跨 CDN 镜像判据（实测 hanime2：同一段视频在不同镜像域名同名同档）
        static MediaCandidate mk(string url, string tier) => new()
        {
            Url = url, Kind = "Video", Ext = "mp4",
            Tiers = tier.Length > 0 ? new List<string> { tier } : new List<string>(),
        };
        Check(QualityFamily.SameMirror(
                mk("https://a.cdn1.com/409661-720p.mp4", "720p"),
                mk("https://b.cdn2.com/409661-720p.mp4", "720p")),
            "mirror-cross-cdn", "不同 CDN 同名同档 → 同族");
        Check(!QualityFamily.SameMirror(
                mk("https://a.cdn1.com/409661-720p.mp4", "720p"),
                mk("https://b.cdn2.com/409661-1080p.mp4", "1080p")),
            "mirror-diff-tier", "同名不同档不合并");
        Check(!QualityFamily.SameMirror(
                mk("https://a.cdn1.com/movie1-720p.mp4", "720p"),
                mk("https://b.cdn2.com/movie2-720p.mp4", "720p")),
            "mirror-diff-stem", "同名档但主干不同不合并");
        Check(QualityFamily.SameMirror(
                mk("https://a.cdn1.com/409661-720p.mp4", ""),
                mk("https://b.cdn2.com/409661-720p.mp4", "")),
            "mirror-tier-from-url", "无显式档位但文件名带 720p → 从 URL 推断出档位，仍可合并");

        // 14-16. 页面杂物过滤（实测 hanime2 409661：playhubconnect 广告 ×3 + bkcdn 推广片 ×1）
        List<MediaCandidate> Rows(params (string url, string tier)[] items) => items.Select(t =>
            new MediaCandidate { Url = t.url, Kind = "Video", Ext = "mp4", Tiers = t.tier.Length > 0 ? new List<string> { t.tier } : new List<string>() }).ToList();
        // 14. 同 host 有带档位正片 → 第三方无档位行全部过滤
        var hanime = Rows(
            ("https://www.hanime2.org/jmpres/27,x/409661-1080p.mp4?secure=a", "1080p"),
            ("https://playhubconnect.com/bn/16e/61b/7bb/ad1.mp4", ""),
            ("https://z6v2p9a8.bkcdn.net/library/895482/preview.mp4", ""));
        Check(ProbeService.FilterPageJunk(hanime, "https://www.hanime2.org/watch?v=409661").Count == 1,
            "junk-filter-hanime", "同 host 正片在场：第三方无档位行（广告/推广）全过滤");
        // 15. 安全阀：页面没有同 host 带档位正片（正片在第三方 CDN）→ 一律不过滤
        var foreignMain = Rows(
            ("https://z6v2p9a8.bkcdn.net/library/895482/main.mp4", ""),
            ("https://playhubconnect.com/bn/16e/61b/7bb/ad1.mp4", ""));
        Check(ProbeService.FilterPageJunk(foreignMain, "https://www.hanime2.org/watch?v=409661").Count == 2,
            "junk-filter-safety", "无同 host 正片时不过滤（防误杀外链正片）");
        // 16. 同 host 无档位行保留（可能是正片变体）
        var sameHost = Rows(
            ("https://www.hanime2.org/jmpres/27,x/409661-1080p.mp4?secure=a", "1080p"),
            ("https://www.hanime2.org/jmpres/27,x/clip.mp4", ""),
            ("https://playhubconnect.com/bn/x/ad1.mp4", ""));
        Check(ProbeService.FilterPageJunk(sameHost, "https://www.hanime2.org/watch?v=409661").Count == 2,
            "junk-filter-same-host", "同 host 无档位行保留，仍滤第三方");

        Console.WriteLine($"[Info/qf] {total - fail}/{total} 通过");
        return fail;
    }
}
