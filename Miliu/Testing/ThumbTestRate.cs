// ThumbTestRate.cs — 缩略图成功率/速度批量实测（thumbtest -rate 模式）。
//   用法：Miliu.exe thumbtest <列表页URL> -rate [-pages N] [-videos N]
//   口径与真实使用一致：列表页抽子页 → 逐页完整双腿探测（静态+动态）→ 每个视频/清单族
//   按 UI 同款 ThumbnailService.GetAsync 取一次图（referer = 该页 FinalUrl）→ 成功率+耗时。
//   成功 = 出图非 null；目标线 80%。输出全 ASCII，重定向后可直接 grep。
using System.Diagnostics;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Miliu.Probe;
using Miliu.Preview;

namespace Miliu.Testing;

public static class ThumbTestRate
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static ThumbTestRate()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
    }

    public static async Task RunAsync(List<string> args)
    {
        var startUrl = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "https://www.hanime2.org/";
        int IntOpt(string name, int dflt) =>
            args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() is { } v && int.TryParse(v, out var n) ? n : dflt;
        int maxPages = IntOpt("-pages", 6);
        int maxVideos = IntOpt("-videos", 8);

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(900));
            Console.WriteLine("TEST_RESULT stage=thumbtest-watchdog status=FAIL reason=900s watchdog exit");
            Environment.Exit(78);
        });

        var overall = Stopwatch.StartNew();
        int videos = 0, ok = 0; long okMsSum = 0; double probeWallSum = 0;
        var fails = new List<string>();
        int? cacheHitMs = null;

        Console.WriteLine($"THUMBTEST start={startUrl} maxPages={maxPages} maxVideos={maxVideos}");

        // DynamicProbe 需在 STA（OnStartup 调用链）上创建；宿主窗 -32000 离屏、不激活、不进任务栏
        using var dyn = new DynamicProbe();
        var probe = new ProbeService(dyn);

        try
        {
            var listingHtml = await FetchAsync(startUrl);
            var links = SubpageLinks.Extract(listingHtml, startUrl)
                .Select(l => l.Split('#')[0])
                .Where(l => l.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal).ToList();
            var ranked = links.OrderByDescending(RankPage).ThenBy(l => l, StringComparer.Ordinal).ToList();
            Console.WriteLine($"THUMBTEST listing links={links.Count}");

            int pagesProbed = 0;
            foreach (var page in ranked)
            {
                if (videos >= maxVideos || pagesProbed >= maxPages) break;
                var sw = Stopwatch.StartNew();
                ProbeResult r;
                try { r = await probe.ProbeAsync(page, CancellationToken.None); }
                catch (Exception ex)
                {
                    Console.WriteLine($"THUMBTEST page[ERROR] err={ex.GetType().Name} url={Trunc(page)}");
                    continue;
                }
                pagesProbed++;
                probeWallSum += sw.Elapsed.TotalSeconds;
                var fams = r.Candidates.Where(c => c.Kind is "Video" or "Manifest").ToList();
                Console.WriteLine($"THUMBTEST page[{pagesProbed}] status={r.Status} wall={sw.Elapsed.TotalSeconds:F1}s " +
                    $"staticMs={r.StaticMs:F0} dynamicMs={r.DynamicMs} videos={fams.Count} " +
                    $"images={r.Candidates.Count(c => c.Kind == "Image")} url={Trunc(page)}");
                if (r.Status != "OK" || fams.Count == 0) continue;

                var referer = string.IsNullOrEmpty(r.FinalUrl) ? page : r.FinalUrl;
                foreach (var fam in fams)
                {
                    if (videos >= maxVideos) break;
                    videos++;
                    var tw = Stopwatch.StartNew();
                    ImageSource? img = null; var err = "";
                    try { img = await ThumbnailService.GetAsync(fam, referer); }
                    catch (Exception ex) { err = $"{ex.GetType().Name}:{ex.Message}"; }
                    tw.Stop();
                    if (img != null)
                    {
                        ok++; okMsSum += tw.ElapsedMilliseconds;
                        var bs = img as BitmapSource;
                        Console.WriteLine($"THUMBTEST family[{videos}] result=OK ms={tw.ElapsedMilliseconds} " +
                            $"size={bs?.PixelWidth}x{bs?.PixelHeight} tiers={string.Join(",", fam.Tiers)} " +
                            $"urls={(fam.FamilyUrls?.Count ?? 0) + 1}");
                        cacheHitMs ??= await CacheHitMsAsync(fam, referer);
                    }
                    else
                    {
                        fails.Add($"{Trunc(page)} :: {Trunc(fam.Url)} ({err})");
                        Console.WriteLine($"THUMBTEST family[{videos}] result=FAIL ms={tw.ElapsedMilliseconds} " +
                            $"tiers={string.Join(",", fam.Tiers)} urls={(fam.FamilyUrls?.Count ?? 0) + 1} {err}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"THUMBTEST fatal {ex.GetType().Name}: {Trunc(ex.Message)}");
        }

        overall.Stop();
        var rate = videos == 0 ? 0 : ok * 100.0 / videos;
        Console.WriteLine($"THUMBTEST SUMMARY videos={videos} ok={ok} rate={rate:F1}% " +
            $"avgOkMs={(ok > 0 ? okMsSum / ok : 0)} probeWallTotal={probeWallSum:F1}s " +
            $"overall={overall.Elapsed.TotalSeconds:F1}s cacheHitMs={cacheHitMs?.ToString() ?? "-"}");
        foreach (var f in fails) Console.WriteLine("THUMBTEST faildetail " + f);
        Console.WriteLine($"TEST_RESULT stage=thumbtest status={(videos > 0 && rate >= 80 ? "PASS" : "FAIL")} " +
            $"reason=rate {rate:F1}% (target 80%)");
        Environment.Exit(0);
    }

    // 二次取同一族：应命中内存缓存毫秒级返回（速度优化的对照点）
    private static async Task<int?> CacheHitMsAsync(MediaCandidate fam, string referer)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            var img = await ThumbnailService.GetAsync(fam, referer);
            sw.Stop();
            return img != null ? (int)sw.ElapsedMilliseconds : null;
        }
        catch { return null; }
    }

    // 视频页形态优先（watch/video/play/view/v=），导航/标签/搜索类排后
    private static int RankPage(string url)
    {
        var u = url.ToLowerInvariant();
        int s = 0;
        if (u.Contains("watch")) s += 4;
        if (u.Contains("v=")) s += 3;
        foreach (var k in new[] { "video", "play", "view", "detail", "episode" })
            if (u.Contains(k)) s += 2;
        foreach (var k in new[] { "tag", "category", "actor", "search", "page", "about", "dmca", "terms", "privacy", "contact" })
            if (u.Contains(k)) s -= 5;
        return s;
    }

    private static async Task<string> FetchAsync(string url)
    {
        // 裸 HttpClient 偶发 TLS 握手失败（实测一次），重试 3 次再放弃
        Exception? last = null;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                using var resp = await Http.GetAsync(url);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync();
            }
            catch (Exception ex) { last = ex; await Task.Delay(1500); }
        }
        throw last!;
    }

    private static string Trunc(string s) => s.Length <= 100 ? s : s[..100] + "…";
}
