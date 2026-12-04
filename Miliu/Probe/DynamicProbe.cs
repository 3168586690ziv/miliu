// DynamicProbe.cs — 动态渲染腿（移植自 WebProbe.m / RDHybridPageProbe.m 的 WebKit 腿语义）
//   WebView2 离屏渲染：导航 → 收集 DOM 媒体 + performance 资源 + 网络层全量 URL。
using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Miliu.Infra;

namespace Miliu.Probe;

public sealed record DynamicResult(
    bool Ok, string? FinalUrl, List<string> MediaUrls, string? Error, int NavMs);

public sealed class DynamicProbe : IDisposable
{
    private const string CollectJs = """
        (() => {
          const out = { dom: [], perf: [] };
          const MEDIA = /\.(m3u8|mpd|mp4|webm|mkv|mov|m4v|flv|ts|mp3|m4a|aac|ogg|wav)([?#]|$)/i;
          const push = (u) => { if (u) out.dom.push(String(u)); };
          try {
            document.querySelectorAll('video,audio,source,a[href]').forEach(el => {
              const tag = el.tagName.toLowerCase();
              if (tag === 'a') {
                const h = el.getAttribute('href');
                if (h && MEDIA.test(h)) push(h);
              } else {
                const s = el.currentSrc || el.src || el.getAttribute('src');
                if (s && MEDIA.test(s)) push(s);
              }
            });
          } catch (e) {}
          try {
            performance.getEntriesByType('resource').forEach(r => {
              const n = r.name || '';
              if (MEDIA.test(n) || /manifest|playlist|hls|dash|master/i.test(n)) out.perf.push(n);
            });
          } catch (e) {}
          return out;
        })()
        """;

    private readonly Window _win;
    private readonly WebView2 _wv;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<string, byte> _netUrls = new();
    private volatile bool _wired;

    public DynamicProbe()
    {
        _win = new Window
        {
            Title = "Miliu probe",
            Width = 1280,
            Height = 800,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
        };
        _wv = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = @"D:\Projects\miliu-windows\build\wv2data",
            },
        };
        _win.Content = new Grid { Children = { _wv } };
        _wv.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess) { _ready.TrySetException(e.InitializationException ?? new Exception("WebView2 init failed")); return; }
            var core = _wv.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.IsMuted = true;                       // 探测全程静音（用户音响不再出声）
            core.Settings.AreHostObjectsAllowed = false;
            core.NewWindowRequested += (_, args) => { args.Handled = true; };   // 弹窗一律拒绝
            core.WebResourceRequested += (_, args) =>
            {
                try { _netUrls.TryAdd(args.Request.Uri, 0); } catch { }
                // 不拦截：让请求照常进行
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            _wired = true;
            _ready.TrySetResult(true);
        };
    }

    public void Show() => _win.Show();

    private async Task EnsureReadyAsync(CancellationToken ct)
    {
        _win.Show();
        await _wv.EnsureCoreWebView2Async();
        await _ready.Task.WaitAsync(ct);
        RdLog.Info("dyn", "WebView2 ready, wired=" + _wired);
    }

    public async Task<DynamicResult> ProbeAsync(string url, CancellationToken ct)
    {
        await EnsureReadyAsync(ct);   // 幂等：确保 CoreWebView2 就绪
        _wv.CoreWebView2.IsMuted = true;   // 每个 URL 探测前再确认静音
        _netUrls.Clear();             // 每个 URL 独立收集，不跨站混入
        var navCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        EventHandler<CoreWebView2NavigationCompletedEventArgs>? onDone = null;
        onDone = (_, e) =>
        {
            _wv.CoreWebView2.NavigationCompleted -= onDone;
            RdLog.Info("dyn", $"NavigationCompleted success={e.IsSuccess} ms={sw.ElapsedMilliseconds}");
            navTcs.TrySetResult(e.IsSuccess);
        };
        _wv.CoreWebView2.NavigationCompleted += onDone;

        _wv.CoreWebView2.Navigate(url);
        bool ok;
        try
        {
            ok = await navTcs.Task.WaitAsync(TimeSpan.FromSeconds(50), navCts.Token);
        }
        catch (TimeoutException)
        {
            _wv.CoreWebView2.NavigationCompleted -= onDone;
            return new DynamicResult(false, null, new List<string>(), "导航超时（50s）", (int)sw.ElapsedMilliseconds);
        }

        // 等待窗口期：媒体清单常在导航完成后异步出现
        await Task.Delay(3000, CancellationToken.None);

        var finalUrl = _wv.CoreWebView2.Source;
        var media = new List<string>();
        try
        {
            var raw = await _wv.CoreWebView2.ExecuteScriptAsync(CollectJs);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("dom", out var dom))
                foreach (var v in dom.EnumerateArray()) media.Add(v.GetString() ?? "");
            if (doc.RootElement.TryGetProperty("perf", out var perf))
                foreach (var v in perf.EnumerateArray()) media.Add(v.GetString() ?? "");
        }
        catch (Exception ex)
        {
            RdLog.Warn("dyn", "ExecuteScript 失败: " + ex.Message);
        }
        foreach (var u in _netUrls) media.Add(u.Key);

        return new DynamicResult(ok, finalUrl, media.Where(s => !string.IsNullOrEmpty(s)).ToList(), null, (int)sw.ElapsedMilliseconds);
    }

    public void Dispose()
    {
        try { _wv?.Dispose(); } catch { }
        try { _win.Close(); } catch { }
    }
}
