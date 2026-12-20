// PreviewWindow.cs — v2 播放器：WebView2 原生 HTML5 <video>（Chromium 解码）
//   取代旧 WPF MediaElement 极简窗。保留单例、默认静音、关窗清理临时样本；
//   新增：原生可拖动进度条 / 播放暂停 / 音量滑块 / 静音、0.5×–2× 倍速、画质切换。
//   X 等直链候选直接在线播完整视频（WebView2 跟随系统代理）；浏览器播不了的源自动回退
//   到既有 ffmpeg 代理抽样方案，尽量不让任何站点失去预览能力。
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu.Preview;

public sealed record PreviewOption(string Label, string Url, bool IsLocalFile = false);

public sealed record PreviewRequest(
    string Title,
    IReadOnlyList<PreviewOption> Options,
    string? Referer,
    string? PosterUrl,
    MediaCandidate Candidate,
    bool AllowFallback);

public sealed class PreviewWindow : Window
{
    private static PreviewWindow? _instance;
    private readonly WebView2 _view = new();
    private Task? _initTask;
    private bool _disposed;
    private bool _coreConfigured;
    private bool _showingFallback;
    private int _requestSeq;
    private PreviewRequest? _currentRequest;
    private string? _currentReferer;
    private readonly List<string> _tempSamples = new();

    internal static PreviewWindow? InstanceForTest => _instance;
    internal bool CoreReady => _view.CoreWebView2 != null;

    /// 给直链视频/音频生成画质（或音量外的源）选项。X 的 Variants 已按最高档→低档排序；
    /// 没有 Variants 的普通站点只给当前选中的那一条，不把镜像误标成画质。
    public static IReadOnlyList<PreviewOption> BuildDirectOptions(MediaCandidate c)
    {
        var list = new List<PreviewOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (c.Variants is { Count: > 0 })
        {
            foreach (var v in c.Variants)
            {
                if (string.IsNullOrWhiteSpace(v.Url) || !seen.Add(v.Url)) continue;
                var label = v.Width > 0 && v.Height > 0 ? $"{v.Width}×{v.Height}" : QualityFamily.TierFromUrl(v.Url) ?? "原始画质";
                list.Add(new PreviewOption(label, v.Url));
            }
        }
        if (seen.Add(c.Url))
        {
            var label = c.Variants is { Count: > 0 } ? QualityFamily.TierFromUrl(c.Url) ?? "原始画质" : c.Tiers.FirstOrDefault() ?? "默认";
            list.Add(new PreviewOption(label, c.Url));
        }
        return list;
    }

    /// 可把原始直链交给 WebView2 的候选（MP4/H.264 等）。HLS 仍先由 ffmpeg 出兼容样本。
    public static bool CanStreamDirectly(MediaCandidate c) =>
        c.Kind is "Video" or "Audio" && c.Ext is not ("m3u8" or "mpd") && Uri.TryCreate(c.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    public static void ShowPreview(PreviewRequest request, bool forTest = false)
    {
        if (_instance == null) _instance = new PreviewWindow();
        var win = _instance;
        win._requestSeq++;
        win._currentRequest = request;
        win._showingFallback = false;
        win.Title = string.IsNullOrWhiteSpace(request.Title) ? "Rip 预览" : request.Title;
        if (forTest)
        {
            win.ShowInTaskbar = false;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -32000;
            win.Top = -32000;
        }
        else
        {
            win.ShowInTaskbar = true;
            win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (!win.IsVisible) win.Show(); else if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        if (!forTest) win.Activate();
        _ = win.LoadRequestAsync(request, win._requestSeq);
    }

    private PreviewWindow()
    {
        Width = 1000;
        Height = 660;
        MinWidth = 760;
        MinHeight = 480;
        Background = System.Windows.Media.Brushes.Black;
        _view.HorizontalAlignment = HorizontalAlignment.Stretch;
        _view.VerticalAlignment = VerticalAlignment.Stretch;
        Content = new System.Windows.Controls.Grid { Children = { _view } };
        _view.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess || _view.CoreWebView2 == null) return;
            ConfigureCore(_view.CoreWebView2);
        };
        Closed += (_, _) =>
        {
            _disposed = true;
            _requestSeq++;
            try { _view.Dispose(); } catch { }
            foreach (var f in _tempSamples.Distinct(StringComparer.OrdinalIgnoreCase))
                try { if (File.Exists(f)) File.Delete(f); } catch { }
            _tempSamples.Clear();
            if (ReferenceEquals(_instance, this)) _instance = null;
        };
    }

