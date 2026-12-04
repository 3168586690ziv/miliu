// App.xaml.cs — 入口：`Miliu probe <url>...` = 无窗口批量探测 CLI；无参数 = 图形界面（M4 里程碑补齐）
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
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
        // 图形界面模式（M4 前占位）
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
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
            var dest = @"D:\Projects\miliu-windows\downloads";
            Directory.CreateDirectory(dest);
            var wal = new QueueWal(@"D:\Projects\miliu-windows\build\state\queue.wal");
            var recovered = wal.RecoveredItems();
            if (recovered.Count > 0)
                RdLog.Warn("cli", $"WAL 恢复：{recovered.Count} 个历史中断任务（本轮继续，恢复执行列入后续轮次）");
            var summary = new StringBuilder();
            summary.AppendLine($"# 觅流 Windows 版下载实测 — {DateTime.Now:yyyyMMdd-HHmmss}");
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
                // 候选逐个重试：403/伪媒体/传输失败即换下一个（Mac 版 DownloadLinkRefresher 语义）
                DownloadOutcome outcome = new(false, 0, "", "未尝试");
                MediaCandidate pick = ranked[0];
                var jobId = Guid.NewGuid().ToString("N")[..12];
                wal.AppendEnqueued(new Dictionary<string, object?>
                {
                    ["id"] = jobId,
                    ["url"] = url,
                    ["quality"] = ranked[0].Tiers.Count > 0 ? ranked[0].Tiers.Max() : "",
                }, urls.IndexOf(url) < 0 ? 0 : urls.IndexOf(url));
                wal.AppendStarted(jobId);
                foreach (var cand in ranked)
                {
                    pick = cand;
                    var name = Downloader.FileNameFrom(pick.Url,
                        string.IsNullOrEmpty(r.Title) ? null : r.Title + PickExt(pick));
                    RdLog.Info("cli", $"尝试候选 {pick.Kind}/{pick.Ext} [{string.Join(",", pick.Tiers)}] expiry={ProbeService.LinkExpiryEpoch(pick.Url)} {pick.Url}");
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
            summary.AppendLine($"# 觅流 Windows 版探测实测 — {ts}");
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
}
