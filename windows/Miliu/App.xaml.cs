// App.xaml.cs — 入口：`Miliu probe <url>...` = 无窗口批量探测 CLI；无参数 = 图形界面（M4 里程碑补齐）
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Miliu.Download;
using Miliu.Policy;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.Length >= 1 && e.Args[0] == "probe")
        {
            var urls = e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList();
            _ = RunProbeCliAsync(urls);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "download")
        {
            var urls = e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList();
            _ = RunDownloadCliAsync(urls);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "waltest")
        {
            _ = RunWalTestAsync();
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "policytest")
        {
            _ = RunPolicyTestAsync();
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "aestest")
        {
            _ = RunAesTestAsync();
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "cookieexport")
        {
            var argsList = e.Args.ToList();
            _ = RunCookieExportAsync(argsList);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "cookieimport")
        {
            var ciUrls = e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList();
            _ = RunCookieImportAsync(ciUrls);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "integtest")
        {
            _ = RunIntegTestAsync();
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "walwriter")
        {
            // 子进程模式：入队 → started → 进度 60% → 挂起等待（父进程 SIGKILL，无任何收尾路径）
            var wal = new Download.QueueWal(e.Args[1]);
            wal.AppendEnqueued(new Dictionary<string, object?>
            {
                ["id"] = "killme",
                ["url"] = "https://cdn.example.com/video.mp4",
                ["quality"] = "720p",
            }, 0);
            wal.AppendStarted("killme");
            wal.AppendProgress("killme", 60);
            Console.WriteLine("WALWRITER_READY");
            // 永不返回：等待被强杀
            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "thumbtest")
        {
            var thumbArgs = e.Args.Skip(1).ToList();
            if (thumbArgs.Contains("-rate"))
                _ = Miliu.Testing.ThumbTestRate.RunAsync(thumbArgs.Where(a => a != "-rate").ToList());
            else
                _ = RunThumbTestAsync(thumbArgs.Where(a => !a.StartsWith('-')).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "thumbui")
        {
            _ = Miliu.Testing.ThumbTestRate.RunUiAsync(e.Args.Skip(1).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "prevtest")
        {
            _ = Miliu.Testing.ThumbTestRate.RunPrevTestAsync(e.Args.Skip(1).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "probe-site")
        {
            var urls = e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList();
            _ = RunProbeSiteCliAsync(urls);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "probebatch")
        {
            _ = RunProbeBatchAsync(e.Args.ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "tlstest")
        {
            _ = RunTlsTestAsync();
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "qftest")
        {
            // 同族画质变体判据自检（无窗口，纯逻辑）
            var f = Probe.QualityFamilySelfTest.Run();
            Shutdown(f == 0 ? 0 : 1);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "xtest")
        {
            // X 推文专用解析 + 登录态 GraphQL 结构化提取自检（无窗口、不触网）
            var f1 = Probe.XSelfTest.Run();
            var f2 = Probe.XGraphqlSelfTest.Run();
            Shutdown(f1 + f2 == 0 ? 0 : 1);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "xauthtest")
        {
            _ = RunXAuthTestAsync();
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "xlivetest")
        {
            _ = RunXLiveTestAsync(e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "progtest")
        {
            // 下载页行跟踪回归：开始后替换过行对象，进度/终态仍必须落在同一 Key 的当前行上。
            Shutdown(RunProgressRowSelfTest() == 0 ? 0 : 1);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "playertest")
        {
            _ = RunPlayerTestAsync(e.Args.Skip(1).Where(a => !a.StartsWith('-')).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "nametest")
        {
            Shutdown(RunFileNameSelfTest() == 0 ? 0 : 1);
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "resumetest")
        {
            Shutdown(RunResumeStoreSelfTest() == 0 ? 0 : 1);
            return;
        }
        if (e.Args.Length >= 2 && e.Args[0] == "hlstest")
        {
            _ = RunHlsBenchAsync(e.Args.Skip(1).ToList());
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "uigeomtest")
        {
            _ = RunUiGeomTestAsync();
            return;
        }
        // 图形界面模式（M4 前占位）
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }

    /// `Miliu cookieexport --port 9222 --out cookies.json [--browser msedge] [--profile DIR] [--nav URL]`
    /// 启动浏览器（临时配置，带调试端口）→ Storage.getCookies 导出 JSON。
    private async Task RunCookieExportAsync(List<string> argsList)
    {
        try
        {
            string GetOpt(string name, string def = "") =>
                argsList.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? def;

            var browser = GetOpt("--browser", "msedge");
            var exe = browser == "chrome"
                ? @"C:\Program Files\Google\Chrome\Application\chrome.exe"
                : @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
            if (!File.Exists(exe))
            {
                var alt = browser == "chrome"
                    ? @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
                    : @"C:\Program Files\Microsoft\Edge\Application\msedge.exe";
                if (File.Exists(alt)) exe = alt; else { RdLog.Error("cookie", $"找不到浏览器 {browser}"); Shutdown(78); return; }
            }
            var profile = GetOpt("--profile", Path.Combine(AppPaths.DataDir, "cdp-profile"));
            var port = int.TryParse(GetOpt("--port", "9223"), out var p) ? p : 9223;
            var nav = GetOpt("--nav", "https://www.bilibili.com/");
            var outPath = GetOpt("--out", @"D:\Projects\miliu-windows\results\cookies.json");

            var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--headless=new --remote-debugging-port={port} --user-data-dir=\"{profile}\" --no-first-run --no-default-browser-check \"{nav}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            try
            {
                using var cdp = new Infra.CdpClient();
                // 等调试端点就绪
                for (int i = 0; i < 40; i++)
                {
                    try { await cdp.ConnectAsync(port); break; }
                    catch { await Task.Delay(500); }
                }
                var result = await cdp.CallAsync("Storage.getCookies", null, 20);
                var json = Infra.CookieJson.Normalize(result);
                // 无 cookie 时等待页面种 cookie 后重试（≤3 次，每次 4s）
                for (int i = 0; i < 3 && System.Text.Json.JsonDocument.Parse(json).RootElement.GetArrayLength() == 0; i++)
                {
                    await Task.Delay(4000);
                    result = await cdp.CallAsync("Storage.getCookies", null, 20);
                    json = Infra.CookieJson.Normalize(result);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                await File.WriteAllTextAsync(outPath, json);
                var count = System.Text.Json.JsonDocument.Parse(json).RootElement.GetArrayLength();
                RdLog.Info("cookie", $"导出 {count} 条 cookie → {outPath}");
                Shutdown(count > 0 ? 0 : 1);
            }
            finally
            {
                try { proc.Kill(true); } catch { }
            }
        }
        catch (Exception ex) { RdLog.Error("cookie", "cookieexport 异常: " + ex); Shutdown(1); }
    }

    /// `Miliu cookieimport <cookies.json> [探测URL]`：注入 cookie 到探测 profile（CDP Network.setCookie），
    /// 然后导航到目标页验证 document.cookie 命中。
    private async Task RunCookieImportAsync(List<string> args)
    {
        try
        {
            var jsonPath = args.FirstOrDefault() ?? "";
            var probeUrl = args.Skip(1).FirstOrDefault() ?? "https://www.bilibili.com/";
            if (!File.Exists(jsonPath)) { RdLog.Error("cookie", $"cookie 文件不存在 {jsonPath}"); Shutdown(2); return; }
            var cookies = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath)).RootElement.EnumerateArray().ToList();
            RdLog.Info("cookie", $"导入 {cookies.Count} 条 cookie，探测 URL={probeUrl}");
            using var dyn = new DynamicProbe();
            dyn.Show();
            await dyn.EnsureReadyAsync(CancellationToken.None);
            var core = dyn.Core!;
            var src = core.Source;
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            int okCount = 0;
            foreach (var c in cookies)
            {
                var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
                var value = c.TryGetProperty("value", out var v) ? v.GetString() : "";
                var domain = c.TryGetProperty("domain", out var dm) ? dm.GetString() : new Uri(probeUrl).Host;
                var path = c.TryGetProperty("path", out var pa) && pa.ValueKind == System.Text.Json.JsonValueKind.String ? pa.GetString() : "/";
                var secure = c.TryGetProperty("secure", out var se) && se.ValueKind == System.Text.Json.JsonValueKind.True;
                var httpOnly = c.TryGetProperty("httpOnly", out var ho) && ho.ValueKind == System.Text.Json.JsonValueKind.True;
                if (string.IsNullOrEmpty(name)) continue;
                var url = $"https://{domain?.TrimStart('.')}/";
                var prms = System.Text.Json.JsonSerializer.Serialize(new
                {
                    url, name, value = value ?? "",
                    domain = domain ?? "",
                    path = path ?? "/",
                    secure, httpOnly,
                });
                try
                {
                    var res = await core.CallDevToolsProtocolMethodAsync("Network.setCookie", prms);
                    using var rd = System.Text.Json.JsonDocument.Parse(res);
                    if (rd.RootElement.TryGetProperty("success", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.True) okCount++;
                    else if (!rd.RootElement.TryGetProperty("success", out _)) okCount++;   // 旧协议无 success 视为成功
                }
                catch (Exception ex) { RdLog.Warn("cookie", $"setCookie 失败 {name}: {ex.Message}"); }
            }
            RdLog.Info("cookie", $"注入成功 {okCount}/{cookies.Count}");
            // 验证：导航到目标页 → document.cookie 命中
            core.Navigate(probeUrl);
            await Task.Delay(12000);
            var docCookie = await core.ExecuteScriptAsync("document.cookie");
            var hit = docCookie.Contains("buvid3") || okCount == 0;   // 无 buvid 的站点退化为注入成功数
            RdLog.Info("cookie", $"document.cookie 命中={(docCookie.Contains("buvid3") ? "buvid3✓" : "（无 buvid3）")} 总长={docCookie.Length}");
            Shutdown(hit && okCount > 0 ? 0 : 1);
        }
        catch (Exception ex) { RdLog.Error("cookie", "cookieimport 异常: " + ex); Shutdown(1); }
    }

    /// xauthtest：X 登录态检测/清除的隔离自检。只在 RIP_DATA_DIR 指向独立数据目录时运行，
    /// 只往该临时 profile 写一条假 auth_token，不访问 X，也不接触用户真实登录数据。
    private async Task RunXAuthTestAsync()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=xauth-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RIP_DATA_DIR")))
        {
            RdLog.Error("xauth", "xauthtest 拒绝运行：必须设置 RIP_DATA_DIR 隔离目录");
            Shutdown(2);
            return;
        }
        try
        {
            using var dyn = new DynamicProbe();
            dyn.Show();
            await dyn.EnsureReadyAsync(CancellationToken.None);
            var cm = dyn.Core!.CookieManager;
            var fake = cm.CreateCookie("auth_token", "rip-selftest-not-a-real-token", ".x.com", "/");
            fake.IsHttpOnly = true;
            fake.IsSecure = true;
            cm.AddOrUpdateCookie(fake);
            var keep = cm.CreateCookie("rip_keep", "1", "example.com", "/");
            cm.AddOrUpdateCookie(keep);
            await Task.Delay(250);
            Check(await dyn.HasXSessionAsync(), "detect", "写入隔离 profile 的假 auth_token 后应检测为已登录");
            var before = await cm.GetCookiesAsync("https://example.com/");
            Check(before.Any(c => c.Name == "rip_keep"), "other-before", $"清除前其他站点 cookie 存在（{before.Count} 条）");
            await dyn.ClearXSessionAsync();
            Check(!await dyn.HasXSessionAsync(), "cleared", "清除 X 登录态后 auth_token 不应再存在");
            var after = await cm.GetCookiesAsync("https://example.com/");
            Check(after.Any(c => c.Name == "rip_keep"), "other-kept", "清除 X 登录态不得误删其他站点 cookie");
            cm.DeleteCookiesWithDomainAndPath("rip_keep", "example.com", "/");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"TEST_RESULT stage=xauth-exception status=FAIL reason={ex.GetType().Name}: {ex.Message}");
            fail++; total++;
        }
        Console.WriteLine($"[Info/xauthtest] {total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// xlivetest <推文URL>：真机端到端验收 X 探测 → 封面直载 → 预览抽样（用当前 Rip profile，不改登录态）。
    /// 预览临时样本验完即删；不下载整段视频，不打印推文正文。
    private async Task RunXLiveTestAsync(List<string> urls)
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=xlive-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        if (urls.Count == 0) { RdLog.Error("xlivetest", "需要推文 URL"); Shutdown(2); return; }
        using var dyn = new DynamicProbe();
        dyn.Show();
        await dyn.EnsureReadyAsync(CancellationToken.None);
        var r = await new ProbeService(dyn).ProbeAsync(urls[0], CancellationToken.None);
        var cand = r.Candidates.FirstOrDefault(c => c.Kind is "Video" or "Manifest");
        Check(r.Status == "OK" && cand != null, "probe", $"状态={r.Status} 候选={r.Candidates.Count} 视频={cand?.Kind}/{cand?.Ext} 档位={string.Join(",", cand?.Tiers ?? new())}");
        if (cand == null) { Shutdown(1); return; }
        Check(!string.IsNullOrEmpty(cand.ThumbnailUrl) && cand.Source is "x-auth" or "x-public", "poster-field", $"来源={cand.Source} 自带封面={!string.IsNullOrEmpty(cand.ThumbnailUrl)}");
        var referer = string.IsNullOrEmpty(r.FinalUrl) ? null : r.FinalUrl;
        var img = await Miliu.Preview.ThumbnailService.GetAsync(cand, referer, CancellationToken.None);
        var bitmap = img as System.Windows.Media.Imaging.BitmapSource;
        Check(bitmap != null && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "thumbnail-image", bitmap == null ? "GetAsync 返回空或非位图" : $"{bitmap.PixelWidth}×{bitmap.PixelHeight} {bitmap.GetType().Name}");
        Preview.PreviewPlan plan;
        try
        {
            plan = await Miliu.Preview.PreviewService.PrepareAsync(cand, referer, CancellationToken.None);
            long sampleBytes = plan.Ok && plan.Source != null && File.Exists(plan.Source) ? new FileInfo(plan.Source).Length : 0;
            Check(plan.Ok && plan.Kind == "direct-sample" && sampleBytes > 100_000, "preview-sample", $"Ok={plan.Ok} kind={plan.Kind} bytes={sampleBytes} error={plan.Error}");
        }
        finally
        {
            // 删除本次 xlivetest 可能留下的临时抽样（仅本人刚生成的 preview 临时文件）
            try
            {
                foreach (var f in Directory.GetFiles(AppPaths.TmpDir, "miliu-preview-*.mp4"))
                    if (DateTime.Now - File.GetLastWriteTime(f) < TimeSpan.FromMinutes(2)) File.Delete(f);
            }
            catch { }
        }
        Console.WriteLine($"[Info/xlivetest] {total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    private static int RunProgressRowSelfTest()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=prog-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        var rows = new System.Collections.ObjectModel.ObservableCollection<DownloadRow>();
        var stamp = new DownloadRow("x.mp4", "排队中", "-", "-", @"E:\…") { Key = "job-1", Progress = 0, ProgressText = "0%" };
        rows.Add(stamp);
        bool r1 = Miliu.MainWindow.ReplaceRowByKey(rows, stamp, r => r with { State = "下载中" });
        Check(r1 && rows.Count == 1 && rows[0].Key == "job-1" && rows[0].State == "下载中" && !ReferenceEquals(rows[0], stamp),
            "stage-start", $"开始后行对象已替换，Key={rows[0].Key} State={rows[0].State}");
        bool r2 = Miliu.MainWindow.ReplaceRowByKey(rows, stamp, r => r with { State = "下载中", Progress = 37.5, ProgressText = "37%" });
        Check(r2 && rows.Count == 1 && rows[0].Key == "job-1" && Math.Abs(rows[0].Progress - 37.5) < 0.001 && rows[0].ProgressText == "37%" && rows[0].State == "下载中",
            "progress-after-replace", $"旧 stamp 仍能找到当前行：Progress={rows[0].Progress} Text={rows[0].ProgressText} State={rows[0].State}");
        bool r3 = Miliu.MainWindow.ReplaceRowByKey(rows, stamp, r => r with { Progress = 82, ProgressText = "82%" });
        Check(r3 && rows[0].Progress == 82 && rows[0].ProgressText == "82%" && rows.Count == 1, "progress-82", $"Progress={rows[0].Progress} Text={rows[0].ProgressText}");
        var meter = new Miliu.RateMeter();
        var prepRow = Miliu.MainWindow.ApplyTransferProgress(stamp with { State = "准备中", SizeText = "0 B" },
            new Miliu.Download.DownloadProgress(0, null, 100, 2340, Preparing: true), meter);
        Check(prepRow.State == "读取大小" && prepRow.SizeText == "总量计算中…" && prepRow.RateText == "准备中" && prepRow.Progress == 0,
            "hls-preflight-state", $"预检阶段不把已下量当总量：State={prepRow.State} Size={prepRow.SizeText} Rate={prepRow.RateText}");
        var downloadingRow = stamp with { State = "下载中", Progress = 20, SizeText = "5.0 MB / 12.0 MB", RateText = "1.0 MB/s" };
        var stalePrep = Miliu.MainWindow.ApplyTransferProgress(downloadingRow, new Miliu.Download.DownloadProgress(0, null, 2000, 2340, Preparing: true), meter);
        Check(stalePrep.State == "下载中", "hls-stale-preflight-ignored", $"已开始下载后忽略迟到预检快照：State={stalePrep.State}");
        var liveHttp = Miliu.MainWindow.ApplyTransferProgress(stamp, new Miliu.Download.DownloadProgress(5L * 1024 * 1024, 12L * 1024 * 1024), meter);
        Check(liveHttp.State == "下载中" && Math.Abs(liveHttp.Progress - 41.6667) < 0.01 && liveHttp.ProgressText == "42%" && liveHttp.SizeText == "5.0 MB / 12.0 MB" && liveHttp.RateText.EndsWith("/s"),
            "live-http-size-rate", $"直链实时体积/速率：State={liveHttp.State} Progress={liveHttp.Progress:F1}% Size={liveHttp.SizeText} Rate={liveHttp.RateText}");
        var liveHls = Miliu.MainWindow.ApplyTransferProgress(liveHttp, new Miliu.Download.DownloadProgress(331L * 1024 * 1024, 2400L * 1024 * 1024, 300, 500), meter);
        Check(liveHls.State == "下载中" && Math.Abs(liveHls.Progress - 60) < 0.01 && liveHls.ProgressText == "60%" && liveHls.SizeText == "331.0 MB / 2.34 GB" && liveHls.RateText.EndsWith("/s"),
            "live-hls-size-rate", $"HLS 字节汇总/分片比例：State={liveHls.State} Progress={liveHls.Progress:F1}% Size={liveHls.SizeText} Rate={liveHls.RateText}");
        var unknownTotal = Miliu.MainWindow.ApplyTransferProgress(stamp, new Miliu.Download.DownloadProgress(331L * 1024 * 1024, null, 100, 500), new Miliu.RateMeter());
        Check(unknownTotal.SizeText == "已下 331.0 MB" && unknownTotal.State == "下载中",
            "hls-unknown-total-labeled", $"服务器未给完整长度时明确标为已下载量：Size={unknownTotal.SizeText}");
        var merging = Miliu.MainWindow.ApplyTransferProgress(liveHls, new Miliu.Download.DownloadProgress(331L * 1024 * 1024, 2400L * 1024 * 1024, 500, 500, true), meter);
        Check(merging.State == "合并中" && merging.Progress == 99 && merging.ProgressText == "99%" && merging.RateText == "合并中" && merging.SizeText == "331.0 MB / 2.34 GB",
            "hls-merging-state", $"合流阶段：State={merging.State} Progress={merging.Progress} Size={merging.SizeText} Rate={merging.RateText}");
        var displayCand = new MediaCandidate { Kind = "Manifest", Ext = "m3u8", Tiers = { "720p" } };
        var rawCand = new MediaCandidate { Kind = "Video", Ext = "mp4" };
        Check(displayCand.TiersText == "720p" && displayCand.Summary == "HLS 流媒体" && rawCand.TiersText == "原始画质" && rawCand.Summary == "MP4 视频",
            "probe-display-fields", $"列表绑定：TiersText={displayCand.TiersText} Summary={displayCand.Summary}；无档位显示={rawCand.TiersText}");
        Check(Miliu.MainWindow.DisplayTitle(null, "https://cdn.example/13468-720p.mp4?token=x") == "13468-720p.mp4" && Miliu.MainWindow.DisplayTitle("  ", "https://cdn.example/a/") == "cdn.example",
            "title-fallback", "直链无页面标题时用文件名兜底，不显示「未知标题」");
        bool r4 = Miliu.MainWindow.ReplaceRowByKey(rows, stamp, r => r with { State = "已成功", Progress = 100, ProgressText = "100%", SizeText = "11.8 MB", Backend = "multi", Path = @"E:\AV\x.mp4" });
        Check(r4 && rows[0].State == "已成功" && rows[0].Progress == 100 && rows[0].ProgressText == "100%" && rows[0].SizeText == "11.8 MB" && rows[0].Backend == "multi" && rows[0].Path.EndsWith("x.mp4"),
            "terminal-success", $"State={rows[0].State} Progress={rows[0].Progress} Text={rows[0].ProgressText} Size={rows[0].SizeText} Backend={rows[0].Backend}");
        var other = new DownloadRow("other.mp4", "排队中", "-", "-", @"E:\…") { Key = "job-2" };
        bool miss = Miliu.MainWindow.ReplaceRowByKey(rows, other, r => r with { State = "已失败" });
        Check(!miss && rows[0].State == "已成功" && rows[0].Key == "job-1", "wrong-key-noop", "另一个任务的旧 stamp 不得误改其他下载行");
        var rows2 = new System.Collections.ObjectModel.ObservableCollection<DownloadRow> { stamp, other };
        Miliu.MainWindow.ReplaceRowByKey(rows2, other, r => r with { State = "已失败", Progress = 12, ProgressText = "12%" });
        Check(rows2[0].State == "排队中" && rows2[1].State == "已失败" && rows2[1].Key == "job-2" && !ReferenceEquals(rows2[1], other), "two-jobs-isolated", $"两行各自更新：{rows2[0].Key}/{rows2[0].State}，{rows2[1].Key}/{rows2[1].State}");
        Console.WriteLine($"[Info/progtest] {total - fail}/{total} 通过");
        return fail == 0 ? 0 : 1;
    }

    private static int RunFileNameSelfTest()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=name-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        string longTitle = new string('长', 200);
        var a = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", longTitle + ".mp4");
        Check(a.EndsWith(".mp4", StringComparison.Ordinal) && a.Length == 120 && a.AsSpan(0, 116).ToString() == new string('长', 116),
            "long-title-mp4", $"长标题 {longTitle.Length} 字 + .mp4 → 输出 {a.Length} 字符且保留后缀（ends={a[^4..]}）");

        var b = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", "W on X_ _到点了…… #火辣预警 #情侣日常.W on X_ _长标题 #标签." + new string('啊', 90) + ".mp4");
        Check(b.EndsWith(".mp4", StringComparison.Ordinal) && b.Length <= 120, "long-mixed-dots", $"带句点/井号/空格的超长标题 → {b.Length} 字符，以 .mp4 结尾");

        var c = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", "Ttt (@TturAZS).mp4");
        Check(c == "Ttt (@TturAZS).mp4", "normal-unchanged", $"普通标题保持原样：{c}");

        var d = Downloader.FileNameFrom("https://video.twimg.com/amplify_video/123/vid/avc1/1280x720/abc_D-1.mp4?tag=29", null);
        Check(d == "abc_D-1.mp4", "from-url", $"无标题时从 URL 取文件名（去查询串）：{d}");

        var e = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", "A/B:C*D\"E<F>G|H?I\\J.mp4");
        Check(e.EndsWith(".mp4", StringComparison.Ordinal) && e.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "invalid-chars", $"非法字符替换为下划线且保后缀：{e}");

        var f = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", new string('a', 116) + "......mp4");
        Check(f.EndsWith(".mp4", StringComparison.Ordinal) && !f.EndsWith("..mp4", StringComparison.Ordinal) && f.Length <= 120, "trim-dots", $"截断后尾部点清理掉、不吞后缀，长度 {f.Length}");

        var g = Downloader.FileNameFrom("https://video.twimg.com/a.mp4", "原标题.MP4");
        Check(g == "原标题.mp4", "uppercase-ext", $"大写后缀规范为小写且主体不变：{g}");

        var h = Downloader.FileNameFrom("https://x.com/a/status/1", "hls-20261221-071500.mp4");
        Check(h == "hls-20261221-071500.mp4", "hls-mp4", $"HLS 合流输出名保持 .mp4：{h}");
        Console.WriteLine($"[Info/nametest] {total - fail}/{total} 通过");
        return fail == 0 ? 0 : 1;
    }

    private static int RunResumeStoreSelfTest()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=resume-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        var resumed = Miliu.MainWindow.ApplyTransferProgress(
            new DownloadRow("x", "恢复中", "0 B", "-", "E:\\") { Progress = 0, ProgressText = "0%" },
            new Miliu.Download.DownloadProgress(512L * 1024 * 1024, 2L * 1024 * 1024 * 1024, 600, 2340, Resumed: true), new Miliu.RateMeter());
        Check(resumed.State == "续传中" && resumed.ProgressText == "26%" && resumed.SizeText == "512.0 MB / 2.00 GB",
            "ui-resumed-state", $"State={resumed.State} Progress={resumed.ProgressText} Size={resumed.SizeText}");
        var id = "selftest-" + Guid.NewGuid().ToString("N")[..10];
        var job = new Miliu.Download.ResumableJob
        {
            Id = id, Url = "https://media.example/video.m3u8?token=abc", SourcePageUrl = "https://page.example/v/1",
            Referrer = "https://page.example/v/1", Title = "示例", Kind = "Manifest", Ext = "m3u8", Tiers = { "720p" },
            DestDir = Path.Combine(Path.GetTempPath(), "rip-resume-store-test"), SuggestedName = "示例.mp4", Connections = 20,
            WorkKey = Miliu.Download.HlsDownloader.StableWorkKey("https://media.example/video.m3u8?token=abc", "示例.mp4"),
        };
        try
        {
            Miliu.Download.ResumeStore.Save(job);
            var loaded = Miliu.Download.ResumeStore.LoadAll().FirstOrDefault(j => j.Id == id);
            Check(loaded != null && loaded.Url == job.Url && loaded.Kind == "Manifest" && loaded.Tiers.SequenceEqual(new[] { "720p" }) && loaded.Connections == 20 && loaded.WorkKey == job.WorkKey && loaded.WorkKey?.Length == 20,
                "save-load", $"任务存档落盘再读回：id={loaded?.Id} 类型={loaded?.Kind}/{loaded?.Ext} HLS断点键长度={loaded?.WorkKey?.Length}");
            job.Attempts = 2; job.State = "interrupted"; job.LastError = "模拟网络中断"; job.Url = "https://media.example/video.m3u8?token=fresh";
            Miliu.Download.ResumeStore.Save(job);
            var updated = Miliu.Download.ResumeStore.LoadAll().FirstOrDefault(j => j.Id == id);
            Check(updated != null && updated.Attempts == 2 && updated.State == "interrupted" && updated.Url.Contains("fresh") && updated.LastError == "模拟网络中断",
                "update-resume-metadata", $"续传次数/新签名/错误原因更新成功：attempts={updated?.Attempts} state={updated?.State}");
            Miliu.Download.ResumeStore.Delete(id);
            Check(Miliu.Download.ResumeStore.LoadAll().All(j => j.Id != id), "delete-after-success", "成功后任务存档已删除，不重复恢复");
        }
        finally { Miliu.Download.ResumeStore.Delete(id); }
        Console.WriteLine($"[Info/resumetest] {total - fail}/{total} 通过");
        return fail == 0 ? 0 : 1;
    }

    /// hlstest <m3u8> [下载毫秒] [并发]：临时目录限时下载真实 HLS，验证总量预检/显示与实测吞吐，取消后清理。
    private async Task RunHlsBenchAsync(List<string> args)
    {
        int durationMs = args.Count > 1 && int.TryParse(args[1], out var d) ? d : 15000;
        int max = args.Count > 2 && int.TryParse(args[2], out var m) ? m : 8;
        bool keep = args.Skip(3).Any(a => a.Equals("keep", StringComparison.OrdinalIgnoreCase));
        bool untilComplete = args.Skip(3).Any(a => a.Equals("complete", StringComparison.OrdinalIgnoreCase));
        var dir = Path.Combine(Path.GetTempPath(), "rip-hls-bench-download");
        if (!keep && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(untilComplete ? TimeSpan.FromMinutes(8) : TimeSpan.FromSeconds(90));
        var samples = new List<(double Ms, DownloadProgress P)>();
        var gate = new object();
        double firstDownloadMs = -1;
        long? total = null;
        var progress = new Miliu.Download.InlineProgress<DownloadProgress>(p =>
        {
            lock (gate)
            {
                samples.Add((sw.Elapsed.TotalMilliseconds, p));
                if (!p.Preparing)
                {
                    if (firstDownloadMs < 0) firstDownloadMs = sw.Elapsed.TotalMilliseconds;
                    if (total == null && p.BytesTotal.HasValue) total = p.BytesTotal;
                }
            }
            if (!untilComplete && !p.Preparing && p.BytesDone > 0 && firstDownloadMs >= 0 && sw.Elapsed.TotalMilliseconds - firstDownloadMs >= durationMs)
                cts.Cancel();
        });
        string status;
        string completedPath = ""; long completedBytes = 0;
        try
        {
            var h = await HlsDownloader.DownloadAsync(args[0], null, dir, "bench.mp4", null, cts.Token, progress, max);
            status = h.Ok ? "COMPLETE" : "FAILED:" + h.Error;
            completedPath = h.FilePath; completedBytes = h.Ok && File.Exists(h.FilePath) ? new FileInfo(h.FilePath).Length : 0;
        }
        catch (OperationCanceledException) { status = "CANCELLED_AS_REQUESTED"; }
        finally { if (!keep) { try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { } } }
        lock (gate)
        {
            var pre = samples.Where(x => x.P.Preparing).ToList();
            var real = samples.Where(x => !x.P.Preparing && !x.P.Merging && x.P.BytesDone > 0).ToList();
            Console.WriteLine($"TEST_RESULT stage=hls-size-preflight status={(total is > 0 ? "PASS" : "FAIL")} reason=totalBytes={total?.ToString() ?? "null"} displayStart=0 B / {Miliu.MainWindow.FormatBytes(total ?? 0)} preflightSamples={pre.Count} preflightMs={firstDownloadMs:F0}");
            if (real.Count >= 2)
            {
                var a = real.First(); var b = real.Last();
                var sec = (b.Ms - a.Ms) / 1000.0;
                var mibps = (b.P.BytesDone - a.P.BytesDone) / 1048576.0 / Math.Max(0.001, sec);
                Console.WriteLine($"HLS_BENCH status={status} concurrency={max} duration={sec:F1}s downloadedMiB={(b.P.BytesDone - a.P.BytesDone) / 1048576.0:F1} speedMiBps={mibps:F2} progressSamples={real.Count} resumed={a.P.Resumed} startSegments={a.P.ItemsDone}/{a.P.ItemsTotal} startBytes={a.P.BytesDone} lastBytes={b.P.BytesDone} segments={b.P.ItemsDone}/{b.P.ItemsTotal}");
            }
            else Console.WriteLine($"HLS_BENCH status={status} concurrency={max} realSamples={real.Count} totalSamples={samples.Count}");
            if (completedBytes > 0) Console.WriteLine($"HLS_OUTPUT bytes={completedBytes} exists={File.Exists(completedPath)} path={completedPath}");
            else Console.WriteLine($"HLS_OUTPUT status={status} workleft={(Directory.Exists(dir) ? Directory.EnumerateFileSystemEntries(dir).Count() : 0)}");
        }
        Shutdown(0);
    }

    /// playertest <推文URL>：真实探测拿候选后，用离屏 WebView2 播放器验证完整时长、自动播放、
    /// 原生 controls、倍速、进度定位、音量/静音与画质切换。只用于自动化验收，不打印推文正文。
    private async Task RunPlayerTestAsync(List<string> urls)
    {
        int fail = 0, total = 0;
        void Check(bool ok, string name, string detail)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage=player-{name} status={(ok ? "PASS" : "FAIL")} reason={detail}");
            if (!ok) fail++;
        }
        if (urls.Count == 0) { RdLog.Error("playertest", "需要页面 URL"); Shutdown(2); return; }
        Miliu.Preview.PreviewWindow? win = null;
        try
        {
            using var dyn = new DynamicProbe();
            dyn.Show();
            await dyn.EnsureReadyAsync(CancellationToken.None);
            var r = await new ProbeService(dyn).ProbeAsync(urls[0], CancellationToken.None);
            var cand = r.Candidates.FirstOrDefault(c => c.Kind == "Video");
            if (cand == null || !Miliu.Preview.PreviewWindow.CanStreamDirectly(cand))
            {
                Check(false, "candidate", $"未取得可直链预览的视频候选 status={r.Status} count={r.Candidates.Count}");
                return;
            }
            var options = Miliu.Preview.PreviewWindow.BuildDirectOptions(cand);
            Check(options.Count >= 2 && options[0].Url == cand.Url, "quality-options", $"画质/源选项 {options.Count} 个：{string.Join(" / ", options.Select(o => o.Label))}");
            var req = new Preview.PreviewRequest(string.IsNullOrWhiteSpace(r.Title) ? "Rip 预览" : r.Title, options, r.FinalUrl, cand.ThumbnailUrl, cand, true);
            Preview.PreviewWindow.ShowPreview(req, forTest: true);
            win = Preview.PreviewWindow.InstanceForTest;
            Check(win != null, "window-created", "播放器窗口实例已创建");
            if (win == null) return;

            async Task<JsonElement?> StateAsync()
            {
                if (!win!.CoreReady) return null;
                try
                {
                    var raw = await win.EvaluateForTestAsync("JSON.stringify(window.__ripPlayer ? window.__ripPlayer.state() : null)");
                    var inner = JsonSerializer.Deserialize<string>(raw);
                    if (string.IsNullOrEmpty(inner) || inner == "null") return null;
                    using var doc = JsonDocument.Parse(inner);
                    return doc.RootElement.Clone();
                }
                catch { return null; }
            }
            async Task<bool> WaitState(Func<JsonElement, bool> ok, int milliseconds)
            {
                var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
                while (DateTime.UtcNow < until)
                {
                    var s = await StateAsync();
                    try { if (s.HasValue && ok(s.Value)) return true; } catch { /* 尚未加载完时 duration 等字段可能为 null */ }
                    await Task.Delay(200);
                }
                return false;
            }
            var ready = await WaitState(s => s.GetProperty("readyState").GetInt32() >= 2 && s.GetProperty("duration").GetDouble() > 0, 25000);
            var st = await StateAsync();
            if (!ready || !st.HasValue)
            {
                var last = st.HasValue ? st.Value.ToString() : "null";
                Check(false, "media-ready", "播放器未就绪 " + last);
                return;
            }
            var s0 = st.Value;
            double dur = s0.GetProperty("duration").GetDouble();
            Check(s0.GetProperty("controls").GetBoolean() && s0.GetProperty("seekable").GetDouble() > 1,
                "native-controls", $"controls={s0.GetProperty("controls").GetBoolean()} 可定位范围={s0.GetProperty("seekable").GetDouble():F2}s");
            Check(dur > 10.5, "full-duration", $"视频时长 {dur:F2}s（旧播放器仅截前 10 秒样本；>10.5s 证明在线播完整片）");
            Check(!s0.GetProperty("paused").GetBoolean() && s0.GetProperty("muted").GetBoolean(),
                "autoplay-muted", $"paused={s0.GetProperty("paused").GetBoolean()} muted={s0.GetProperty("muted").GetBoolean()} 画面={s0.GetProperty("videoWidth").GetInt32()}×{s0.GetProperty("videoHeight").GetInt32()}");
            var advanced = await WaitState(s => s.GetProperty("currentTime").GetDouble() > 0.25, 8000);
            st = await StateAsync();
            Check(advanced, "playing-progress", $"播放进度已推进到 {st?.GetProperty("currentTime").GetDouble():F2}s / {dur:F2}s");
            Check(s0.GetProperty("speedCount").GetInt32() >= 6, "speed-options", $"倍速选项 {s0.GetProperty("speedCount").GetInt32()} 个");

            // 倍速 1.5×：直接驱动 UI select 的 change 事件，读回 video.playbackRate。
            await win.EvaluateForTestAsync("(()=>{const s=document.getElementById('speed');s.value='1.5';s.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
            var rateOk = await WaitState(s => Math.Abs(s.GetProperty("playbackRate").GetDouble() - 1.5) < 0.001, 3000);
            st = await StateAsync();
            Check(rateOk, "speed-1.5", $"playbackRate={st?.GetProperty("playbackRate").GetDouble():F2}");

            // 进度条定位：先暂停，拖动到全片中段，读回 currentTime（模拟拖进度条触发 seek）。
            double seekTarget = dur * 0.5;
            await win.EvaluateForTestAsync($"(()=>{{const v=window.__ripPlayer.video;v.pause();v.currentTime={seekTarget.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)};return true}})()");
            var seekOk = await WaitState(s => s.GetProperty("paused").GetBoolean() && Math.Abs(s.GetProperty("currentTime").GetDouble() - seekTarget) < 0.75 && s.GetProperty("readyState").GetInt32() >= 2, 10000);
            st = await StateAsync();
            Check(seekOk, "seek-mid", $"暂停后定位到 {st?.GetProperty("currentTime").GetDouble():F2}s（目标 {seekTarget:F2}s，时长 {dur:F2}s）");

            // 音量滑块 40%，再点静音/开声。
            await win.EvaluateForTestAsync("(()=>{const a=document.getElementById('volume');a.value='40';a.dispatchEvent(new Event('input',{bubbles:true}));return true})()");
            var volOk = await WaitState(s => Math.Abs(s.GetProperty("volume").GetDouble() - 0.4) < 0.01 && !s.GetProperty("muted").GetBoolean(), 3000);
            st = await StateAsync();
            Check(volOk, "volume-40", $"volume={st?.GetProperty("volume").GetDouble():F2} muted={st?.GetProperty("muted").GetBoolean()}");
            await win.EvaluateForTestAsync("(()=>{document.getElementById('mute').click();return true})()");
            var muteOk = await WaitState(s => s.GetProperty("muted").GetBoolean(), 3000);
            Check(muteOk, "mute-toggle", "点击静音按钮后 muted=true");

            // 切到第二档画质：应重新加载分辨率、保留倍速与播放位置，并且仍在暂停状态不偷跑。
            if (options.Count >= 2)
            {
                int oldW = s0.GetProperty("videoWidth").GetInt32();
                await win.EvaluateForTestAsync("(()=>{const q=document.getElementById('quality');q.value='1';q.dispatchEvent(new Event('change',{bubbles:true}));return true})()");
                var switched = await WaitState(s => s.GetProperty("selectedQuality").GetInt32() == 1 && s.GetProperty("readyState").GetInt32() >= 2 && s.GetProperty("videoWidth").GetInt32() > 0 && s.GetProperty("videoWidth").GetInt32() != oldW, 15000);
                var s1 = await StateAsync();
                double pos = s1?.GetProperty("currentTime").GetDouble() ?? -1;
                Check(switched && s1.HasValue && Math.Abs(s1.Value.GetProperty("playbackRate").GetDouble() - 1.5) < 0.001 && Math.Abs(pos - seekTarget) < 1.0,
                    "quality-switch", $"档位0 {oldW}px → 档位1 {s1?.GetProperty("videoWidth").GetInt32()}×{s1?.GetProperty("videoHeight").GetInt32()}，倍速保持 {s1?.GetProperty("playbackRate").GetDouble():F2}，位置 {pos:F2}s（目标 {seekTarget:F2}s）");
            }

            // 关窗后重新打开：验证本地兼容样本（ffmpeg 10s MP4）也能喂给同一新播放器，且旧窗清理不残留。
            win.CloseForTest();
            win = null;
            await Task.Delay(900);
            var samplePlan = await Miliu.Preview.PreviewService.PrepareAsync(cand, r.FinalUrl, CancellationToken.None);
            bool sampleReady = samplePlan.Ok && samplePlan.Source != null && File.Exists(samplePlan.Source) && new FileInfo(samplePlan.Source).Length > 100_000;
            Check(sampleReady, "fallback-sample-ready", $"ffmpeg 兼容样本：{samplePlan.Kind} {new FileInfo(samplePlan.Source ?? "missing").Exists} bytes={(samplePlan.Source != null && File.Exists(samplePlan.Source) ? new FileInfo(samplePlan.Source).Length : 0)}");
            if (sampleReady)
            {
                var localReq = new Preview.PreviewRequest("本地兼容样本测试", new[] { new Preview.PreviewOption("兼容样本", samplePlan.Source!, true) }, r.FinalUrl, null, cand, false);
                Preview.PreviewWindow.ShowPreview(localReq, forTest: true);
                win = Preview.PreviewWindow.InstanceForTest;
                var localOk = win != null && await WaitState(s => s.GetProperty("readyState").GetInt32() >= 2 && s.GetProperty("duration").GetDouble() > 0, 20000);
                var sl = localOk ? await StateAsync() : null;
                Check(localOk && sl.HasValue && sl.Value.GetProperty("controls").GetBoolean() && sl.Value.GetProperty("videoWidth").GetInt32() > 0 && sl.Value.GetProperty("duration").GetDouble() > 5,
                    "local-sample-reopen", sl.HasValue ? $"重开窗口可播本地样本：{sl.Value.GetProperty("duration").GetDouble():F2}s {sl.Value.GetProperty("videoWidth").GetInt32()}×{sl.Value.GetProperty("videoHeight").GetInt32()} controls={sl.Value.GetProperty("controls").GetBoolean()}" : "重开后播放器未就绪");
                win?.CloseForTest();
                win = null;
                await Task.Delay(700);
                Check(!File.Exists(samplePlan.Source!), "local-sample-cleaned", $"关窗后自动删除本次 ffmpeg 临时样本：left_exists={File.Exists(samplePlan.Source!)}");
            }
        }
        catch (Exception ex)
        {
            Check(false, "exception", ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            try { win?.CloseForTest(); } catch { }
            await Task.Delay(500);
        }
        Console.WriteLine($"[Info/playertest] {total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// integtest：下载完整性受控验证（cloudflare 确定字节数端点）。
    /// T1 单连接精确字节数；T2 断点续传（预置半截 .part → 补齐到精确总长）；T3 多连接总量一致。
    private async Task RunIntegTestAsync()
    {
        int fail = 0;
        void Check(bool ok, string stage, string reason)
        {
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        var dir = @"D:\Projects\miliu-windows\build\integtest";
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir)) { try { File.Delete(f); } catch { } }
        await Task.Run(async () =>
        {
            const string Url = "https://speed.cloudflare.com/__down?bytes=1048576";   // 确定返回 1048576 字节
            const long Expected = 1048576;

            // T1 单连接
            var r1 = await Downloader.DownloadToFileAsync(Url, null, dir, "t1.bin", CancellationToken.None, connections: 1);
            Check(r1.Ok && r1.Bytes == Expected, "integ-single", $"bytes={r1.Bytes} {r1.Error ?? ""}");

            // T2 断点续传：预置 .part（前 524288 字节来自 T1 成品截断）→ Downloader 补齐
            var part = Path.Combine(dir, "t2.bin.part");
            using (var src = File.OpenRead(Path.Combine(dir, "t1.bin")))
            {
                await using var dst = File.Create(part);
                var buf = new byte[524288];
                await src.ReadExactlyAsync(buf);
                await dst.WriteAsync(buf);
            }
            var r2 = await Downloader.DownloadToFileAsync(Url, null, dir, "t2.bin", CancellationToken.None, connections: 1);
            Check(r2.Ok && r2.Bytes == Expected && File.Exists(Path.Combine(dir, "t2.bin")), "integ-resume",
                $"续传总长={r2.Bytes} {r2.Error ?? ""}");

            // T3 多连接（4 路）总量一致
            var r3 = await Downloader.DownloadToFileAsync(Url, null, dir, "t3.bin", CancellationToken.None, connections: 4);
            Check(r3.Ok && r3.Bytes == Expected, "integ-multi", $"bytes={r3.Bytes} backend={r3.Backend} {r3.Error ?? ""}");
            // T3b 真实 10MB 多连接：核对进度回调携带已下载字节/总大小（界面速率与体积的数据源）
            const long ProgExpected = 10L * 1024 * 1024;
            var multiSamples = new List<DownloadProgress>();
            var progressGate = new object();
            var capture = new Miliu.Download.InlineProgress<DownloadProgress>(p => { lock (progressGate) multiSamples.Add(p); });
            var rp = await Downloader.DownloadToFileAsync("https://proof.ovh.net/files/10Mb.dat", null, dir, "t3prog.bin", CancellationToken.None, capture, connections: 4);
            lock (progressGate)
                Check(rp.Ok && rp.Bytes == ProgExpected && multiSamples.Count > 0 && multiSamples.Any(p => p.BytesDone > 0 && p.BytesDone <= ProgExpected && p.BytesTotal == ProgExpected),
                    "integ-live-progress", $"真实传输进度样本 {multiSamples.Count} 次；末次 {multiSamples.LastOrDefault()?.BytesDone}/{multiSamples.LastOrDefault()?.BytesTotal} 字节 bytes={rp.Bytes} {rp.Error}");
            // T3c 真实单连接 Range 续传：从 rp 已下载成品截取前 5MB 作为 .part，再让 Downloader 补齐；
            // 首帧必须从 5MB 起算、最终与完整下载逐字节一致。
            const long Prefix = 5L * 1024 * 1024;
            var t2bPart = Path.Combine(dir, "t2b.bin.part");
            using (var full = File.OpenRead(Path.Combine(dir, "t3prog.bin")))
            await using (var partial = File.Create(t2bPart))
            {
                var buf = new byte[1024 * 1024];
                long left = Prefix;
                while (left > 0) { var n = await full.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left))); if (n <= 0) break; await partial.WriteAsync(buf.AsMemory(0, n)); left -= n; }
            }
            var resumeSamples = new List<DownloadProgress>();
            var resumeCapture = new Miliu.Download.InlineProgress<DownloadProgress>(p => { lock (resumeSamples) resumeSamples.Add(p); });
            var rProg = await Downloader.DownloadToFileAsync("https://proof.ovh.net/files/10Mb.dat", null, dir, "t2b.bin", CancellationToken.None, resumeCapture, connections: 1);
            var hFull = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, "t3prog.bin"))));
            var hRes = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, "t2b.bin"))));
            lock (resumeSamples)
                Check(rProg.Ok && rProg.Bytes == ProgExpected && hFull == hRes && resumeSamples.Any(p => p.Resumed && p.BytesDone == Prefix && p.BytesTotal == ProgExpected),
                    "integ-resume-range-progress", $"真实 Range 续传：{rProg.Bytes} 字节，哈希一致={hFull == hRes}，首帧已下 {resumeSamples.FirstOrDefault()?.BytesDone}/{resumeSamples.FirstOrDefault()?.BytesTotal}，resumed={resumeSamples.FirstOrDefault()?.Resumed}，样本={resumeSamples.Count}");

            // T4 长度不符拒绝：构造 Content-Length 谎报场景 → 用云_endpoint 与期望不符的断言不可行，
            // 改验伪媒体拒绝：把一个 HTML 页存成 .mp4 期望 → 伪媒体拒绝
            var htmlPath = Path.Combine(dir, "fake.html");
            await File.WriteAllTextAsync(htmlPath, "<html><body>not a video</body></html>");
            var fakeUrl = new Uri(htmlPath).AbsoluteUri;
            var d = UrlPolicy.EvaluateTextUrl(fakeUrl);
            Check(!d.Allowed, "integ-fakeblocked", $"file:// 由策略拒绝 verdict={d.Verdict}");

            // T5 空间预检：本批在途总量 + 保底水位 → 拒绝理由带具体数字（Mac 版语义）
            var over = Downloader.SpacePrecheck(dir, long.MaxValue / 2);
            Check(over != null && over.Error!.Contains("剩余空间不足"), "integ-space-precheck-over",
                over?.Error ?? "（未拒绝）");
            var ok = Downloader.SpacePrecheck(dir, 0);
            Check(ok == null, "integ-space-precheck-ok", "健康卷不阻塞");
        });
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// `Miliu thumbtest <页面URL>`：无头缩略图验证（探测 → 首个视频候选 → ffmpeg 抽帧 → 报告尺寸）。
    private async Task RunThumbTestAsync(List<string> urls)
    {
        try
        {
            if (urls.Count == 0) { RdLog.Error("cli", "thumbtest 需要一个页面 URL"); Shutdown(2); return; }
            using var dyn = new DynamicProbe();
            dyn.Show();
            await Task.Delay(500);
            var svc = new ProbeService(dyn);
            var r = await svc.ProbeAsync(urls[0], CancellationToken.None);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var ranked = ProbeService.RankForDownload(r, now).Take(3).ToList();
            if (ranked.Count == 0) { RdLog.Error("cli", "无可下载视频候选"); Shutdown(1); return; }
            var referer = string.IsNullOrEmpty(r.FinalUrl) ? null : r.FinalUrl;
            string? thumb = null; MediaCandidate cand = ranked[0];
            foreach (var c in ranked)
            {
                cand = c;
                RdLog.Info("cli", $"候选 {cand.Kind}/{cand.Ext} [{string.Join(",", cand.Tiers)}] {cand.Url}");
                thumb = await Miliu.Preview.PreviewService.GenerateThumbnailAsync(cand, referer);
                if (thumb != null) break;
            }
            if (thumb != null)
            {
                var size = new FileInfo(thumb).Length;
                var bytes = await File.ReadAllBytesAsync(thumb);
                var isJpeg = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
                RdLog.Info("cli", $"缩略图 {(isJpeg ? "OK(JPEG)" : "FAILED(非JPEG)")} {size} 字节 :: {thumb}");
                Shutdown(isJpeg ? 0 : 1);
            }
            else
            {
                RdLog.Error("cli", "缩略图生成失败");
                Shutdown(1);
            }
        }
        catch (Exception ex) { RdLog.Error("cli", "thumbtest 异常: " + ex); Shutdown(1); }
    }

    /// `Miliu probe-site <url>...`：总站模式（首页双腿 + 同源子页/翻页静态扫描，跨页聚合）。
    private async Task RunProbeSiteCliAsync(List<string> urls)
    {
        try
        {
            if (urls.Count == 0) { RdLog.Error("cli", "probe-site 需要至少一个 URL"); Shutdown(2); return; }
            using var dyn = new DynamicProbe();
            dyn.Show();
            await Task.Delay(500);
            var svc = new ProbeService(dyn);
            var results = new List<ProbeResult>();
            foreach (var url in urls)
            {
                var r = await svc.ProbeSiteAsync(url);
                results.Add(r);
                RdLog.Info("cli", $"[站点] {r.Status} 候选={r.Candidates.Count} :: {url}");
            }
            var opts = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var outDir = @"D:\Projects\miliu-windows\results";
            Directory.CreateDirectory(outDir);
            await File.WriteAllTextAsync(Path.Combine(outDir, $"probe-site-{ts}.json"), JsonSerializer.Serialize(results, opts));
            Shutdown(results.Any(r => r.Status == "OK") ? 0 : 1);
        }
        catch (Exception ex) { RdLog.Error("cli", "probe-site 异常: " + ex); Shutdown(1); }
    }

    /// aestest：AES-128 加密流端到端（Mac 版 aes-encryption.sh 语义）：
    /// ffmpeg 造真加密流 → 清单判定 → playlist 改写 → ffmpeg crypto 解密合流 → ffprobe 验证。
    private async Task RunAesTestAsync()
    {
        int fail = 0;
        void Check(bool ok, string stage, string reason)
        {
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        var ffmpeg = HlsDownloader.FfmpegPath;
        var ffprobe = @"D:\Projects\miliu-windows\tools\ffprobe.exe";
        var dir = @"D:\Projects\miliu-windows\build\aestest";
        if (ffmpeg == null || !File.Exists(ffprobe))
        {
            Console.WriteLine("TEST_RESULT stage=aes-env status=ENVIRONMENT reason=ffmpeg/ffprobe 缺失");
            Shutdown(78);
            return;
        }
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir)) { try { File.Delete(f); } catch { } }
        await Task.Run(async () =>
        {
            // ---- 造真 AES-128 加密流（显式 IV）----
            var keyPath = Path.Combine(dir, "key.bin");
            var keyBytes = new byte[16];
            Random.Shared.NextBytes(keyBytes);
            await File.WriteAllBytesAsync(keyPath, keyBytes);
            var keyInfo = Path.Combine(dir, "keyinfo");
            var iv = Convert.ToHexString(keyBytes).ToLowerInvariant();   // keyinfo 的 IV 不能带 0x（ffmpeg 会自加）
            await File.WriteAllTextAsync(keyInfo, $"key.bin\n{keyPath}\n{iv}");   // 第一行相对名：playlist URI="key.bin"
            var playlist = Path.Combine(dir, "enc.m3u8");
            var (encExit, encErr) = await RunTool(ffmpeg,
                $"-y -f lavfi -i testsrc2=size=320x240:duration=6:rate=10 " +
                $"-f lavfi -i sine=frequency=440:duration=6 " +
                $"-c:v libopenh264 -pix_fmt yuv420p -c:a aac -b:a 64k " +
                $"-hls_time 3 -hls_playlist_type vod -hls_key_info_file \"{keyInfo}\" " +
                $"-hls_segment_filename \"{Path.Combine(dir, "enc%d.ts")}\" \"{playlist}\"");
            Check(encExit == 0 && File.Exists(playlist), "aes-fixture", encExit == 0 ? "加密 fixture 生成" : encErr[^Math.Min(200, encErr.Length)..]);
            if (encExit != 0) return;

            var text = await File.ReadAllTextAsync(playlist);
            Check(Regex.IsMatch(text, @"#EXT-X-KEY:METHOD=AES-128", RegexOptions.IgnoreCase), "aes-manifest-detect", "清单含 METHOD=AES-128");
            var man = new MediaCandidate { Url = playlist, Ext = "m3u8", Kind = "Manifest" };
            PrivateInvokeEnrich(man, text);
            Check(man.Encrypted && !man.Drm, "aes-enrich", "RDManifestParser 等价判定 Encrypted=true / DRM=false");

            // ---- 改写 + ffmpeg crypto 解密合流 ----
            // 键必须与 RewritePlaylist 内部 Abs() 的解析结果一致（file:/// 绝对 URI）
            var dirUri = new Uri(dir.TrimEnd('\\') + Path.DirectorySeparatorChar);
            var lines = text.Split('\n').Select(l => l.Trim()).ToList();
            var segMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines)
                if (!line.StartsWith('#') && line.Length > 0)
                    segMap[new Uri(dirUri, line).AbsoluteUri] = System.IO.Path.Combine(dir, line).Replace('\\', '/');
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(text, @"URI=""([^""]+)"""))
                keys[new Uri(dirUri, m.Groups[1].Value).AbsoluteUri] = keyPath.Replace('\\', '/');
            var rewritten = HlsDownloader.RewritePlaylist(lines, dirUri.AbsoluteUri, segMap, keys);
            Check(rewritten.Any(l => l.StartsWith("#EXT-X-KEY") && l.Contains("key.bin") && !l.Contains("http")), "aes-rewrite-key", "KEY URI 改指本地（正斜杠）");
            var segLines = rewritten.Where(l => !l.StartsWith('#') && l.EndsWith(".ts")).ToList();
            Check(segLines.All(l => !l.StartsWith("http")), "aes-rewrite-segs", "分片全部改指本地");

            var localPl = Path.Combine(dir, "local.m3u8");
            await File.WriteAllTextAsync(localPl, string.Join("\n", rewritten), new UTF8Encoding(false));
            var outMp4 = Path.Combine(dir, "enc-out.mp4");
            var (mExit, mErr) = await RunTool(ffmpeg,
                $"-y -allowed_extensions ALL -protocol_whitelist file,crypto -i \"{localPl}\" -c copy -bsf:a aac_adtstoasc \"{outMp4}\"");
            var size = File.Exists(outMp4) ? new FileInfo(outMp4).Length : 0;
            Check(mExit == 0 && size > 0, "aes-merge", mExit == 0 ? $"解密合流 {size} 字节" : mErr[^Math.Min(300, mErr.Length)..]);

            var dur = await ProbeDuration(ffprobe, outMp4);
            Check(dur > 5.0, "aes-duration", $"时长 {dur:F1}s > 5s");
            var codec = await ProbeCodec(ffprobe, outMp4);
            Check(codec == "h264", "aes-codec", $"codec={codec}");

            // ---- METHOD=NONE 对照：明文流不误报 ----
            var plainPl = Path.Combine(dir, "plain.m3u8");
            var (pExit, _) = await RunTool(ffmpeg,
                $"-y -f lavfi -i testsrc2=size=320x240:duration=6:rate=10 " +
                $"-c:v libopenh264 -pix_fmt yuv420p -an " +
                $"-hls_time 3 -hls_playlist_type vod -hls_segment_filename \"{Path.Combine(dir, "plain%d.ts")}\" \"{plainPl}\"");
            if (pExit == 0)
            {
                var ptext = await File.ReadAllTextAsync(plainPl);
                var pman = new MediaCandidate { Url = plainPl, Ext = "m3u8", Kind = "Manifest" };
                PrivateInvokeEnrich(pman, ptext);
                Check(!pman.Encrypted && !pman.Drm, "aes-plain-no-false-positive", "明文清单零误报");
            }
        });
        RdLog.Info("aestest", fail == 0 ? "ALL AES CHECKS PASSED" : $"{fail} 项失败");
        Shutdown(fail == 0 ? 0 : 1);
    }

    private static async Task<(int exit, string stdoutAndErr)> RunTool(string exe, string args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe, Arguments = args, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, await outTask + await errTask);
    }

    private static async Task<double> ProbeDuration(string ffprobe, string file)
    {
        var (exit, outp) = await RunTool(ffprobe, $"-v error -show_entries format=duration -of csv=p=0 \"{file}\"");
        return exit == 0 && double.TryParse((outp ?? "").Trim().Split('\n').FirstOrDefault(), out var d) ? d : 0;
    }

    private static async Task<string> ProbeCodec(string ffprobe, string file)
    {
        var (exit, outp) = await RunTool(ffprobe, $"-v error -select_streams v:0 -show_entries stream=codec_name -of csv=p=0 \"{file}\"");
        return (outp ?? "").Trim().Split('\n').FirstOrDefault() ?? "";
    }

    /// policytest：边界等价套件（Mac 版 IPAddressPolicy/URLPolicy/redirect-policy/T60 核心断言）。
    private async Task RunPolicyTestAsync()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string stage, string reason)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        await Task.Run(() =>
        {
            // ---- IP 分类（IPACategoryForIPv4/IPv6 逐条对齐）----
            (string ip, IpCategory cat, string stage)[] ipCases =
            {
                ("127.0.0.1", IpCategory.Loopback, "ip-v4-loopback"),
                ("127.255.255.254", IpCategory.Loopback, "ip-v4-loopback-end"),
                ("0.0.0.0", IpCategory.Reserved, "ip-v4-zero"),
                ("10.0.0.5", IpCategory.Private, "ip-v4-10"),
                ("172.16.0.1", IpCategory.Private, "ip-v4-172-16"),
                ("172.31.255.255", IpCategory.Private, "ip-v4-172-31"),
                ("172.32.0.1", IpCategory.Public, "ip-v4-172-32-public"),
                ("192.168.1.1", IpCategory.Private, "ip-v4-192-168"),
                ("169.254.169.254", IpCategory.LinkLocal, "ip-v4-metadata"),
                ("100.64.0.1", IpCategory.Private, "ip-v4-cgnat"),
                ("224.0.0.1", IpCategory.Reserved, "ip-v4-multicast"),
                ("240.0.0.1", IpCategory.Reserved, "ip-v4-reserved"),
                ("255.255.255.255", IpCategory.Reserved, "ip-v4-broadcast"),
                ("192.0.0.1", IpCategory.Reserved, "ip-v4-192-0-0"),
                ("192.0.2.9", IpCategory.Reserved, "ip-v4-doc-192-0-2"),
                ("198.18.0.6", IpCategory.Reserved, "ip-v4-bench-198-18"),
                ("198.19.255.255", IpCategory.Reserved, "ip-v4-bench-198-19"),
                ("198.20.0.1", IpCategory.Public, "ip-v4-198-20-public"),
                ("203.0.113.7", IpCategory.Reserved, "ip-v4-doc-203"),
                ("8.8.8.8", IpCategory.Public, "ip-v4-public"),
                ("1.2.3", IpCategory.Reserved, "ip-malformed-short"),
                ("1.2.3.256", IpCategory.Reserved, "ip-malformed-octet"),
                ("::", IpCategory.Reserved, "ip-v6-unspecified"),
                ("::1", IpCategory.Loopback, "ip-v6-loopback"),
                ("fe80::1", IpCategory.LinkLocal, "ip-v6-linklocal"),
                ("fec0::1", IpCategory.Reserved, "ip-v6-sitelocal"),
                ("fc00::1", IpCategory.Private, "ip-v6-ula"),
                ("fd12::1", IpCategory.Private, "ip-v6-ula-fd"),
                ("ff02::1", IpCategory.Reserved, "ip-v6-multicast"),
                ("2001:db8::1", IpCategory.Reserved, "ip-v6-doc"),
                ("2002::1", IpCategory.Reserved, "ip-v6-6to4"),
                ("2001:0000::1", IpCategory.Reserved, "ip-v6-teredo"),
                ("::ffff:127.0.0.1", IpCategory.Loopback, "ip-v6-mapped-loopback"),
                ("::ffff:8.8.8.8", IpCategory.Public, "ip-v6-mapped-public"),
            };
            foreach (var (ip, cat, stage) in ipCases)
                Check(IpPolicy.CategoryForIpString(ip) == cat, stage, $"{ip} → {cat}");

            // ---- URL 文本策略（URLPolicy evaluateTextURL 逐条对齐）----
            (string url, bool allow, UrlVerdict verdict, string stage)[] textCases =
            {
                ("https://example.com/", true, UrlVerdict.Allowed, "url-https-allow"),
                ("http://8.8.8.8/", true, UrlVerdict.Allowed, "url-public-ip-allow"),
                ("file:///C:/x.txt", false, UrlVerdict.BlockedScheme, "url-file-blocked"),
                ("ftp://example.com/", false, UrlVerdict.BlockedCustomScheme, "url-ftp-blocked"),
                ("javascript:alert(1)", false, UrlVerdict.BlockedCustomScheme, "url-js-blocked"),
                ("https://@example.com/", false, UrlVerdict.BlockedReserved, "url-empty-userinfo"),
                ("https://user:pw@example.com/", false, UrlVerdict.BlockedReserved, "url-credentials"),
                ("http://localhost/", false, UrlVerdict.BlockedLoopback, "url-localhost"),
                ("http://sub.localhost/", false, UrlVerdict.BlockedLoopback, "url-localhost-sub"),
                ("http://127.0.0.1/", false, UrlVerdict.BlockedLoopback, "url-ip-loopback"),
                ("http://192.168.1.1/", false, UrlVerdict.BlockedPrivate, "url-ip-private"),
                ("http://169.254.169.254/latest/meta-data/", false, UrlVerdict.BlockedLinkLocal, "url-ip-metadata"),
                ("http://[::1]/", false, UrlVerdict.BlockedLoopback, "url-ip6-loopback"),
                ("http://0.0.0.0/", false, UrlVerdict.BlockedReserved, "url-ip-zero"),
                ("not a url", false, UrlVerdict.BlockedCustomScheme, "url-garbage"),
                ("", false, UrlVerdict.BlockedReserved, "url-empty"),
            };
            foreach (var (url, allow, verdict, stage) in textCases)
            {
                var d = UrlPolicy.EvaluateTextUrl(url);
                Check(d.Allowed == allow && d.Verdict == verdict, stage, $"verdict={d.Verdict}");
            }

            // ---- fake-ip：仅系统代理启用时按代理地址放行（第 39 轮语义，双态全套 + 段边界）----
            UrlPolicy.SetSystemProxyActiveOverride(false);
            var d0 = UrlPolicy.EvaluateTextUrl("http://198.18.0.6/");
            Check(!d0.Allowed && d0.Verdict == UrlVerdict.BlockedReserved, "url-fakeip-no-proxy", $"verdict={d0.Verdict}");
            var d0b = UrlPolicy.EvaluateTextUrl("http://198.19.255.255/");
            Check(!d0b.Allowed, "url-fakeip-no-proxy-end", "代理关时段内仍拒");
            UrlPolicy.SetSystemProxyActiveOverride(true);
            var d1 = UrlPolicy.EvaluateTextUrl("http://198.18.0.6/");
            Check(d1.Allowed, "url-fakeip-proxy-on", "代理启用时放行");
            var d1b = UrlPolicy.EvaluateTextUrl("http://198.18.0.0/");
            Check(d1b.Allowed, "url-fakeip-proxy-start", "段首 198.18.0.0 放行");
            var d1c = UrlPolicy.EvaluateTextUrl("http://198.19.255.255/");
            Check(d1c.Allowed, "url-fakeip-proxy-end", "段尾 198.19.255.255 放行");
            var d2 = UrlPolicy.EvaluateTextUrl("http://198.17.0.6/");
            Check(d2.Allowed, "url-fakeip-boundary", "198.17 属公网故对照放行（与 Mac proxy-fakeip.sh 一致）");
            var d3 = UrlPolicy.EvaluateTextUrl("http://198.20.0.6/");
            Check(d3.Allowed, "url-fakeip-boundary2", "198.20 属公网故对照放行");
            var d4 = UrlPolicy.EvaluateTextUrl("http://10.0.0.1/");
            Check(!d4.Allowed, "url-fakeip-private-still-blocked", "代理开着私网照旧拦截（边界未削弱）");
            var d5 = UrlPolicy.EvaluateTextUrl("http://127.0.0.1/");
            Check(!d5.Allowed, "url-fakeip-loopback-still-blocked", "代理开着回环照旧拦截");
            // 解析后逐 IP：fake-ip 段 + 代理开 → 放行；其余保留段逐 IP 拒；空列表 fail-closed
            var r1 = UrlPolicy.EvaluateResolvedIps(new Uri("https://a.com/"), new[] { "198.18.0.36", "8.8.8.8" });
            Check(r1.Allowed, "resolved-fakeip", "解析为 fake-ip（代理开）放行");
            UrlPolicy.SetSystemProxyActiveOverride(false);
            var r2 = UrlPolicy.EvaluateResolvedIps(new Uri("https://a.com/"), new[] { "198.18.0.36", "8.8.8.8" });
            Check(!r2.Allowed, "resolved-fakeip-no-proxy", "代理关时逐 IP 拒");
            var r3 = UrlPolicy.EvaluateResolvedIps(new Uri("https://a.com/"), new[] { "8.8.8.8", "192.168.1.1" });
            Check(!r3.Allowed, "resolved-mixed", "任一 IP 危险即拒绝");
            var r4 = UrlPolicy.EvaluateResolvedIps(new Uri("https://a.com/"), Array.Empty<string>());
            Check(!r4.Allowed && r4.Verdict == UrlVerdict.BlockedReserved, "resolved-empty", "空列表宁严勿宽");
            UrlPolicy.SetSystemProxyActiveOverride(null);

            // ---- 重定向策略 ----
            var rr = UrlPolicy.EvaluateRedirect(new Uri("http://example.com/"), new Uri("https://example.com/"));
            Check(!rr.Allowed && rr.Verdict == UrlVerdict.BlockedScheme, "redirect-downgrade", "HTTPS→HTTP 拒绝");
            var rr2 = UrlPolicy.EvaluateRedirect(new Uri("https://example.com/"), new Uri("http://example.com/"));
            Check(rr2.Allowed, "redirect-upgrade", "HTTP→HTTPS 放行");
            var rr3 = UrlPolicy.EvaluateRedirect(new Uri("http://127.0.0.1/"), new Uri("https://example.com/"));
            Check(!rr3.Allowed, "redirect-loopback", "重定向到回环拒绝");
            var rr4 = UrlPolicy.EvaluateRedirect(new Uri("https://evil.com/"), new Uri("https://example.com/"));
            Check(rr4.Allowed, "redirect-other-host", "跨域公网重定向本阶段放行（IP 校验在解析后）");

            // ---- 链接签名新鲜度（T60 语义）----
            long now = 1_800_000_000;
            long E(string u) => ProbeService.LinkExpiryEpoch(u);
            Check(E("https://a/f.mp4?secure=AAAA,1811111111") > now, "t60-fresh", "未来秒 = Fresh");
            Check(E("https://a/f.mp4?secure=AAAA,1790000000") > 0 && E("https://a/f.mp4?secure=AAAA,1790000000") < now, "t60-expired", "过去秒 = Expired");
            Check(E("https://a/f.mp4?expires=1811111111") > now, "t60-expires", "expires 键");
            Check(E("https://a/f.mp4?token=xyz,1811111111") > now, "t60-token", "token 键逗号尾缀");
            Check(E("https://a/f.mp4?secure=AAAA,0x1F") == 0, "t60-nondecimal", "非十进制 = Unknown");
            Check(E("https://a/f.mp4?secure=AAAA,42") == 0, "t60-short", "过短数字 = Unknown");
            Check(E("https://a/f.mp4?sig=1e9") == 0, "t60-1e9", "科学计数 = Unknown");
            Check(E("https://a/f.mp4") == 0, "t60-none", "无过期时刻 = Unknown，绝不猜");

            // ---- 分片收口/同族身份（segment-filter 语义）----
            var k1 = ProbeService.IdentityKey("https://h/v/01_x.mp4?index=0&start=0&end=100&brs=1&bre=2&token=a,1811111111");
            var k2 = ProbeService.IdentityKey("https://h/v/01_x.mp4?index=1&start=100&end=200&brs=3&bre=4&token=b,1791111111");
            Check(k1 == k2, "family-segments", "同路径不同分片/签名 → 同族");
            Check(ProbeService.IdentityKey("https://h/v/01_x.mp4?param=keep") != ProbeService.IdentityKey("https://h/v/02_x.mp4?param=keep"), "family-distinct", "不同路径不同族");
            Check(ProbeService.TierFromUrl("https://a/408297-sc-1080p.mp4") == "1080p", "tier-from-url", "文件名画质识别");
            Check(ProbeService.TierOf(1080) == "1080p" && ProbeService.TierOf(2000) == "2160p" && ProbeService.TierOf(449) == "360p", "tier-map", "六档映射边界");

            // ---- TLS 信任窄容错（RDTLSTrust 判据纯函数：吊销不可得是唯一容错分支）----
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.NoError)
                  == TlsVerdict.Trust, "tls-clean", "无错 = 信任");
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.Revoked)
                  == TlsVerdict.RejectRevoked, "tls-revoked", "已吊销 = 拒");
            Check(TlsTrust.ClassifyChain(
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.Revoked |
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.RevocationStatusUnknown)
                  == TlsVerdict.RejectRevoked, "tls-revoked-strict", "吊销 + 状态未知并存仍拒（宁严勿宽）");
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.OfflineRevocation)
                  == TlsVerdict.TolerateRevocationUnknown, "tls-offline", "吊销离线 = 唯一容错分支");
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.RevocationStatusUnknown)
                  == TlsVerdict.TolerateRevocationUnknown, "tls-unknown", "吊销状态未知 = 容错");
            Check(TlsTrust.ClassifyChain(
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.OfflineRevocation |
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.PartialChain)
                  == TlsVerdict.TolerateRevocationUnknown, "tls-offline-partial", "离线导致 PartialChain 容错");
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.UntrustedRoot)
                  == TlsVerdict.RejectUntrusted, "tls-untrusted", "不受信根 = 拒");
            Check(TlsTrust.ClassifyChain(
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.OfflineRevocation |
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.NotTimeValid)
                  == TlsVerdict.RejectUntrusted, "tls-offline-expired", "离线 + 过期并存仍拒");
            Check(TlsTrust.ClassifyChain(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.PartialChain)
                  == TlsVerdict.RejectOther, "tls-partial", "无离线解释的 PartialChain = 拒");
            Check(TlsTrust.ClassifyChain(
                      System.Security.Cryptography.X509Certificates.X509ChainStatusFlags.NotSignatureValid)
                  == TlsVerdict.RejectUntrusted, "tls-badsig", "签名无效 = 拒");

            // ---- manifest 语义（METHOD=NONE 不误报 / AES-128 / FairPlay DRM / 密钥轮换 / 隐式 IV / DASH）----
            var man1 = new MediaCandidate { Url = "https://a/m.m3u8", Ext = "m3u8", Kind = "Manifest" };
            PrivateInvokeEnrich(man1, "#EXT-X-KEY:METHOD=NONE\n#EXTINF:4,\nseg1.ts\n");
            Check(!man1.Encrypted && !man1.Drm, "manifest-none", "METHOD=NONE 不误报 DRM/加密");
            var man2 = new MediaCandidate { Url = "https://a/m.m3u8", Ext = "m3u8", Kind = "Manifest" };
            PrivateInvokeEnrich(man2, "#EXT-X-KEY:METHOD=AES-128,URI=\"k\"\n#EXTINF:4,\nseg1.ts\n");
            Check(man2.Encrypted && !man2.Drm, "manifest-aes128", "AES-128 标记加密");
            var man3 = new MediaCandidate { Url = "https://a/m.m3u8", Ext = "m3u8", Kind = "Manifest" };
            PrivateInvokeEnrich(man3, "#EXT-X-KEY:METHOD=SAMPLE-AES,KEYFORMAT=\"com.apple.streamingkeydelivery\",URI=\"k\"\n#EXTINF:4,\nseg1.ts\n");
            Check(man3.Drm, "manifest-fairplay", "SAMPLE-AES/FairPlay 标记 DRM");

            // 密钥轮换：两把密钥分别改写（Mac aes-encryption.sh 断言 3）
            var rot = "#EXT-X-KEY:METHOD=AES-128,URI=\"https://a/k1\"\n" +
                      "#EXTINF:4,\nseg1.ts\n" +
                      "#EXT-X-KEY:METHOD=AES-128,URI=\"https://a/k2\"\n" +
                      "#EXTINF:4,\nseg2.ts\n";
            var rotLines = rot.Split('\n').Where(l => l.Length > 0).ToList();
            var segMap = new Dictionary<string, string>
            {
                ["https://a/seg1.ts"] = "D:/w/seg-000000.ts",
                ["https://a/seg2.ts"] = "D:/w/seg-000001.ts",
            };
            var keys = new Dictionary<string, string> { ["https://a/k1"] = "D:/w/key-0.bin", ["https://a/k2"] = "D:/w/key-1.bin" };
            var rw = HlsDownloader.RewritePlaylist(rotLines, "https://a/m.m3u8", segMap, keys);
            var k1Lines = rw.Where(l => l.Contains("key-0.bin")).ToList();
            var k2Lines = rw.Where(l => l.Contains("key-1.bin")).ToList();
            Check(k1Lines.Count == 1 && k2Lines.Count == 1, "manifest-keyrotation", "两把密钥分别改写");
            Check(rw[3].Contains("key-1.bin") && rw[5].Contains("seg-000001.ts"), "manifest-keyrotation-order", "轮换后第二分片挂第二密钥");

            // 隐式 IV：KEY 行无 IV= 属性 → 改写不得虚构 IV（Mac aes-encryption.sh 断言 2）
            var noIv = HlsDownloader.RewritePlaylist(
                new List<string> { "#EXT-X-KEY:METHOD=AES-128,URI=\"https://a/k1\"", "#EXTINF:4,", "seg1.ts" },
                "https://a/m.m3u8", segMap, keys);
            Check(noIv[0].Contains("key-0.bin") && !noIv[0].Contains("IV="), "manifest-implicit-iv", "隐式 IV 不虚构属性");

            // DASH ContentProtection → DRM
            var dash = new MediaCandidate { Url = "https://a/d.mpd", Ext = "mpd", Kind = "Manifest" };
            PrivateInvokeEnrich(dash, "<Representation height=\"720\"/><ContentProtection value=\"cenc\"/>");
            Check(dash.Drm, "manifest-dash-drm", "DASH ContentProtection 一律标 DRM");
            var dash2 = new MediaCandidate { Url = "https://a/d.mpd", Ext = "mpd", Kind = "Manifest" };
            PrivateInvokeEnrich(dash2, "<Representation height=\"1080\"/><Representation height=\"360\"/>");
            Check(!dash2.Drm && dash2.Tiers.Contains("1080p") && dash2.Tiers.Contains("360p"), "manifest-dash-tiers", "DASH 档位无 DRM 误报");
        });
        RdLog.Info("policytest", $"{total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    private static void PrivateInvokeEnrich(MediaCandidate man, string body)
    {
        // 借助反射调用 ProbeService 的 EnrichManifest（与生产路径同一实现）
        var mi = typeof(ProbeService).GetMethod("EnrichManifest",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        if (mi == null) { Console.WriteLine("ENRICH_ERR: EnrichManifest 未找到"); return; }
        try { mi.Invoke(null, new object?[] { man, body, man.Url }); }
        catch (Exception ex)
        {
            Console.WriteLine("ENRICH_ERR: " + (ex.InnerException?.Message ?? ex.Message));
        }
    }

    /// waltest：WAL 契约自检（对齐 Mac 版 queue-wal.sh 核心断言与 TEST_RESULT 输出契约）。
    private async Task RunWalTestAsync()
    {
        int fail = 0;
        void Check(bool ok, string stage, string reason)
        {
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        await Task.Run(() =>
        {
            var dir = @"D:\Projects\miliu-windows\build\waltest";
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, "queue.wal");
            try { File.Delete(f); } catch { }
            var wal = new QueueWal(f);

            // T1 编码/解码往返：一行一条、坏行丢弃不废整条队列
            wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = "j1", ["url"] = "https://a/b.mp4" }, 0);
            wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = "j2", ["url"] = "https://a/c.mp4" }, 1);
            wal.AppendStarted("j1");
            wal.AppendProgress("j1", 40);
            var rec = QueueWalOps.DecodeData(File.ReadAllBytes(f));
            Check(rec.Records.Count == 4 && rec.Discarded == 0, "wal-roundtrip", $"记录 4 条坏行 {rec.Discarded}");
            var live = QueueWalOps.Replay(rec.Records);
            Check(live.Count == 2 &&
                  live[0]["identifier"].GetString() == "j1" &&
                  live[0]["percent"].GetDouble() == 40 &&
                  live[0]["wasRunning"].GetBoolean(), "wal-replay", "重放顺序/进度/运行态");

            // T2 终态即离开队列
            wal.AppendTerminal("j1", 0);
            live = QueueWalOps.Replay(QueueWalOps.DecodeData(File.ReadAllBytes(f)).Records);
            Check(live.Count == 1 && live[0]["identifier"].GetString() == "j2", "wal-terminal", "终态后不再占位");

            // T3 进度 5% 节流
            wal.Truncate();
            wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = "p" }, 0);
            int logged = 0;
            foreach (var pct in new[] { 1, 4, 5, 5.4, 6, 9.9, 10.0 })
            {
                var before = File.ReadAllBytes(f).Length;
                wal.AppendProgress("p", pct);
                if (File.ReadAllBytes(f).Length > before) logged++;
            }
            Check(logged == 2, "wal-throttle", "5% 步进节流（0→5→10 各记一次）");

            // T4 尾部半截行恢复：坏尾丢弃、完整记录保留、新记录不接在撕裂行后
            wal.Truncate();
            wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = "k1" }, 0);
            File.AppendAllText(f, "{\"op\":\"progre");   // 模拟撕裂尾行（无 \n）
            var wal2 = new QueueWal(f);
            wal2.AppendProgress("k1", 50);
            var after = QueueWalOps.DecodeData(File.ReadAllBytes(f));
            var liveAfter = QueueWalOps.Replay(after.Records);
            Check(liveAfter.Count == 1 &&
                  liveAfter[0]["percent"].GetDouble() == 50 &&
                  after.Discarded == 0, "wal-tail", "撕裂尾行被收编/截断，先前记录完整");

            // T4b 真实跨进程 SIGKILL 恢复（Mac 版 T60a–h 语义）：
            //   子进程真的入队、真的 started、真的写到 60%，然后被父进程强杀（无 dealloc、无收尾代码）；
            //   新实例用同一份 WAL 恢复：任务回来了 / 正是强杀时在途那个 / 进度 60% / 画质 720p 仍在。
            var childPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName
                            ?? throw new InvalidOperationException("取不到当前 exe 路径");
            var walDir2 = @"D:\Projects\miliu-windows\build\waltest-kill";
            Directory.CreateDirectory(walDir2);
            var walFile2 = Path.Combine(walDir2, "queue.wal");
            foreach (var stale in Directory.GetFiles(walDir2)) { try { File.Delete(stale); } catch { } }
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = childPath,
                Arguments = $"walwriter \"{walFile2}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            using var child = System.Diagnostics.Process.Start(psi)!;
            // 等子进程写完 60%（轮询 WAL 文件，最多 20s；同时确认子进程没闪退）
            bool sawProgress = false;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline && !sawProgress)
            {
                if (child.HasExited) break;
                try
                {
                    var text = File.Exists(walFile2) ? File.ReadAllText(walFile2) : "";
                    if (text.Contains("\"progress\"") && text.Contains("60")) sawProgress = true;
                }
                catch { }
                if (!sawProgress) System.Threading.Thread.Sleep(200);
            }
            var childExitedEarly = child.HasExited;
            child.Kill(entireProcessTree: true);   // SIGKILL：无 dealloc、无正常退出路径
            child.WaitForExit();
            System.Threading.Thread.Sleep(300);
            Check(!childExitedEarly, "wal-kill-child", childExitedEarly ? "子进程闪退" : "子进程在途被强杀");
            // 新实例恢复
            var recovered2 = new QueueWal(walFile2).RecoveredItems();
            var item2 = recovered2.FirstOrDefault(it => it.TryGetValue("identifier", out var id) && id.GetString() == "killme");
            var pct2 = item2 != null && item2.TryGetValue("percent", out var pe) && pe.ValueKind == System.Text.Json.JsonValueKind.Number ? pe.GetDouble() : -1;
            var wasRunning2 = item2 != null && item2.TryGetValue("wasRunning", out var wr) && wr.ValueKind == System.Text.Json.JsonValueKind.True;
            var quality2 = item2 != null && item2.TryGetValue("quality", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.String ? q.GetString() : "";
            Check(recovered2.Count == 1, "wal-kill-recovered", $"强杀后恢复 {recovered2.Count} 个任务");
            Check(item2 != null && pct2 == 60, "wal-kill-progress", $"正是被杀时在途那个，进度 {pct2}%");
            Check(wasRunning2, "wal-kill-wasrunning", "wasRunning=true（恢复为 Interrupted 语义）");
            Check(quality2 == "720p", "wal-kill-quality", "画质 720p 仍在（入队后回填的元数据不丢）");
            // 终态后不再复活
            var wal3 = new QueueWal(walFile2);
            wal3.AppendTerminal("killme", 2);
            var after2 = new QueueWal(walFile2).RecoveredItems();
            Check(after2.Count == 0, "wal-kill-terminal", "终态即离开队列，不复活");

            // T5 压缩判据 + 原子压缩
            Check(QueueWalOps.CompactionNeeded(201, 5), "wal-compact-rule-lines", ">200 行需压缩");
            Check(QueueWalOps.CompactionNeeded(41, 5), "wal-compact-rule-terminal", "41 行 / 5 活 > 4*5+20 需压缩");
            Check(!QueueWalOps.CompactionNeeded(40, 5), "wal-compact-rule-no", "40 行 / 5 活 = 边界不压缩（与 Mac 版一致）");
            Check(!QueueWalOps.CompactionNeeded(40, 8), "wal-compact-rule-no2", "40 行 / 8 活不压缩");
            wal.Truncate();
            for (int i = 0; i < 105; i++)   // 210 行 > 200 触发压缩
            {
                wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = $"c{i}" }, i);
                wal.AppendTerminal($"c{i}", 0);
            }
            wal.CompactIfNeeded();
            var compacted = QueueWalOps.DecodeData(File.ReadAllBytes(f)).Records;
            Check(compacted.Count == 0, "wal-compact-atomic", "全终态压缩后为空日志");
        });
        RdLog.Info("waltest", fail == 0 ? "ALL WAL CHECKS PASSED" : $"{fail} 项失败");
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// `Miliu download <页面URL>...`：探测 → 选最优视频候选 → 下载到 downloads/。
    private async Task RunDownloadCliAsync(List<string> urls)
    {
        int exit = 0;
        try
        {
            if (urls.Count == 0) { RdLog.Error("cli", "download 模式需要至少一个页面 URL"); Shutdown(2); return; }
            using var dyn = new DynamicProbe();
            dyn.Show();
            await Task.Delay(500);
            var svc = new ProbeService(dyn);
            // 自动化验收可指定隔离下载目录；正常使用仍是设置/默认目录。
            var dest = Environment.GetEnvironmentVariable("RIP_DOWNLOAD_DIR") is { Length: > 0 } testDest
                ? Path.GetFullPath(testDest)
                : AppPaths.DefaultDownloadDir;
            Directory.CreateDirectory(dest);
            var wal = new QueueWal(AppPaths.QueueWalFile);
            var recovered = wal.RecoveredItems();
            if (recovered.Count > 0)
                RdLog.Warn("cli", $"WAL 恢复：{recovered.Count} 个历史中断任务（本轮继续，恢复执行列入后续轮次）");
            var summary = new StringBuilder();
            summary.AppendLine($"# Rip Windows 版下载实测 — {DateTime.Now:yyyyMMdd-HHmmss}");
            summary.AppendLine();
            var dlResults = new List<object>();
            foreach (var url in urls)
            {
                // m3u8 直链：跳过探测，直接 HLS 下载合流（MILIU_TIER=720p 可选档位）
                if (url.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    var name = Downloader.FileNameFrom(url, $"hls-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
                    var tier = Environment.GetEnvironmentVariable("MILIU_TIER");
                    var h = await HlsDownloader.DownloadAsync(url, null, dest, name, tier, CancellationToken.None);
                    var hSig = VerifySignature(h.Ok ? h.FilePath : "");
                    RdLog.Info("cli", $"HLS 下载 {(h.Ok ? "OK" : "FAILED")} 分片={h.Segments} sig={hSig} :: {h.Error ?? url}");
                    summary.AppendLine($"## {url}");
                    summary.AppendLine($"- HLS：{(h.Ok ? "成功" : "失败")} 分片 {h.Segments} 文件头={hSig} {h.Error ?? ""}");
                    summary.AppendLine($"- 保存：{h.FilePath}");
                    summary.AppendLine();
                    dlResults.Add(new { url, h.Ok, h.Segments, hSig });
                    continue;
                }
                var r = await svc.ProbeAsync(url, CancellationToken.None);
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var ranked = ProbeService.RankForDownload(r, now).Take(5).ToList();
                if (ranked.Count == 0)
                {
                    RdLog.Warn("cli", $"无可下载视频候选 {url}（候选 {r.Candidates.Count}）");
                    summary.AppendLine($"## {url}\n- 未发现可下载视频候选（候选 {r.Candidates.Count}）");
                    continue;
                }
                // 候选逐个重试：403/伪媒体/传输失败即换下一个（Mac 版 DownloadLinkRefresher 语义）；
                // 全军覆没时整页重探一次拿新鲜签名（Mac 第 41 轮：410 后自动刷新不再白刷）
                DownloadOutcome outcome = new(false, 0, "", "未尝试");
                MediaCandidate pick = ranked[0];
                var jobId = Guid.NewGuid().ToString("N")[..12];
                wal.AppendEnqueued(new Dictionary<string, object?>
                {
                    ["id"] = jobId,
                    ["url"] = url,
                    ["quality"] = ranked[0].Tiers.Count > 0 ? ranked[0].Tiers.Max() : "",
                }, Math.Max(urls.IndexOf(url), 0));
                wal.AppendStarted(jobId);
                for (int pass = 0; pass < 2 && !outcome.Ok; pass++)
                {
                    var round = ranked;
                    if (pass == 1)
                    {
                        RdLog.Warn("cli", $"首轮 {ranked.Count} 候选全部失败，整页重探刷新签名 {url}");
                        var r2 = await svc.ProbeAsync(url, CancellationToken.None);
                        if (r2.Status != "OK" || r2.Candidates.Count == 0) break;
                        round = ProbeService.RankForDownload(r2, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Take(5).ToList();
                        if (round.Count == 0) break;
                    }
                    foreach (var cand in round)
                    {
                        pick = cand;
                        var name = Downloader.FileNameFrom(pick.Url,
                            string.IsNullOrEmpty(r.Title) ? null : r.Title + PickExt(pick));
                        RdLog.Info("cli", $"尝试候选(第{pass + 1}轮) {pick.Kind}/{pick.Ext} [{string.Join(",", pick.Tiers)}] expiry={ProbeService.LinkExpiryEpoch(pick.Url)} {pick.Url}");
                        if (pick.Ext == "m3u8")
                        {
                            var tier = pick.Tiers.Count > 0 ? pick.Tiers.Max() : null;
                            var h = await HlsDownloader.DownloadAsync(pick.Url,
                                string.IsNullOrEmpty(r.FinalUrl) ? null : r.FinalUrl, dest, name, tier, CancellationToken.None);
                            outcome = h.Ok
                                ? new DownloadOutcome(true, new FileInfo(h.FilePath).Length, h.FilePath, null, "hls")
                                : new DownloadOutcome(false, 0, "", h.Error, "hls");
                        }
                        else
                        {
                            outcome = await Downloader.DownloadToFileAsync(pick.Url,
                                string.IsNullOrEmpty(r.FinalUrl) ? null : r.FinalUrl, dest, name, CancellationToken.None);
                        }
                        RdLog.Info("cli", $"结果 {(outcome.Ok ? "OK" : "FAILED")} bytes={outcome.Bytes} backend={outcome.Backend} :: {outcome.Error ?? ""}");
                        if (outcome.Ok) break;
                    }
                }
                wal.AppendTerminal(jobId, outcome.Ok ? 0 : 1);
                wal.CompactIfNeeded();
                var sig = VerifySignature(outcome.Ok ? outcome.FilePath : "");
                RdLog.Info("cli", $"下载 {(outcome.Ok ? "OK" : "FAILED")} bytes={outcome.Bytes} sig={sig} backend={outcome.Backend} :: {outcome.Error ?? ""}");
                summary.AppendLine($"## {url}");
                summary.AppendLine($"- 探测：{r.Status} 候选 {r.Candidates.Count}");
                summary.AppendLine($"- 选定：{pick.Kind}/{pick.Ext} [{(pick.Tiers.Count > 0 ? string.Join(",", pick.Tiers) : "-")}] {pick.Url}");
                summary.AppendLine($"- 下载：{(outcome.Ok ? "成功" : "失败")} {outcome.Bytes} 字节 后端={outcome.Backend} 文件头={sig} {outcome.Error ?? ""}");
                summary.AppendLine($"- 保存：{outcome.FilePath}");
                summary.AppendLine();
                dlResults.Add(new { url, pick.Url, outcome.Ok, outcome.Bytes, outcome.Backend, sig });
            }
            var outDir = @"D:\Projects\miliu-windows\results";
            Directory.CreateDirectory(outDir);
            var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            await File.WriteAllTextAsync(Path.Combine(outDir, $"download-{ts}.md"), summary.ToString());
            RdLog.Info("cli", "下载实测完成");
            exit = dlResults.Any(d => (bool)d.GetType().GetProperty("Ok")!.GetValue(d)!) ? 0 : 1;
        }
        catch (Exception ex)
        {
            RdLog.Error("cli", "download CLI 异常: " + ex);
            exit = 1;
        }
        Shutdown(exit);
    }

    private static MediaCandidate? PickBest(ProbeResult r)
    {
        // 优先：有画质档位的直链视频（档位最多/最高档最大），其次任意视频/清单；
        // 同族内让位给带新鲜签名（secure 未过期）的候选——Mac 版第 41 轮 T60 语义。
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var videos = r.Candidates.Where(c => c.Kind is "Video" or "Manifest").ToList();
        if (videos.Count == 0) return null;
        int FreshRank(MediaCandidate c)
        {
            var e = ProbeService.LinkExpiryEpoch(c.Url);
            if (e > now) return 1;   // Fresh
            if (e == 0) return 0;    // Unknown：不参与让位，也不因此拒绝
            return -1;               // Expired：让位
        }
        return videos
            .OrderByDescending(FreshRank)
            .ThenByDescending(c => c.Tiers.Count)
            .ThenByDescending(c => c.Tiers
                .Select(t => int.TryParse(t.TrimEnd('p'), out var n) ? n : 0)
                .DefaultIfEmpty(0).Max())
            .ThenBy(c => c.Ext == "m3u8" ? 0 : 1)   // MVP 先直链 mp4，HLS 待 ffmpeg 就位
            .First();
    }

    private static string PickExt(MediaCandidate c) => "." + (c.Ext.Length > 0 ? c.Ext : "mp4");

    /// 文件头签名验证：mp4=ftyp / matroska=EBML / flac=fLaC / mp3=ID3 or 0xFFEx。
    private static string VerifySignature(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "(无文件)";
            var b = new byte[16];
            using var fs = File.OpenRead(path);
            var n = fs.Read(b, 0, b.Length);
            if (n < 8) return "(过小)";
            if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p') return "ftyp(mp4)";
            if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return "EBML(mkv/webm)";
            if (b[0] == 'f' && b[1] == 'L' && b[2] == 'a' && b[3] == 'C') return "fLaC";
            if (b[0] == 'I' && b[1] == 'D' && b[2] == '3') return "ID3(mp3)";
            if (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) return "MP3帧";
            return $"未知({Convert.ToHexString(b, 0, 8)})";
        }
        catch (Exception ex) { return "(校验失败:" + ex.Message + ")"; }
    }

    private async Task RunProbeCliAsync(List<string> urls)
    {
        int exit = 0;
        try
        {
            if (urls.Count == 0)
            {
                RdLog.Error("cli", "probe 模式需要至少一个 URL：Miliu probe <url> [url...]");
                Shutdown(2);
                return;
            }
            RdLog.Info("cli", $"probe 模式：{urls.Count} 个 URL");
            using var dyn = new DynamicProbe();
            dyn.Show();
            await Task.Delay(500);   // 等 WebView2 初始化完成
            var svc = new ProbeService(dyn);
            var results = new List<ProbeResult>();
            foreach (var url in urls)
            {
                try
                {
                    var r = await svc.ProbeAsync(url, CancellationToken.None);
                    results.Add(r);
                    RdLog.Info("cli", $"[{results.Count}/{urls.Count}] {r.Status} 候选={r.Candidates.Count} :: {url}");
                }
                catch (Exception ex)
                {
                    results.Add(new ProbeResult { InputUrl = url, Status = "FAILED", Error = ex.Message });
                    RdLog.Error("cli", $"[{results.Count}/{urls.Count}] 异常 {ex.GetType().Name}: {ex.Message} :: {url}");
                }
            }
            var outDir = @"D:\Projects\miliu-windows\results";
            Directory.CreateDirectory(outDir);
            var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var jsonPath = Path.Combine(outDir, $"probe-{ts}.json");
            var opts = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(results, opts));
            // 摘要
            var ok = results.Count(r => r.Status == "OK");
            var blocked = results.Count(r => r.Status == "BLOCKED");
            var failed = results.Count(r => r.Status != "OK" && r.Status != "BLOCKED");
            var totalCandidates = results.Sum(r => r.Candidates.Count);
            var summary = new StringBuilder();
            summary.AppendLine($"# Rip Windows 版探测实测 — {ts}");
            summary.AppendLine();
            summary.AppendLine($"- URL 数：{results.Count}（OK {ok} / BLOCKED {blocked} / FAILED {failed}）");
            summary.AppendLine($"- 候选资源总数：{totalCandidates}");
            summary.AppendLine();
            foreach (var r in results)
            {
                summary.AppendLine($"## {r.InputUrl}");
                summary.AppendLine($"- 状态：{r.Status}　候选：{r.Candidates.Count}　静态 {r.StaticMs}ms　动态 {r.DynamicMs}ms");
                if (r.Reason != null) summary.AppendLine($"- 说明：{r.Reason}");
                foreach (var c in r.Candidates.Take(12))
                {
                    var tiers = c.Tiers.Count > 0 ? " [" + string.Join(",", c.Tiers) + "]" : "";
                    var flag = c.Drm ? " 🔒DRM" : c.Encrypted ? " 🔑AES-128" : "";
                    summary.AppendLine($"  - {c.Kind}/{c.Ext}{tiers}{flag} ← {c.Source}　{c.Url}");
                }
                if (r.Candidates.Count > 12) summary.AppendLine($"  - …其余 {r.Candidates.Count - 12} 条见 JSON");
                summary.AppendLine();
            }
            var mdPath = Path.Combine(outDir, $"probe-{ts}.md");
            await File.WriteAllTextAsync(mdPath, summary.ToString());
            RdLog.Info("cli", $"结果已写入 {jsonPath} 与 {mdPath}");
            exit = ok > 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            RdLog.Error("cli", "CLI 致命异常: " + ex);
            exit = 1;
        }
        Shutdown(exit);
    }

    // ================= UI 几何等价套件（uigeomtest）=================
    // 真实主窗口 + UIAutomation 驱动：零人工点击、跑完自关；看门狗兜底，任何卡死都不在用户桌面留窗口。
    // 口径对齐 Mac 版 UIExperienceTests（几何 / 不重叠 / 容器内）与 AGENTS.md 第 4 节（版本号小字浅灰不可交互）。

    private static async Task PumpAsync(Window win, int frames = 4)
    {
        for (int i = 0; i < frames; i++)
        {
            await win.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            await Task.Delay(60);
        }
    }

    private static Rect RectOf(Window win, FrameworkElement? fe)
    {
        if (fe == null || fe.ActualWidth <= 0 || fe.ActualHeight <= 0) return Rect.Empty;
        try
        {
            var origin = fe.TransformToAncestor(win).Transform(new Point(0, 0));
            return new Rect(origin, new Size(fe.ActualWidth, fe.ActualHeight));
        }
        catch { return Rect.Empty; }
    }

    private static bool Overlaps(Rect a, Rect b)
    {
        if (a.IsEmpty || b.IsEmpty) return false;
        var inter = Rect.Intersect(a, b);
        return inter.Width > 0.5 && inter.Height > 0.5;
    }

    private static bool Inside(Rect outer, Rect inner, double tol = 1.5)
    {
        if (outer.IsEmpty || inner.IsEmpty) return false;
        return inner.Left >= outer.Left - tol && inner.Top >= outer.Top - tol &&
               inner.Right <= outer.Right + tol && inner.Bottom <= outer.Bottom + tol;
    }

    private static List<T> FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        var result = new List<T>();
        void Walk(DependencyObject o)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
                if (c is T t) result.Add(t);
                Walk(c);
            }
        }
        Walk(root);
        return result;
    }

    // 几何导出：把当前窗口（顶栏/底栏 + 当前可见页）里所有「会被调整的控件」真实矩形打成 JSON 行。
    // 口径：坐标原点 = 窗口内容区左上角（不含标题栏）；单位 = WPF 逻辑像素（100% 缩放下与屏幕像素 1:1）。
    // 只收 Border/Button/TextBlock/TextBox/ComboBox/ListView/Image/StatusBar/RadioButton/Grid/StackPanel/DockPanel/GridViewColumnHeader，
    // 跳过模板内部零件（滚动条、ListBoxItem 等）以免噪音；非 ASCII 一律转 \uXXXX，任何控制台代码页下都不乱码。
    private static void EmitGeomDump(Window win, string pageTag)
    {
        static bool Want(FrameworkElement fe) => fe is Border or Button or TextBlock or TextBox or ComboBox
            or ListView or Image or System.Windows.Controls.Primitives.StatusBar or RadioButton
            or Grid or StackPanel or DockPanel or Canvas or CheckBox or GridViewColumnHeader;

        static string TextOf(FrameworkElement fe) => fe switch
        {
            TextBlock tb => tb.Text ?? "",
            TextBox tx => tx.Text ?? "",
            Button b => b.Content as string ?? "",
            RadioButton rb => rb.Content as string ?? "",
            ComboBox cb => cb.Text ?? "",
            GridViewColumnHeader gch => gch.Content as string ?? "",
            _ => "",
        };

        // 模板内部零件整棵跳过：按钮/页签/下拉/列头的内层 Border 及其文字，外层真实控件已经够用。
        static bool SkipName(string n) => n is "bd" or "border" or "templateRoot" or "splitBorder"
            or "HeaderBorder" or "HeaderPressBorder" or "HeaderHoverBorder";

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (var ch in s)
            {
                if (ch == '\\') sb.Append("\\\\");
                else if (ch == '"') sb.Append("\\\"");
                else if (ch < 0x20 || ch > 0x7E) sb.Append($"\\u{(int)ch:X4}");
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        if (win.Content is not DependencyObject root) return;
        var rootFe = win.Content as FrameworkElement;
        Console.WriteLine($"GEOM_DUMP_BEGIN page={pageTag} outer={win.ActualWidth:F2}x{win.ActualHeight:F2} client={rootFe?.ActualWidth ?? 0:F2}x{rootFe?.ActualHeight ?? 0:F2}");

        int auto = 0;
        void Walk(DependencyObject o, int depth, string parentId)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
                string id = parentId;
                if (c is FrameworkElement fe)
                {
                    // 不可见子树整棵跳过：折叠页的子元素还留着上一轮的 ActualWidth，直接量会量到残留值。
                    if (!fe.IsVisible || SkipName(fe.Name)) continue;
                    if (Want(fe))
                    {
                        var r = RectOf(win, fe);
                        if (!r.IsEmpty)
                        {
                            id = fe.Name.Length > 0 ? fe.Name : $"auto{auto++}_{fe.GetType().Name}";
                            Console.WriteLine("GEOM " + $"{{\"page\":\"{pageTag}\",\"id\":\"{Esc(id)}\",\"type\":\"{fe.GetType().Name}\",\"name\":\"{Esc(fe.Name)}\",\"text\":\"{Esc(TextOf(fe))}\",\"x\":{r.X:F2},\"y\":{r.Y:F2},\"w\":{r.Width:F2},\"h\":{r.Height:F2},\"depth\":{depth},\"parent\":\"{Esc(parentId)}\"}}");
                        }
                    }
                }
                Walk(c, depth + 1, id);
            }
        }
        Walk(root, 0, "");
        Console.WriteLine($"GEOM_DUMP_END page={pageTag}");
    }

    private async Task RunUiGeomTestAsync()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string stage, string reason)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        void Info(string stage, string msg) => Console.WriteLine($"INFO stage={stage} {msg}");

        _ = Task.Run(async () =>
        {
            // 240s：120s 实测会被「同机正开着 Rip 在测」抢 CPU/网络误杀（uigeomtest 47/90 处被强退）
            await Task.Delay(TimeSpan.FromSeconds(240));
            Console.WriteLine("TEST_RESULT stage=uigeom-watchdog status=FAIL reason=240s 超时强退");
            Environment.Exit(78);
        });

        var win = new MainWindow();
        try
        {
            MainWindow = win;
            win.Show();
            await PumpAsync(win, 6);

            var root = System.Windows.Automation.AutomationElement.FromHandle(
                new System.Windows.Interop.WindowInteropHelper(win).Handle);
            Check(root != null && !root.Current.IsOffscreen,
                "uigeom-window-shown", $"真实窗口已渲染 IsOffscreen={root?.Current.IsOffscreen}");

            AutomationElement? Find(ControlType ct, string name) => root?.FindFirst(TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ct),
                    new PropertyCondition(AutomationElement.NameProperty, name)));
            bool UiaHidden(AutomationElement? el) => el == null || el.Current.IsOffscreen;

            // ---- 1. 最小窗口钳制（MinWidth/MinHeight = 760×438）----
            win.Width = 400; win.Height = 200;
            await PumpAsync(win, 5);
            Check(Math.Abs(win.ActualWidth - 760) < 1.5 && Math.Abs(win.ActualHeight - 438) < 1.5,
                "uigeom-min-clamp", $"请求 400×200 → 实际 {win.ActualWidth:F0}×{win.ActualHeight:F0}（应钳到 760×438）");
            Check(Math.Abs(win.MinWidth - 760) < 0.5 && Math.Abs(win.MinHeight - 438) < 0.5,
                "uigeom-min-declared", $"MinWidth={win.MinWidth:F0} MinHeight={win.MinHeight:F0}");

            // ---- 2. 最小窗口下的左右栏几何 ----
            double pageW = win.PageProbe.ActualWidth;
            double lW = win.PageProbe.ColumnDefinitions[0].ActualWidth;
            double rW = win.PageProbe.ColumnDefinitions[1].ActualWidth;
            var pageOrigin = win.PageProbe.TransformToAncestor(win).Transform(new Point(0, 0));
            var leftRect = new Rect(pageOrigin, new Size(lW, win.PageProbe.ActualHeight));
            var rightRect = new Rect(new Point(pageOrigin.X + lW, pageOrigin.Y), new Size(rW, win.PageProbe.ActualHeight));

            Check(Math.Abs(lW - 280) < 1.5, "uigeom-min-left-floor", $"最小窗口左栏 {lW:F1}（列 MinWidth=280 生效）");
            Check(Math.Abs((lW + rW) - pageW) < 1.5, "uigeom-min-cols-fill", $"左 {lW:F1}+右 {rW:F1}={lW + rW:F1}，页宽 {pageW:F1}");
            Info("uigeom-ratio-min", $"最小窗口实际左右比 {lW / (lW + rW):F3}；Mac 版 0.30×(760-48)=213.6 → 差异登记");
            Info("uigeom-client-min", $"外框 {win.ActualWidth:F0}×{win.ActualHeight:F0} / 内容区 {pageW:F0}×{win.PageProbe.ActualHeight:F0}（Mac 版 760×438 指内容区）");

            var listRect = RectOf(win, win.CandidateList);
            var titleRect0 = RectOf(win, win.DetailTitle);
            Check(Inside(leftRect, listRect), "uigeom-min-left-inside", $"列表 {listRect} 在左栏 {leftRect}");
            Check(Inside(rightRect, titleRect0), "uigeom-min-right-inside", $"详情标题 {titleRect0} 在右栏 {rightRect}");
            Check(listRect.Right <= titleRect0.Left + 1.5, "uigeom-min-nooverlap", $"列表右沿 {listRect.Right:F1} ≤ 详情左沿 {titleRect0.Left:F1}");

            // ---- 3. 默认窗口下 3:7 ----
            win.Width = 1080; win.Height = 660;
            await PumpAsync(win, 5);
            double lD = win.PageProbe.ColumnDefinitions[0].ActualWidth;
            double rD = win.PageProbe.ColumnDefinitions[1].ActualWidth;
            double ratio = lD / (lD + rD);
            Check(Math.Abs(ratio - 0.30) < 0.01, "uigeom-ratio-default", $"默认窗口左右比 {ratio:F3}（应 0.300）");
            Check(lD >= 280, "uigeom-ratio-floor", $"默认窗口左栏 {lD:F1} ≥ 280");

            var pageOrigin2 = win.PageProbe.TransformToAncestor(win).Transform(new Point(0, 0));
            var pageRect = new Rect(pageOrigin2, new Size(win.PageProbe.ActualWidth, win.PageProbe.ActualHeight));
            var rightRect2 = new Rect(new Point(pageOrigin2.X + lD, pageOrigin2.Y), new Size(rD, win.PageProbe.ActualHeight));

            // ---- 4. 右上角版本号控件（AGENTS.md 第 4 节：小字、浅灰、不可交互、不遮挡）----
            var vt = win.VersionText.Text ?? "";
            Check(Regex.IsMatch(vt, @"^v\d+\.\d+$"), "uigeom-version-format", $"版本号 {vt}");
            int fixRound = 48;
            try { fixRound = JsonDocument.Parse(File.ReadAllText(@"D:\Projects\miliu-windows\PROJECT_VERSION.json")).RootElement.GetProperty("fixRound").GetInt32(); }
            catch { }
            Check(vt.EndsWith("." + fixRound, StringComparison.Ordinal), "uigeom-version-fixround", $"{vt} 应以 .{fixRound} 结尾（PROJECT_VERSION.json 唯一来源）");
            Check(win.VersionText.FontSize <= 12, "uigeom-version-small", $"FontSize={win.VersionText.FontSize}");
            if (win.VersionText.Foreground is System.Windows.Media.SolidColorBrush sb)
            {
                var c = sb.Color;
                Check(c.R >= 0x90 && c.G >= 0x90 && c.B >= 0x90 && Math.Abs(c.R - c.G) <= 10 && Math.Abs(c.G - c.B) <= 10,
                    "uigeom-version-lightgray", $"#{c.R:X2}{c.G:X2}{c.B:X2}");
            }
            else Check(false, "uigeom-version-lightgray", "前景不是纯色画刷");
            Check(!win.VersionText.IsHitTestVisible, "uigeom-version-nohit", "IsHitTestVisible=false");
            var vRect = RectOf(win, win.VersionText);
            Check(vRect.Right <= win.ActualWidth + 1.5 && vRect.Bottom <= win.ActualHeight + 1.5,
                "uigeom-version-inwindow", $"{vRect} 在窗口 {win.ActualWidth:F0}×{win.ActualHeight:F0} 内");
            Check(vRect.Left > win.ActualWidth * 0.5 && vRect.Top < win.ActualHeight * 0.25,
                "uigeom-version-topright", $"位于右上角 {vRect}");
            Check(!Overlaps(vRect, pageRect), "uigeom-version-noocclude", "不遮挡页面内容区");
            var vEl = Find(ControlType.Text, vt);
            if (vEl != null)
            {
                Check(!vEl.Current.IsKeyboardFocusable, "uigeom-version-nofocus", "UIA 不可聚焦");
                bool interactive = vEl.TryGetCurrentPattern(InvokePattern.Pattern, out _)
                                || vEl.TryGetCurrentPattern(ValuePattern.Pattern, out _)
                                || vEl.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _);
                Check(!interactive, "uigeom-version-nopattern", "无 Invoke/Value/SelectionItem 模式（不可交互）");
            }
            else Check(false, "uigeom-version-uia", "UIA 找不到版本号文本");

            // ---- 5. 详情标题：完整显示、不截断、不与字段重叠（Mac UID-1..7 等价）----
            const string LongTitle = "这是一个非常非常长的视频标题用于验证详情区域标题不会被省略号截断并且下方字段整体下移不会重叠";
            win.DetailTitle.Text = LongTitle;
            await PumpAsync(win, 4);
            Check(win.DetailTitle.Text == LongTitle, "uigeom-title-full", "标题未被数据层截断");
            Check(!win.DetailTitle.Text.Contains('…'), "uigeom-title-noellipsis", "标题不含省略号");
            Check(win.DetailTitle.TextWrapping == TextWrapping.Wrap, "uigeom-title-wrap", $"TextWrapping={win.DetailTitle.TextWrapping}");
            Check(win.DetailTitle.TextTrimming == TextTrimming.None, "uigeom-title-notrim", $"TextTrimming={win.DetailTitle.TextTrimming}");
            var tRect = RectOf(win, win.DetailTitle);
            Check(Inside(rightRect2, tRect), "uigeom-title-inside", $"标题 {tRect} 在右栏 {rightRect2}");
            var fields = new FrameworkElement?[] { win.TierCombo, win.DetailSource, win.DetailUrl, win.DownloadBtn, win.PreviewBtn, win.DetailThumbBox };
            foreach (var f in fields)
            {
                var fr = RectOf(win, f);
                if (fr.IsEmpty) continue;
                var tag = f?.Name ?? f?.GetType().Name ?? "?";
                Check(Inside(rightRect2, fr), $"uigeom-field-inside-{tag}", $"{fr} 在右栏内");
                Check(!Overlaps(tRect, fr), $"uigeom-title-nooverlap-{tag}", $"标题与 {tag} 不重叠");
            }

            // ---- 6. 三页切换（UIAutomation SelectionItemPattern 驱动，零人工点击）----
            var pageOf = new Dictionary<string, Grid>
            {
                ["探测"] = win.PageProbe,
                ["下载"] = win.PageDownloads,
                ["设置"] = win.PageSettings,
            };
            foreach (var name in new[] { "探测", "下载", "设置" })
            {
                var tab = Find(ControlType.RadioButton, name);
                if (tab == null) { Check(false, $"uigeom-tab-{name}", "UIA 找不到页签"); continue; }
                if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pat) || pat is not SelectionItemPattern sip)
                { Check(false, $"uigeom-tab-{name}", "页签无 SelectionItemPattern"); continue; }
                sip.Select();
                await PumpAsync(win, 4);

                // ---- 6b. 几何导出（1:1 HTML 布局稿的起始值 / 改完后比对目标几何）----
                // 先把详情标题恢复默认文案：第 5 节塞过超长标题，会污染默认几何。
                win.DetailTitle.Text = "（未选择资源）";
                await PumpAsync(win, 2);
                EmitGeomDump(win, name == "探测" ? "probe" : name == "下载" ? "downloads" : "settings");

                int visible = new[] { win.PageProbe, win.PageDownloads, win.PageSettings }.Count(g => g.Visibility == Visibility.Visible);
                Check(visible == 1, $"uigeom-tab-{name}-single", $"可见页数 {visible}（应恰好 1）");
                Check(pageOf[name].Visibility == Visibility.Visible, $"uigeom-tab-{name}-page", $"{name}页可见");
                Check(sip.Current.IsSelected, $"uigeom-tab-{name}-selected", "UIA 读回已选中");

                var probeBtn = Find(ControlType.Button, "探测");
                var logBtn = Find(ControlType.Button, "打开日志文件夹");
                if (name == "探测")
                {
                    Check(!UiaHidden(probeBtn), "uigeom-vis-probe", "探测页「探测」按钮 UIA 可见");
                    Check(UiaHidden(logBtn), "uigeom-vis-settings-hidden", "设置页按钮不得可见");
                }
                else if (name == "设置")
                {
                    Check(!UiaHidden(logBtn), "uigeom-vis-settings", "设置页按钮 UIA 可见");
                    Check(UiaHidden(probeBtn), "uigeom-vis-probe-hidden", "探测页按钮不得可见");
                }
                else
                {
                    Check(UiaHidden(probeBtn) && UiaHidden(logBtn), "uigeom-vis-download-only", "下载页下探测/设置按钮均不得可见");
                }
            }

            // ---- 6c. 内容过滤器必须生效（回归：曾漏在 OnProbe 里直接塞 ItemsSource，
            //      导致开了「只显示视频」仍看到一堆 image）----
            {
                var sample = new List<MediaCandidate>
                {
                    new() { Url = "https://x/v/a.mp4", Kind = "Video", Ext = "mp4", Tiers = { "720p" } },
                    new() { Url = "https://x/i/b.jpg", Kind = "Image", Ext = "jpg" },
                    new() { Url = "https://x/i/c.png", Kind = "Image", Ext = "png" },
                    new() { Url = "https://x/v/d.m3u8", Kind = "Manifest", Ext = "m3u8" },
                };
                var saved = win.LastProbeForTest;
                win.SetProbeForTest(new ProbeResult { Candidates = sample, Status = "OK" });

                win.PrefVideoOnly.IsChecked = true; win.PrefImageOnly.IsChecked = false;
                await PumpAsync(win, 2);
                var afterVideo = win.VisibleCandidatesForTest();
                Check(afterVideo.Count == 2 && afterVideo.All(c => c.Kind != "Image"),
                    "uigeom-filter-video-only",
                    $"只显示视频 → {afterVideo.Count} 条（{string.Join(",", afterVideo.Select(c => c.Kind))}，应为 2 条且无 Image）");

                win.PrefVideoOnly.IsChecked = false; win.PrefImageOnly.IsChecked = true;
                await PumpAsync(win, 2);
                var afterImage = win.VisibleCandidatesForTest();
                Check(afterImage.Count == 2 && afterImage.All(c => c.Kind == "Image"),
                    "uigeom-filter-image-only",
                    $"只显示图片 → {afterImage.Count} 条（{string.Join(",", afterImage.Select(c => c.Kind))}，应为 2 条且全 Image）");

                win.PrefVideoOnly.IsChecked = true; win.PrefImageOnly.IsChecked = true;
                await PumpAsync(win, 2);
                Check(win.VisibleCandidatesForTest().Count == 0, "uigeom-filter-both-empty",
                    $"同开两个开关 → {win.VisibleCandidatesForTest().Count} 条（应 0）");

                win.PrefVideoOnly.IsChecked = false; win.PrefImageOnly.IsChecked = false;
                await PumpAsync(win, 2);
                win.SetProbeForTest(saved);
            }

            // ---- 7. 设置页：控件在页内、互不重叠（Mac UIX-4..9 等价）----
            var setRect = RectOf(win, win.PageSettings);
            var setControls = new List<FrameworkElement> { win.PrefDownloadDir, win.PrefPerf, win.LabelDownloadDir, win.LabelPerf, win.PrefVideoOnly, win.PrefImageOnly };
            setControls.AddRange(FindVisual<Button>(win.PageSettings));
            foreach (var c in setControls)
            {
                var r = RectOf(win, c);
                Check(Inside(setRect, r), $"uigeom-set-inside-{(c.Name.Length > 0 ? c.Name : c.GetType().Name)}", $"{r} 在设置页 {setRect}");
            }
            for (int i = 0; i < setControls.Count; i++)
                for (int j = i + 1; j < setControls.Count; j++)
                {
                    var a = RectOf(win, setControls[i]);
                    var b = RectOf(win, setControls[j]);
                    if (a.IsEmpty || b.IsEmpty) continue;
                    Check(!Overlaps(a, b), $"uigeom-set-nooverlap-{i}-{j}", $"{setControls[i].Name}/{setControls[j].Name} 不重叠");
                }

            win.Close();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"TEST_RESULT stage=uigeom-exception status=FAIL reason={ex.GetType().Name}: {ex.Message}");
            fail++; total++;
            try { win.Close(); } catch { }
        }
        Console.WriteLine($"[Info/uigeomtest] {total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// tlstest：真站 TLS 信任端到端回归守卫（已吊销 / 已过期 / 正常 三站对照）。
    /// 守卫的缺陷：HttpClientHandler 未开吊销检查 + Validate 在 errors==None 时早退 → 已吊销证书被放行。
    private async Task RunTlsTestAsync()
    {
        int fail = 0, total = 0;
        void Check(bool ok, string stage, string reason)
        {
            total++;
            Console.WriteLine($"TEST_RESULT stage={stage} status={(ok ? "PASS" : "FAIL")} reason={reason}");
            if (!ok) fail++;
        }
        try
        {
            var probe = new StaticProbe();
            // 1) 已吊销：必须拒
            var revoked = await probe.FetchWithPolicyAsync("https://revoked.badssl.com/", CancellationToken.None);
            Check(!revoked.Ok, "tls-real-revoked", $"已吊销站应被拒，实际 ok={revoked.Ok} err={revoked.Error ?? "(无)"}");
            // 2) 已过期：必须拒
            var expired = await probe.FetchWithPolicyAsync("https://expired.badssl.com/", CancellationToken.None);
            Check(!expired.Ok, "tls-real-expired", $"已过期站应被拒，实际 ok={expired.Ok} err={expired.Error ?? "(无)"}");
            // 3) 正常站：必须放行（防误伤）
            var good = await probe.FetchWithPolicyAsync("https://badssl.com/", CancellationToken.None);
            Check(good.Ok, "tls-real-good", $"正常站应放行，实际 ok={good.Ok} err={good.Error ?? "(无)"}");
        }
        catch (Exception ex)
        {
            Check(false, "tls-real-exception", ex.GetType().Name + ": " + ex.Message);
        }
        Console.WriteLine($"[Info/tlstest] {total - fail}/{total} 通过");
        Shutdown(fail == 0 ? 0 : 1);
    }

    /// probebatch：批量真实站点探测（目标：3000+ 唯一主域名，双失败率统计）。
    ///   用法：Miliu probebatch --list <域名清单> --out <逐站 JSONL> [--limit N]
    /// 逐站口径：先探 https://<域名>/；抓取层失败则回退 http://<域名>/（同一站同一页，仅协议不同）。
    /// 三类互斥结果：OK（拿到页面且候选≥1）/ NO_CANDIDATE（拿到页面但候选 0）/ FETCH_FAIL（两腿都没拿到页面，含策略 BLOCKED）。
    /// 增量写 JSONL + 启动时跳过已完成域名 → 断点续跑。
    private async Task RunProbeBatchAsync(List<string> args)
    {
        string GetOpt(string name, string def = "") =>
            args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? def;

        var listPath = GetOpt("--list");
        var outPath = GetOpt("--out");
        var limit = int.TryParse(GetOpt("--limit", "0"), out var lim) ? lim : 0;
        if (string.IsNullOrEmpty(listPath) || string.IsNullOrEmpty(outPath))
        {
            RdLog.Error("batch", "用法：Miliu probebatch --list <域名清单> --out <jsonl> [--limit N]");
            Shutdown(2);
            return;
        }
        if (Environment.GetEnvironmentVariable("MILIU_LOG_DIR") is { Length: > 0 } logDir)
            RdLog.LogDir = logDir;

        var domains = File.ReadAllLines(listPath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
        if (limit > 0) domains = domains.Take(limit).ToList();

        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(outPath))
            foreach (var line in File.ReadLines(outPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("domain", out var d) && d.GetString() is { Length: > 0 } s)
                        done.Add(s);
                }
                catch { /* 损坏行忽略 */ }
            }
        var todo = domains.Where(d => !done.Contains(d)).ToList();
        Console.WriteLine($"[Info/batch] 清单 {domains.Count} / 已完成 {done.Count} / 本轮 {todo.Count}");

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var dyn = new DynamicProbe();
        dyn.Show();
        await Task.Delay(500);
        var svc = new ProbeService(dyn);

        int ok = 0, noCand = 0, fetchFail = 0, n = 0;
        var opts = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var domain in todo)
        {
            n++;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string outcome = "FETCH_FAIL", scheme = "https", reason = "", err = "";
            int candidates = 0;
            bool staticOk = false, dynamicOk = false;
            string finalUrl = "";
            bool guardTripped = false;
            try
            {
                var r = await GuardedProbeAsync(svc, "https://" + domain + "/");
                if (r.Status != "BLOCKED" && !r.StaticOk && !r.DynamicOk)
                {
                    var r2 = await GuardedProbeAsync(svc, "http://" + domain + "/");
                    if (r2.StaticOk || r2.DynamicOk) { scheme = "http"; r = r2; }
                    else { reason = "https 与 http 均未取得页面"; err = (r.Error ?? r.Reason ?? "") + " | http: " + (r2.Error ?? r2.Reason ?? ""); }
                }
                staticOk = r.StaticOk; dynamicOk = r.DynamicOk;
                candidates = r.Candidates.Count;
                finalUrl = r.FinalUrl ?? "";
                if (r.Status == "BLOCKED") { outcome = "FETCH_FAIL"; reason = "策略 BLOCKED: " + (r.Reason ?? ""); err = r.Reason ?? ""; }
                else if (!staticOk && !dynamicOk) { outcome = "FETCH_FAIL"; if (reason.Length == 0) { reason = "未取得页面"; err = r.Error ?? r.Reason ?? ""; } }
                else if (candidates == 0) { outcome = "NO_CANDIDATE"; reason = r.Reason ?? "未发现媒体资源"; }
                else { outcome = "OK"; reason = ""; }
            }
            catch (SiteTimeoutException)
            {
                outcome = "FETCH_FAIL"; reason = "单站总超时（护栏 240s）"; err = "疑似动态腿/渲染器挂起，已重建动态腿后继续";
                guardTripped = true;
            }
            catch (Exception ex) { outcome = "FETCH_FAIL"; reason = "异常 " + ex.GetType().Name; err = ex.Message; }
            if (guardTripped)
            {
                var freshDyn = await RecreateDynamicProbeAsync(dyn);
                if (freshDyn == null) { RdLog.Error("batch", "动态腿重建失败，批次终止（probebatch 断点续跑可恢复）"); Shutdown(3); return; }
                dyn = freshDyn;
                svc = new ProbeService(dyn);
            }
            sw.Stop();
            if (outcome == "OK") ok++; else if (outcome == "NO_CANDIDATE") noCand++; else fetchFail++;

            var rec = new { domain, scheme, outcome, candidates, staticOk, dynamicOk, finalUrl, reason, error = err, ms = sw.ElapsedMilliseconds, ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
            await File.AppendAllTextAsync(outPath, JsonSerializer.Serialize(rec, opts) + "\n");
            if (n % 25 == 0 || n == todo.Count)
                Console.WriteLine($"[Info/batch] {n}/{todo.Count} OK={ok} 无候选={noCand} 抓取失败={fetchFail}");
        }
        Console.WriteLine($"[Info/batch] 完成 OK={ok} 无候选={noCand} 抓取失败={fetchFail}");
        try { dyn.Dispose(); } catch { }
        Shutdown(0);
    }

    /// 单站单次探测护栏：双腿+动态重试+manifest 富化的有界叠加实测最坏 ≈ 215-228s（csftr.com 215s），
    /// 240s 只拦「无界挂起」（WebView2 渲染器卡死类，V1 长尾来源）；触发抛 SiteTimeoutException。
    private static readonly TimeSpan SiteGuardCap = TimeSpan.FromSeconds(240);

    private static async Task<ProbeResult> GuardedProbeAsync(ProbeService service, string url)
    {
        var t = service.ProbeAsync(url, CancellationToken.None);
        var finished = await Task.WhenAny(t, Task.Delay(SiteGuardCap));
        if (finished != t) throw new SiteTimeoutException();
        return await t;
    }

    /// 护栏触发后重建动态腿：WebView2 渲染器卡死不重建会毒化整个 worker（V1 11.4h 长尾来源）。
    /// UserDataFolder 锁随浏览器进程退出异步释放 → 失败重试 3 次（间隔 5s，失败实例先释放）。
    private static async Task<DynamicProbe?> RecreateDynamicProbeAsync(DynamicProbe old)
    {
        try { old.Dispose(); } catch { }
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            DynamicProbe? fresh = null;
            try
            {
                fresh = new DynamicProbe();
                fresh.Show();
                await Task.Delay(500);
                await fresh.EnsureReadyAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(90));
                RdLog.Warn("batch", "动态腿已重建（第 " + attempt + " 次尝试成功）");
                return fresh;
            }
            catch (Exception ex)
            {
                if (fresh != null) { try { fresh.Dispose(); } catch { } }
                RdLog.Warn("batch", "动态腿重建失败（第 " + attempt + " 次）: " + ex.Message);
                await Task.Delay(5000);
            }
        }
        return null;
    }

    /// 护栏超时专用异常：与普通探测异常分开处理（需要重建动态腿）。
    private sealed class SiteTimeoutException : Exception
    {
        public SiteTimeoutException() : base("单站总超时（护栏 240s）") { }
    }
}