    private void ConfigureCore(CoreWebView2 core)
    {
        if (_coreConfigured) return;
        _coreConfigured = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) => OnWebMessage(e.WebMessageAsJson);
        core.WebResourceRequested += (_, args) =>
        {
            try
            {
                if (string.IsNullOrEmpty(_currentReferer) || !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var u)) return;
                if (u.Host.Equals("rip-preview.local", StringComparison.OrdinalIgnoreCase)) return;
                if (u.Scheme is "http" or "https") args.Request.Headers.SetHeader("Referer", _currentReferer);
            }
            catch { /* 单个请求头加不上不阻塞播放 */ }
        };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        try
        {
            Directory.CreateDirectory(AppPaths.TmpDir);
            // ffmpeg 兼容样本在 TmpDir；用专用虚拟域名喂给页面，不暴露本地 file:// 权限。
            core.SetVirtualHostNameToFolderMapping("rip-preview.local", AppPaths.TmpDir, CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex) { RdLog.Warn("preview", "虚拟样本域名配置失败: " + ex.Message); }
    }

    private async Task EnsureCoreAsync()
    {
        if (_view.CoreWebView2 != null) return;
        _initTask ??= InitCoreAsync();
        await _initTask;
    }

    private async Task InitCoreAsync()
    {
        var profile = Path.Combine(AppPaths.DataDir, "wv2player");
        Directory.CreateDirectory(profile);
        var env = await CoreWebView2Environment.CreateAsync(null, profile, null);
        if (_disposed) return;
        await _view.EnsureCoreWebView2Async(env);
    }

    private async Task LoadRequestAsync(PreviewRequest req, int seq)
    {
        try
        {
            _currentReferer = req.Referer;
            await EnsureCoreAsync();
            if (_disposed || seq != _requestSeq || _view.CoreWebView2 == null) return;
            // 首次请求就直接是本地样本（HLS 等）时同样登记；与 RunFallback 产生的样本一起关窗清理。
            foreach (var o in req.Options)
                if (o.IsLocalFile && File.Exists(o.Url)) _tempSamples.Add(o.Url);
            var opts = NormalizeOptions(req.Options);
            _view.CoreWebView2.NavigateToString(BuildHtml(req.Title, req.PosterUrl, opts));
            RdLog.Info("preview", $"播放器加载：{opts.Count} 个选项，首选 {opts[0].Label}");
        }
        catch (Exception ex) { RdLog.Error("preview", "播放器初始化失败: " + ex.Message); }
    }

    private static List<PreviewOption> NormalizeOptions(IReadOnlyList<PreviewOption> source) =>
        source.Select(o => o.IsLocalFile && File.Exists(o.Url)
            ? o with { Url = "https://rip-preview.local/" + Uri.EscapeDataString(Path.GetFileName(o.Url)) }
            : o).ToList();

    private static string BuildHtml(string title, string? poster, IReadOnlyList<PreviewOption> options)
    {
        var cfg = JsonSerializer.Serialize(new
        {
            title = string.IsNullOrWhiteSpace(title) ? "Rip 预览" : title,
            poster = poster ?? "",
            options = options.Select(o => new { label = o.Label, url = o.Url }).ToList(),
        });
        return PlayerHtml.Replace("__CONFIG__", cfg);
    }

    private void OnWebMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var t)) return;
            var type = t.GetString() ?? "";
            if (type == "error")
            {
                int code = root.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
                RdLog.Warn("preview", $"WebView2 播放出错 code={code} fallback={_showingFallback}");
                if (!_showingFallback && _currentRequest is { AllowFallback: true } req && req.Options.Count > 0)
                {
                    _showingFallback = true;
                    _ = RunFallbackAsync(req, _requestSeq);
                }
            }
            else if (type == "loadedmetadata")
            {
                double dur = root.TryGetProperty("duration", out var d) && d.TryGetDouble(out var dv) ? dv : 0;
                int w = root.TryGetProperty("width", out var ww) && ww.TryGetInt32(out var wi) ? wi : 0;
                int h = root.TryGetProperty("height", out var hh) && hh.TryGetInt32(out var hi) ? hi : 0;
                RdLog.Info("preview", $"播放器已就绪：时长 {dur:F2}s，{w}×{h}");
            }
            else if (type == "quality-changed" || type == "ratechange")
            {
                RdLog.Info("preview", "播放器控制：" + json);
            }
        }
        catch { /* 消息格式异常不影响播放 */ }
    }

    /// 远端视频在 Chromium 里放不了（编码/防盗链等）时，回退旧方案：ffmpeg 经系统代理抽样成本地 MP4。
    private async Task RunFallbackAsync(PreviewRequest req, int seq)
    {
        try
        {
            RdLog.Warn("preview", "在线播放失败，尝试 ffmpeg 代理兼容样本回退");
            var plan = await PreviewService.PrepareAsync(req.Candidate, req.Referer, CancellationToken.None);
            if (_disposed || seq != _requestSeq || _view.CoreWebView2 == null) return;
            if (!plan.Ok || string.IsNullOrEmpty(plan.Source))
            {
                await ShowErrorAsync("播放失败：" + (plan.Error ?? "没有可用播放源"));
                return;
            }
            bool local = plan.Kind is "direct-sample" or "hls-sample";
            if (local && !File.Exists(plan.Source))
            {
                await ShowErrorAsync("播放失败：兼容样本未生成");
                return;
            }
            if (local) _tempSamples.Add(plan.Source);
            var opts = NormalizeOptions(new[] { new PreviewOption(local ? "兼容样本" : "备用源", plan.Source, local) });
            _view.CoreWebView2.NavigateToString(BuildHtml(req.Title, req.PosterUrl, opts));
            RdLog.Info("preview", $"已切换兼容播放：{plan.Kind}");
        }
        catch (Exception ex)
        {
            RdLog.Warn("preview", "兼容回退异常: " + ex.Message);
            try { await ShowErrorAsync("播放失败：" + ex.Message); } catch { }
        }
    }

    private async Task ShowErrorAsync(string message)
    {
        try
        {
            if (_view.CoreWebView2 == null) return;
            await _view.CoreWebView2.ExecuteScriptAsync(
                $"window.__ripShowError && window.__ripShowError({JsonSerializer.Serialize(message)})");
        }
        catch { }
    }

    internal Task<string> EvaluateForTestAsync(string script)
    {
        if (_view.CoreWebView2 == null) throw new InvalidOperationException("WebView2 尚未就绪");
        return _view.CoreWebView2.ExecuteScriptAsync(script);
    }

    internal void CloseForTest()
    {
        try { Close(); } catch { }
    }

    private const string PlayerHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  html, body { margin:0; width:100%; height:100%; overflow:hidden; background:#080a0d; color:#e8edf3; font-family:"Segoe UI","Microsoft YaHei UI","Microsoft YaHei",sans-serif; }
  #app { width:100%; height:100%; display:flex; flex-direction:column; }
  header { flex:none; min-height:54px; display:flex; align-items:center; gap:14px; padding:8px 16px; background:#11161d; border-bottom:1px solid #222c38; }
  #title { flex:1 1 160px; min-width:60px; font-size:14px; font-weight:600; letter-spacing:.2px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
  .control { flex:none; display:flex; align-items:center; gap:7px; color:#93a4b6; font-size:12px; white-space:nowrap; }
  select, button { height:30px; padding:0 10px; color:#e8edf3; background:#1a222d; border:1px solid #303d4d; border-radius:7px; font:inherit; outline:none; }
  select { padding-right:24px; cursor:pointer; }
  button { cursor:pointer; min-width:74px; }
  select:hover, button:hover { border-color:#4c86c8; background:#202c3a; }
  select:focus-visible, button:focus-visible, input[type=range]:focus-visible { outline:2px solid #4b9eff; outline-offset:1px; }
  input[type=range] { width:84px; height:4px; accent-color:#4b9eff; cursor:pointer; }
  main { position:relative; flex:1; min-height:0; background:#000; }
  video { display:block; width:100%; height:100%; background:#000; object-fit:contain; outline:none; }
  #overlay { position:absolute; inset:0; display:flex; align-items:center; justify-content:center; padding:24px; text-align:center; font-size:14px; color:#dce7f3; background:rgba(0,0,0,.32); pointer-events:none; opacity:1; transition:opacity .18s ease; }
  #overlay.hidden { opacity:0; }
  @media (max-width:820px) { header { gap:8px; padding:8px 10px; } .control { gap:4px; } input[type=range] { width:64px; } }
</style>
</head>
<body>
<div id="app">
  <header>
    <div id="title"></div>
    <div class="control" id="qualityWrap"><span>画质</span><select id="quality" title="切换画质（保留播放位置与倍速）"></select></div>
    <div class="control"><span>倍速</span><select id="speed" title="播放速度">
      <option value="0.5">0.5×</option><option value="0.75">0.75×</option><option value="1" selected>1.0×</option>
      <option value="1.25">1.25×</option><option value="1.5">1.5×</option><option value="1.75">1.75×</option><option value="2">2.0×</option>
    </select></div>
    <div class="control"><input id="volume" type="range" min="0" max="100" value="100" aria-label="音量" title="音量"><button id="mute" type="button" title="切换静音 (M)">🔇 开声</button></div>
  </header>
  <main>
    <video id="video" controls playsinline preload="metadata"></video>
    <div id="overlay">正在加载播放器…</div>
  </main>
</div>
<script>
(() => {
  const cfg = __CONFIG__;
  const $ = id => document.getElementById(id);
  const video = $('video'), overlay = $('overlay'), quality = $('quality'), qualityWrap = $('qualityWrap');
  const speed = $('speed'), volume = $('volume'), mute = $('mute'), title = $('title');
  let selectedQuality = 0;
  title.textContent = cfg.title;
  try { document.title = cfg.title; } catch (e) {}
  const post = m => { try { window.chrome.webview.postMessage(m); } catch (e) {} };
  const status = (text, visible) => { overlay.textContent = text || ''; overlay.classList.toggle('hidden', !visible); };
  window.__ripShowError = msg => status(String(msg || '播放失败'), true);

  cfg.options.forEach((opt, i) => {
    const el = document.createElement('option');
    el.value = String(i); el.textContent = opt.label; quality.appendChild(el);
  });
  if (cfg.options.length < 2) qualityWrap.style.display = 'none';

  function refreshMute() {
    const silent = video.muted || video.volume === 0;
    mute.textContent = silent ? '🔇 开声' : '🔊 静音';
    if (document.activeElement !== volume) volume.value = String(Math.round(video.volume * 100));
  }
  function applyRate() {
    const r = parseFloat(speed.value) || 1;
    video.defaultPlaybackRate = r;
    video.playbackRate = r;
    try { video.preservesPitch = true; } catch (e) {}
  }

  video.poster = cfg.poster || '';
  video.muted = true;          // 默认静音自动播放；可在右侧滑块或原生控制条开声
  video.volume = 1;
  refreshMute();
  applyRate();

  video.addEventListener('loadedmetadata', () => {
    applyRate();
    post({ type:'loadedmetadata', duration:video.duration, width:video.videoWidth, height:video.videoHeight, quality:selectedQuality });
  });
  video.addEventListener('durationchange', () => post({ type:'durationchange', duration:video.duration }));
  video.addEventListener('playing', () => { status('', false); post({ type:'playing', currentTime:video.currentTime }); });
  video.addEventListener('canplay', () => { if (!video.paused) status('', false); });
  video.addEventListener('waiting', () => { if (video.currentTime > 0.05) status('缓冲中…', true); });
  video.addEventListener('seeking', () => { if (video.currentTime > 0.05) status('定位中…', true); });
  video.addEventListener('seeked', () => { status('', false); post({ type:'seeked', currentTime:video.currentTime }); });
  video.addEventListener('ratechange', () => post({ type:'ratechange', rate:video.playbackRate }));
  video.addEventListener('volumechange', refreshMute);
  video.addEventListener('error', () => {
    const err = video.error;
    status('当前源无法直接播放，正在尝试兼容方案…', true);
    post({ type:'error', code:err ? err.code : 0, message:err && err.message || '' });
  });

  speed.addEventListener('change', applyRate);
  mute.addEventListener('click', () => {
    if (video.muted || video.volume === 0) { if (video.volume === 0) video.volume = 1; video.muted = false; }
    else video.muted = true;
    refreshMute();
  });
  volume.addEventListener('input', () => {
    const v = Math.max(0, Math.min(1, Number(volume.value) / 100));
    video.volume = v; video.muted = v === 0; refreshMute();
  });
  quality.addEventListener('change', () => {
    const idx = Number(quality.value);
    if (!Number.isInteger(idx) || idx === selectedQuality || !cfg.options[idx]) return;
    const keepTime = video.currentTime || 0;
    const wasPlaying = !video.paused && !video.ended;
    selectedQuality = idx;
    status('正在切换画质…', true);
    const restore = () => {
      try { if (keepTime > 0 && isFinite(video.duration)) video.currentTime = Math.min(keepTime, Math.max(0, video.duration - 0.05)); } catch (e) {}
      applyRate();
      post({ type:'quality-changed', quality:idx, width:video.videoWidth, height:video.videoHeight, rate:video.playbackRate });
    };
    video.addEventListener('loadedmetadata', restore, { once:true });
    video.poster = idx === 0 ? (cfg.poster || '') : '';
    video.src = cfg.options[idx].url;
    video.load();
    if (wasPlaying) video.play().catch(() => {});
  });

  // 常用快捷键：空格播放/暂停、←/→ 退进 5 秒、↑/↓ 音量、M 静音（焦点在输入控件时不抢键）。
  document.addEventListener('keydown', e => {
    const tag = (document.activeElement && document.activeElement.tagName || '').toUpperCase();
    if (tag === 'SELECT' || tag === 'INPUT' || tag === 'BUTTON') return;
    if (e.code === 'Space') { e.preventDefault(); if (video.paused) video.play().catch(() => {}); else video.pause(); }
    else if (e.code === 'ArrowLeft') { e.preventDefault(); video.currentTime = Math.max(0, video.currentTime - 5); }
    else if (e.code === 'ArrowRight') { e.preventDefault(); if (isFinite(video.duration)) video.currentTime = Math.min(video.duration, video.currentTime + 5); }
    else if (e.code === 'ArrowUp') { e.preventDefault(); video.muted = false; video.volume = Math.min(1, video.volume + 0.05); }
    else if (e.code === 'ArrowDown') { e.preventDefault(); video.volume = Math.max(0, video.volume - 0.05); if (video.volume === 0) video.muted = true; }
    else if (e.key === 'm' || e.key === 'M') { mute.click(); }
  });

  window.__ripPlayer = {
    video, quality, speed, volume, mute,
    state: () => ({
      title: document.title, duration: video.duration, currentTime: video.currentTime, paused: video.paused, ended: video.ended,
      readyState: video.readyState, networkState: video.networkState, controls: video.controls, playbackRate: video.playbackRate,
      volume: video.volume, muted: video.muted, videoWidth: video.videoWidth, videoHeight: video.videoHeight,
      qualityCount: quality.options.length, selectedQuality: Number(quality.value), speedCount: speed.options.length,
      seekable: video.seekable.length ? video.seekable.end(0) : 0, error: video.error ? video.error.code : 0, overlay: overlay.textContent,
      overlayHidden: overlay.classList.contains('hidden')
    })
  };

  const first = cfg.options[0].url;
  video.src = first;
  video.load();
  video.play().catch(err => { status('点击视频的播放按钮开始播放', true); post({ type:'autoplay-blocked', name:err && err.name || '' }); });
})();
</script>
</body>
</html>
""";
}
