// ThumbTestRate.cs — 缩略图成功率/速度批量实测（thumbtest -rate 模式）。
//   用法：Miliu.exe thumbtest <列表页URL> -rate [-pages N] [-videos N]
//   口径与真实使用一致：列表页抽子页 → 逐页完整双腿探测（静态+动态）→ 每个视频/清单族
//   按 UI 同款 ThumbnailService.GetAsync 取一次图（referer = 该页 FinalUrl）→ 成功率+耗时。
//   成功 = 出图非 null；目标线 80%。输出全 ASCII，重定向后可直接 grep。
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Miliu.Probe;
using Miliu.Preview;

namespace Miliu.Testing;

public static class ThumbTestRate
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// 同步记录进度事件（Progress<T> 异步投递，测「实时性」必须同步收）
    private sealed class RecordingProgress : IProgress<ThumbProgress>
    {
        public readonly List<ThumbProgress> Events = new();
        public void Report(ThumbProgress value) { lock (Events) Events.Add(value); }
    }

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
        int progOk = 0, progBad = 0, realtime = 0; double worstGapMs = 0;
        long preFinalSum = 0; int preFinalN = 0;
        double coverSum = 0, coverMax = 0; int coverN = 0;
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
                var pageWallSec = sw.Elapsed.TotalSeconds;
                probeWallSum += pageWallSec;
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
                    var rec = new RecordingProgress();
                    var tw = Stopwatch.StartNew();
                    ImageSource? img = null; var err = "";
                    try { img = await ThumbnailService.GetAsync(fam, referer, CancellationToken.None, rec); }
                    catch (Exception ex) { err = $"{ex.GetType().Name}:{ex.Message}"; }
                    tw.Stop();
                    // 主人实际感知的是「点探测 → 封面出现」= 探测 + 首族抽帧（顺序发生）
                    if (fam == fams[0])
                    {
                        var perceived = pageWallSec + tw.Elapsed.TotalSeconds;
                        coverSum += perceived; coverN++;
                        if (perceived > coverMax) coverMax = perceived;
                        Console.WriteLine($"THUMBTEST cover page[{pagesProbed}] perceived={perceived:F1}s " +
                            $"(probe {pageWallSec:F1}s + thumb {tw.Elapsed.TotalSeconds:F1}s)");
                    }
                    // 进度校验：事件数、单调性、最大上报间隔（实时性）、终态是否 100
                    bool mono = true; double gap = 0; int lastPct = -1; double lastT = 0; int evCount; int preFinal = -1;
                    lock (rec.Events)
                    {
                        evCount = rec.Events.Count;
                        foreach (var p in rec.Events)
                        {
                            if (p.Percent < lastPct) mono = false;
                            if (lastT > 0) gap = Math.Max(gap, (p.ElapsedSec - lastT) * 1000);
                            if (p.Percent < 100) preFinal = p.Percent;   // 完成前条形走到多少（看是否还有「跳顶」）
                            lastPct = p.Percent; lastT = p.ElapsedSec;
                        }
                    }
                    var progGood = mono && (img == null || lastPct == 100);
                    if (progGood) progOk++; else progBad++;
                    if (evCount >= 3) realtime++;
                    worstGapMs = Math.Max(worstGapMs, gap);
                    preFinalSum += Math.Max(preFinal, 0); preFinalN++;
                    var progNote = $"progress events={evCount} monotonic={(mono ? "yes" : "NO")} maxGapMs={gap:F0} final={lastPct} preFinal={preFinal}";
                    if (img != null)
                    {
                        ok++; okMsSum += tw.ElapsedMilliseconds;
                        var bs = img as BitmapSource;
                        Console.WriteLine($"THUMBTEST family[{videos}] result=OK ms={tw.ElapsedMilliseconds} " +
                            $"size={bs?.PixelWidth}x{bs?.PixelHeight} tiers={string.Join(",", fam.Tiers)} " +
                            $"urls={(fam.FamilyUrls?.Count ?? 0) + 1} {progNote}");
                        cacheHitMs ??= await CacheHitMsAsync(fam, referer);
                    }
                    else
                    {
                        fails.Add($"{Trunc(page)} :: {Trunc(fam.Url)} ({err})");
                        Console.WriteLine($"THUMBTEST family[{videos}] result=FAIL ms={tw.ElapsedMilliseconds} " +
                            $"tiers={string.Join(",", fam.Tiers)} urls={(fam.FamilyUrls?.Count ?? 0) + 1} {err} {progNote}");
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
        Console.WriteLine($"THUMBTEST COVER pages={coverN} avgPerceived={(coverN > 0 ? coverSum / coverN : 0):F1}s maxPerceived={coverMax:F1}s");
        Console.WriteLine($"THUMBTEST SUMMARY videos={videos} ok={ok} rate={rate:F1}% " +
            $"avgOkMs={(ok > 0 ? okMsSum / ok : 0)} probeWallTotal={probeWallSum:F1}s " +
            $"overall={overall.Elapsed.TotalSeconds:F1}s cacheHitMs={cacheHitMs?.ToString() ?? "-"}");
        foreach (var f in fails) Console.WriteLine("THUMBTEST faildetail " + f);
        Console.WriteLine($"THUMBTEST PROGRESS ok={progOk} bad={progBad} realtimeFamilies={realtime} worstGapMs={worstGapMs:F0} " +
            $"avgPreFinalPct={(preFinalN > 0 ? preFinalSum / preFinalN : 0)}");
        Console.WriteLine($"TEST_RESULT stage=thumb-progress status={(progBad == 0 && progOk > 0 ? "PASS" : "FAIL")} " +
            $"reason=ok={progOk} bad={progBad} realtime={realtime} worstGapMs={worstGapMs:F0}");
        Console.WriteLine($"TEST_RESULT stage=thumbtest status={(videos > 0 && rate >= 80 ? "PASS" : "FAIL")} " +
            $"reason=rate {rate:F1}% (target 80%)");
        Environment.Exit(0);
    }

    /// 真实窗口里的进度条取证：选行 → 进度条显示并实时走动 → 出图 → 进度条消失。
    /// 窗口离屏（-32000）且不激活，不抢前台。用法：Miliu.exe thumbui <视频页URL>
    public static async Task RunUiAsync(List<string> args)
    {
        var url = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "https://www.hanime2.org/watch?v=409661";
        int fail = 0;
        void Check(bool ok, string stage, string reason)
        {
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(180));
            Console.WriteLine("TEST_RESULT stage=thumbui-watchdog status=FAIL reason=180s watchdog exit");
            Environment.Exit(78);
        });

        var win = new MainWindow();
        App.Current.MainWindow = win;
        win.ShowInTaskbar = false;
        win.ShowActivated = false;
        win.Left = -32000;
        win.Top = -32000;
        win.Show();
        await Task.Delay(800);

        // 真实探测一页，拿到带签名的候选（WebView2 离屏）
        using var dyn = new DynamicProbe();
        var probe = new ProbeService(dyn);
        var r = await probe.ProbeAsync(url, CancellationToken.None);
        var cands = r.Candidates.Where(c => c.Kind is "Video" or "Manifest").ToList();
        Check(cands.Count > 0, "thumbui-probe", $"候选视频 {cands.Count} 条");
        if (cands.Count == 0) { Environment.Exit(1); return; }

        win.SetProbeForTest(r);
        win.CandidateList.ItemsSource = cands;
        await Task.Delay(200);

        // 选中第一行 → 触发真实加载路径（OnCandidateSelected → LoadThumbnailAsync）
        win.CandidateList.SelectedItem = cands[0];

        // 100ms 轮询进度条：可见性 / 数值 / 文案，并在 30% / 70% / 100% 各抓一帧真实渲染图
        bool sawVisible = false, sawHidden = false, sawPercent = false, sawChains = false;
        double lastVal = -1; int increases = 0;
        var shot30 = false; var shot70 = false; var shot100 = false;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 30)
        {
            await Task.Delay(100);
            if (win.ThumbProgressOverlay.Visibility == Visibility.Visible)
            {
                sawVisible = true;
                var v = win.ThumbProgressBar.Value;
                if (v > lastVal) { increases++; lastVal = v; }
                var t = win.ThumbProgressText.Text ?? "";
                if (t.Contains('%')) sawPercent = true;
                if (Regex.IsMatch(t.Trim(), @"^\d+%$")) sawChains = true;   // 极简样式：文案只有百分比
                if (!shot30 && v >= 30) { shot30 = true; CaptureThumbBox(win, "30"); }
                if (!shot70 && v >= 70) { shot70 = true; CaptureThumbBox(win, "70"); }
                if (!shot100 && v >= 100) { shot100 = true; CaptureThumbBox(win, "100"); }
            }
            else if (sawVisible) { sawHidden = true; break; }
        }
        var img = win.DetailThumb.Source;
        // 干净帧取证：清掉封面图、把进度条摆到 60%，单独渲染出「进度条 + 文案」本身（不受缩略图像素干扰）
        try
        {
            win.DetailThumb.Source = null;
            win.ThumbProgressOverlay.Visibility = Visibility.Visible;
            win.ThumbProgressBar.Value = 60;
            win.ThumbProgressText.Text = "60%";
            await Task.Delay(120);
            Console.WriteLine($"THUMBUI_GEOM overlay Actual={win.ThumbProgressOverlay.ActualWidth}x{win.ThumbProgressOverlay.ActualHeight} " +
                $"Width={win.ThumbProgressOverlay.Width} HAlign={win.ThumbProgressOverlay.HorizontalAlignment} " +
                $"text={win.ThumbProgressText.ActualWidth}x{win.ThumbProgressText.ActualHeight} " +
                $"bar={win.ThumbProgressBar.ActualWidth}x{win.ThumbProgressBar.ActualHeight} " +
                $"box={win.DetailThumbBox.ActualWidth}x{win.DetailThumbBox.ActualHeight}");
            CaptureThumbBox(win, "clean60");
            win.ThumbProgressOverlay.Visibility = Visibility.Collapsed;
            win.DetailThumb.Source = img;
        }
        catch (Exception ex) { Console.WriteLine($"THUMBUI_SHOT clean60 FAIL {ex.Message}"); }
        // 阶段 A（预取开启）：命中预取时几乎瞬时返回——不该闪进度条；关键是封面必须出来
        Check(img != null, "thumbuiA-image-set", img != null ? "封面已设置" : "封面为空（抽帧失败）");
        if (sawVisible)
        {
            Check(increases >= 2, "thumbuiA-progress-moves", $"进度数值递增 {increases} 次（末值 {lastVal:0}）");
            Check(sawPercent && sawChains, "thumbuiA-progress-text", $"文案含百分比={sawPercent} 纯百分比格式={sawChains}");
            Check(sawHidden, "thumbuiA-overlay-hidden", "完成后进度条消失");
        }
        else
        {
            Console.WriteLine($"TEST_RESULT stage=thumbuiA-instant status=PASS reason=预取命中，未闪进度条（递增 {increases} 次）");
        }

        // 阶段 B：关掉预取 → 进度条必须可见并实时走动（这是「能实时看到进度」的直接证据）
        try
        {
            Miliu.Preview.ThumbnailService.ClearCachesForTest();
            Environment.SetEnvironmentVariable("MILIU_NO_PREFETCH", "1");
            var r2 = await probe.ProbeAsync(url, CancellationToken.None);
            var cands2 = r2.Candidates.Where(c => c.Kind is "Video" or "Manifest").ToList();
            win.SetProbeForTest(r2);
            win.CandidateList.ItemsSource = cands2;
            await Task.Delay(200);
            win.DetailThumb.Source = null;
            win.CandidateList.SelectedItem = null;
            await Task.Delay(100);
            win.CandidateList.SelectedItem = cands2[0];

            bool vis2 = false, hid2 = false, pct2 = false, chains2 = false; int inc2 = 0; double last2 = -1;
            var sw2 = Stopwatch.StartNew();
            while (sw2.Elapsed.TotalSeconds < 30)
            {
                await Task.Delay(100);
                if (win.ThumbProgressOverlay.Visibility == Visibility.Visible)
                {
                    vis2 = true;
                    var v = win.ThumbProgressBar.Value;
                    if (v > last2) { inc2++; last2 = v; }
                    var t = win.ThumbProgressText.Text ?? "";
                    if (t.Contains('%')) pct2 = true;
                    if (Regex.IsMatch(t.Trim(), @"^\d+%$")) chains2 = true;   // 极简样式：文案只有百分比
                }
                else if (vis2) { hid2 = true; break; }
            }
            Check(vis2, "thumbuiB-overlay-visible", "关预取后进度条可见");
            Check(inc2 >= 2, "thumbuiB-progress-moves", $"进度数值递增 {inc2} 次（末值 {last2:0}）");
            Check(pct2 && chains2, "thumbuiB-progress-text", $"文案含百分比={pct2} 纯百分比格式={chains2}");
            Check(hid2, "thumbuiB-overlay-hidden", "完成后进度条消失");
            Check(win.DetailThumb.Source != null, "thumbuiB-image-set", win.DetailThumb.Source != null ? "封面已设置" : "封面为空");
        }
        catch (Exception ex) { Check(false, "thumbuiB-exception", ex.GetType().Name + ": " + ex.Message); }

        Console.WriteLine($"TEST_RESULT stage=thumbui status={(fail == 0 ? "PASS" : "FAIL")} reason=fail={fail}");
        Environment.Exit(fail == 0 ? 0 : 1);
    }

    /// 把封面框（含进度条叠加层）当前真实渲染结果抓成 PNG——不上屏、不抢前台，
    /// 用来人眼/读图检查对比度、字号、波纹位置。
    /// 注意：RenderTargetBitmap.Render(框) 会按窗口坐标渲染再被位图尺寸裁剪，只能截到右下角；
    /// 所以先渲染窗口内容根，再按框在根里的偏移裁剪。
    private static void CaptureThumbBox(MainWindow win, string tag)
    {
        try
        {
            var box = win.DetailThumbBox;
            var root = (FrameworkElement)win.Content;
            var rw = (int)Math.Max(root.ActualWidth, 1);
            var rh = (int)Math.Max(root.ActualHeight, 1);
            var full = new RenderTargetBitmap(rw, rh, 96, 96, PixelFormats.Pbgra32);
            full.Render(root);
            var pos = box.TransformToAncestor(root).Transform(new Point(0, 0));
            var w = (int)Math.Max(box.ActualWidth, 1);
            var h = (int)Math.Max(box.ActualHeight, 1);
            var x = (int)Math.Clamp(pos.X, 0, Math.Max(rw - 1, 0));
            var y = (int)Math.Clamp(pos.Y, 0, Math.Max(rh - 1, 0));
            var cw = Math.Min(w, rw - x);
            var ch = Math.Min(h, rh - y);
            var crop = new CroppedBitmap(full, new Int32Rect(x, y, Math.Max(cw, 1), Math.Max(ch, 1)));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(crop));
            var path = Path.Combine(@"D:\Projects\miliu-windows\results", $"thumb-ui-{tag}.png");
            using (var fs = File.Create(path)) enc.Save(fs);
            Console.WriteLine($"THUMBUI_SHOT {tag} {cw}x{ch} at({x},{y}) {path}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"THUMBUI_SHOT {tag} FAIL {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// 预览抽样取证：探测一页 → 首个可预览候选 → PrepareAsync → 断言本地样本就绪。
    /// 用法：Miliu.exe prevtest <视频页URL>
    public static async Task RunPrevTestAsync(List<string> args)
    {
        var url = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "https://www.hanime2.org/watch?v=409661";
        int fail = 0;
        void Check(bool ok, string stage, string reason)
        {
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(180));
            Console.WriteLine("TEST_RESULT stage=prevtest-watchdog status=FAIL reason=180s watchdog exit");
            Environment.Exit(78);
        });

        using var dyn = new DynamicProbe();
        var probe = new ProbeService(dyn);
        var r = await probe.ProbeAsync(url, CancellationToken.None);
        var cand = r.Candidates.FirstOrDefault(c => c.Kind is "Video" or "Manifest" && !c.Drm);
        Check(cand != null, "prevtest-candidate", cand != null ? $"候选 {cand.Kind}/{cand.Ext}" : "无可预览候选");
        if (cand == null) { Environment.Exit(1); return; }

        var referer = string.IsNullOrEmpty(r.FinalUrl) ? null : r.FinalUrl;
        var plan = await Miliu.Preview.PreviewService.PrepareAsync(cand, referer);
        Check(plan.Ok, "prevtest-prepare", plan.Ok ? $"Kind={plan.Kind}" : (plan.Error ?? "失败"));
        var sampleOk = plan.Ok && plan.Source != null && File.Exists(plan.Source) && new FileInfo(plan.Source).Length > 100_000;
        Check(sampleOk, "prevtest-sample", plan.Source != null && File.Exists(plan.Source)
            ? $"本地样本 {new FileInfo(plan.Source).Length / 1024}KB" : "样本缺失/过小");
        if (plan.Source != null && File.Exists(plan.Source)) File.Delete(plan.Source);
        Console.WriteLine($"TEST_RESULT stage=prevtest status={(fail == 0 ? "PASS" : "FAIL")} reason=fail={fail}");
        Environment.Exit(fail == 0 ? 0 : 1);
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
