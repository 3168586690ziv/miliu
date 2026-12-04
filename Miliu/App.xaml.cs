// App.xaml.cs — 入口：`Miliu probe <url>...` = 无窗口批量探测 CLI；无参数 = 图形界面（M4 里程碑补齐）
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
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
        // 图形界面模式（M4 前占位）
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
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
