// DynamicProbe.cs — 动态渲染腿（移植自 WebProbe.m / RDHybridPageProbe.m 的 WebKit 腿语义）
//   WebView2 离屏渲染：导航 → 收集 DOM 媒体 + performance 资源 + 网络层全量 URL。
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Miliu.Infra;

namespace Miliu.Probe;

public sealed record DynamicResult(
    bool Ok, string? FinalUrl, List<string> MediaUrls, string? Error, int NavMs, string? Title = null,
    Dictionary<string, string>? Families = null, List<MediaCandidate>? XMedia = null,
    List<string>? PrimaryUrls = null, string? PrimaryPoster = null, int PrimaryWidth = 0, int PrimaryHeight = 0);

public sealed class DynamicProbe : IDisposable
{
    private const string CollectJs = """
        (() => {
          const out = { dom: [], perf: [], media: [], title: "", primary: [], poster: "", videoW: 0, videoH: 0 };
          const MEDIA = /\.(m3u8|mpd|mp4|webm|mkv|mov|m4v|flv|ts|mp3|m4a|aac|ogg|wav)([?#]|$)/i;
          const push = (u) => { if (u) out.dom.push(String(u)); };
          try { out.title = String(document.title || ""); } catch (e) {}
          let pid = 0;
          // 播放器身份：同一个 <video>/<audio> 元素及其全部 <source> 共享一个 family ID。
          // 这是 Mac 版 data-rd-player 的等价物——跨 CDN 的同一段视频（同文件名、不同域名）
          // 靠它才能认成同族；只看 URL 形态永远合不了。
          const familyOf = (el) => {
            let host = el;
            while (host && host.tagName && host.tagName.toLowerCase() !== 'video'
                   && host.tagName.toLowerCase() !== 'audio') {
              host = host.parentElement;
            }
            if (!host) host = el;
            if (!host.__rdPid) {
              host.__rdPid = 'p' + (++pid);
              try { host.setAttribute('data-rd-pid', host.__rdPid); } catch (e) {}
            }
            return host.__rdPid;
          };
          try {
            document.querySelectorAll('video,audio,source,a[href]').forEach(el => {
              const tag = el.tagName.toLowerCase();
              if (tag === 'a') {
                const h = el.getAttribute('href');
                if (h && MEDIA.test(h)) push(h);
                return;
              }
              const s = el.currentSrc || el.src || el.getAttribute('src');
              if (s && MEDIA.test(s)) {
                push(s);
                // 只在 media 里带 family（DOM 顺序收集保持原样，避免影响既有去重口径）
                out.media.push({ url: String(s), family: familyOf(el) });
              }
            });
          } catch (e) {}
          // 播放器库声明的画质源（videojs / jwplayer），与上面同一套 family
          try {
            document.querySelectorAll('video').forEach(v => {
              if (v.__rdPid) return;
              const s = v.currentSrc || v.src;
              if (s && MEDIA.test(s)) out.media.push({ url: String(s), family: familyOf(v) });
            });
          } catch (e) {}
          try {
            performance.getEntriesByType('resource').forEach(r => {
              const n = r.name || '';
              if (MEDIA.test(n) || /manifest|playlist|hls|dash|master/i.test(n)) out.perf.push(n);
            });
          } catch (e) {}
          // 页面自己的主播放器线索：优先看全局播放器配置变量（jable 等站内联 var hlsUrl），
          // 再看 id=player 的 <video>（取 poster / 直接 src）。广告 iframe 里的 blob 播放器不算主播放器。
          try {
            const addPrimary = (u) => {
              if (typeof u !== 'string') return;
              u = u.trim().replace(/\\\//g, '/');
              if (/^https?:\/\//i.test(u) && MEDIA.test(u) && !out.primary.includes(u)) out.primary.push(u);
            };
            for (const k of ['hlsUrl', 'hls_url', 'hlsSrc', 'hls_src', 'videoUrl', 'video_url', 'mainVideoUrl', 'main_video_url']) {
              try { addPrimary(window[k]); } catch (e) {}
            }
            if (out.primary.length === 0) {
              const re = /\b(?:hlsUrl|hls_url|hlsSrc|hls_src|videoUrl|video_url|mainVideoUrl|main_video_url)\b\s*=\s*['"](https?:\/\/[^'"]+\.(?:m3u8|mp4)(?:\?[^'"]*)?)['"]/ig;
              for (const s of document.scripts) {
                if (s.src) continue;
                const txt = s.textContent || ''; let m;
                while ((m = re.exec(txt))) addPrimary(m[1]);
              }
            }
            const vs = [...document.querySelectorAll('video')];
            const main = vs.find(v => v.id === 'player') || vs.find(v => {
              const r = v.getBoundingClientRect();
              return !/advert/i.test(v.title || '') && r.width >= 240 && r.height >= 135 && MEDIA.test(v.currentSrc || v.src || '');
            });
            if (main) {
              const p = main.poster || main.getAttribute('poster') || '';
              if (/^https?:\/\//i.test(p)) out.poster = p;
              out.videoW = Number(main.videoWidth) || 0;
              out.videoH = Number(main.videoHeight) || 0;
              addPrimary(main.currentSrc || main.src || '');
            }
          } catch (e) {}
          return out;
        })()
        """;

    private readonly Window _win;
    private readonly WebView2 _wv;
    private readonly string _profileDir;
    private bool _envReady;
    private bool _interactive;
    private bool _disposed;

    /// 交互式登录窗口被用户关闭（回到离屏探测）后触发；主窗口据此刷新 X 登录态提示。
    public event Action? InteractiveSessionEnded;
    public bool IsInteractive => _interactive;

    /// 供 cookie 导入等外部接线使用的 CoreWebView2（EnsureReady 之后有效）。
    public CoreWebView2? Core => _wv.CoreWebView2;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<string, byte> _netUrls = new();
    private readonly object _bodiesGate = new();
    private readonly List<string> _bodyHits = new();
    private readonly List<string> _wsHits = new();
    private volatile bool _wired;
    // X 登录态探测：当前目标推文 ID / 从 GraphQL JSON 精确提取到的目标媒体 / 已收到的 GraphQL JSON 响应数。
    private volatile string? _xFocalId;
    private readonly object _xFocalGate = new();
    private readonly List<MediaCandidate> _xFocalMedia = new();
    private int _xJsonResponses;
    private int _xHtmlResponses;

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
        _profileDir = Environment.GetEnvironmentVariable("MILIU_WV2_PROFILE") is { Length: > 0 } wvProfile
            ? wvProfile
            : Miliu.Infra.AppPaths.Wv2DataDir;
        _wv = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                // 并发批量探测时每个进程必须用独立 profile：WebView2 不允许多进程共享同一 UserDataFolder
                UserDataFolder = _profileDir,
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
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                // 探测时弹窗一律拒绝；用户主动登录时，把 OAuth 等弹窗导航收进同一可见窗口。
                if (_interactive && Uri.TryCreate(args.Uri, UriKind.Absolute, out var popup) &&
                    popup.Scheme is "https" or "http")
                    core.Navigate(popup.AbsoluteUri);
            };
            core.WebResourceRequested += (_, args) =>
            {
                try { _netUrls.TryAdd(args.Request.Uri, 0); } catch { }
                // 不拦截：让请求照常进行
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            // body-scan（Mac 版 RealBodyScanTests 语义）：接口响应体 JSON/文本里的媒体 URL
            core.WebResourceResponseReceived += async (_, args) =>
            {
                try
                {
                    var rUri = args.Request?.Uri ?? "";
                    var focalId = _xFocalId;
                    string? ct = args.Response?.Headers?.GetHeader("Content-Type");
                    if (string.IsNullOrEmpty(ct)) return;
                    var mime = ct.Split(';')[0].Trim().ToLowerInvariant();
                    if (!(mime.StartsWith("text/") || mime.Contains("json") || mime.Contains("xml"))) return;
                    var content = await args.Response!.GetContentAsync();
                    if (content == null) return;
                    await using var ms = new MemoryStream();
                    var buf = new byte[64 * 1024];
                    // X 的 ThreadedConversation/TweetDetail 响应带整页回复与推荐，给足 8MB；其他站点维持 2MB。
                    var maxBytes = focalId != null ? 8 * 1024 * 1024 : 2 * 1024 * 1024;
                    int total = 0, n;
                    while (total < maxBytes && (n = await content.ReadAsync(buf.AsMemory(0, buf.Length))) > 0)
                    {
                        ms.Write(buf, 0, n);
                        total += n;
                    }
                    var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                    if (total >= maxBytes) return;   // 超大响应体不扫（截断会产生假 URL）
                    if (focalId != null)
                    {
                        List<MediaCandidate> captured = new();
                        // 只信结构化数据：按目标推文 rest_id 精确取它自己的媒体，绝不扫整页正则。
                        if (rUri.Contains("/graphql", StringComparison.OrdinalIgnoreCase) ||
                            rUri.Contains("/i/api/", StringComparison.OrdinalIgnoreCase))
                        {
                            Interlocked.Increment(ref _xJsonResponses);
                            captured.AddRange(XGraphqlParser.ExtractFocalMedia(text, focalId));
                        }
                        else if (mime == "text/html")
                        {
                            Interlocked.Increment(ref _xHtmlResponses);
                            captured.AddRange(XGraphqlParser.ExtractFocalMediaFromHtml(text, focalId));
                        }
                        if (captured.Count > 0)
                        {
                            lock (_xFocalGate)
                            {
                                foreach (var c in captured)
                                    if (!_xFocalMedia.Any(old => old.Url == c.Url)) _xFocalMedia.Add(c);
                            }
                        }
                        return;   // X 登录态路径不再向通用正则投喂整页视频 URL
                    }
                    foreach (System.Text.RegularExpressions.Match m in
                        System.Text.RegularExpressions.Regex.Matches(text,
                            @"https?:\\?/\\?/[\w\-.~:/?#\[\]@!$&'()*+,;=%\\]+?\.(?:m3u8|mpd|mp4|m4s|webm|mkv|ts|mp3|m4a|aac)(?:\?[\w\-.~:/?#\[\]@!$&'()*+,;=%\\]*)?",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        var hit = m.Value.Replace("\\/", "/").Replace("\\u0026", "&");
                        lock (_bodiesGate) { if (_bodyHits.Count < 500) _bodyHits.Add(hit); }
                    }
                }
                catch { /* 单个响应失败不拖累整条链 */ }
            };
            // WebSocket 帧扫描（Mac 版 websocket-scan.sh 语义：CDP Network 域，文本帧内的媒体 URL）
            //   CallDevToolsProtocolMethodAsync 必须 UI 线程调用：异步方法捕获 WPF 上下文，不开 Task.Run
            _ = InitWebSocketScanAsync(core);
            _wired = true;
            _ready.TrySetResult(true);
        };
        // 登录窗口是复用离屏探测窗口显示的：用户点关闭只收起它，不销毁探测内核。
        _win.Closing += (_, e) =>
        {
            if (_disposed || !_interactive) return;
            e.Cancel = true;
            EndInteractive();
        };
    }

    private async Task InitWebSocketScanAsync(CoreWebView2 core)
    {
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            var receiver = core.GetDevToolsProtocolEventReceiver("Network.webSocketFrameReceived");
            receiver.DevToolsProtocolEventReceived += (_, args) =>
            {
                try
                {
                    var json = args.ParameterObjectAsJson ?? "";
                    if (json.Length > 512 * 1024) return;   // 超大帧不扫
                    foreach (System.Text.RegularExpressions.Match m in
                        System.Text.RegularExpressions.Regex.Matches(json,
                            @"(https?:\\?/\\?/[\w\-.~:/?#\[\]@!$&'()*+,;=%\\]+?\.(?:m3u8|mpd|mp4|m4s|webm|mkv|ts|mp3|m4a|aac)(?:\?[\w\-.~:/?#\[\]@!$&'()*+,;=%\\]*)?)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        var hit = m.Value.Replace("\\/", "/").Replace("\\u0026", "&");
                        lock (_bodiesGate) { if (_wsHits.Count < 300) _wsHits.Add(hit); }
                    }
                }
                catch { /* 单帧失败不拖累整条链 */ }
            };
            RdLog.Info("dyn", "WebSocket 帧扫描已启用");
        }
        catch (Exception ex) { RdLog.Warn("dyn", "WebSocket 扫描启用失败: " + ex.Message); }
    }

    /// 早鸟预取：扫一遍 DOM/perf/media，有带签名的视频链就立刻并行抽帧（尽力而为，异常不外抛）
    private async Task EarlyPrefetchAsync(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("MILIU_NO_PREFETCH") == "1") return;   // 取证/调参用
        try
        {
            string raw;
            try { raw = await _wv.CoreWebView2.ExecuteScriptAsync(CollectJs).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch { return; }
            var pick = ParseCollectUrls(raw)
                .Where(u => u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                .Where(u => ProbeService.LinkExpiryEpochPublic(u) > 0)   // 带签名的才值得抽（无签名静态链 403）
                .OrderBy(TierNumberOf)                                     // 档位低者快：缩略图只要一帧
                .FirstOrDefault();
            if (pick == null) return;
            RdLog.Info("dyn", $"早鸟预取 {pick}");
            _ = Miliu.Preview.ThumbnailService.PrefetchAsync(pick, _wv.CoreWebView2.Source, ct);
        }
        catch (Exception ex) { RdLog.Warn("dyn", "早鸟预取失败: " + ex.Message); }
    }

    /// 从采集脚本的 JSON 里取全部媒体 URL（dom + perf + media），早鸟预取用
    private static List<string> ParseCollectUrls(string raw)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(raw);
            foreach (var key in new[] { "dom", "perf" })
                if (doc.RootElement.TryGetProperty(key, out var arr))
                    foreach (var v in arr.EnumerateArray()) list.Add(v.GetString() ?? "");
            if (doc.RootElement.TryGetProperty("media", out var mediaArr))
                foreach (var m in mediaArr.EnumerateArray())
                    if (m.TryGetProperty("url", out var uu)) list.Add(uu.GetString() ?? "");
        }
        catch { /* 解析失败按空结果 */ }
        return list.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToList();
    }

    /// 档位数字（480p→480；无档位→排最后），只用于早鸟预取挑最快的链
    private static int TierNumberOf(string url)
    {
        var tier = QualityFamily.TierFromUrl(url);
        if (tier == null) return int.MaxValue;
        var digits = new string(tier.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : int.MaxValue;
    }

    public void Show() => _win.Show();

    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        _win.Show();
        if (!_envReady)
        {
            // 进程级代理（环境变量 MILIU_PROXY）：经自定义环境注入 --proxy-server，不改系统设置
            // 环境创建/内核就绪均限时：批量场景 ct=None 时无界等待 = 整个 worker 挂死
            var proxy = Environment.GetEnvironmentVariable("MILIU_PROXY");
            if (proxy is { Length: > 0 })
            {
                var env = await CoreWebView2Environment.CreateAsync(null, _profileDir,
                    new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--proxy-server=" + proxy })
                    .WaitAsync(TimeSpan.FromSeconds(90), ct);
                await _wv.EnsureCoreWebView2Async(env).WaitAsync(TimeSpan.FromSeconds(90), ct);
            }
            else
            {
                await _wv.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(90), ct);
            }
            _envReady = true;
        }
        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        RdLog.Info("dyn", "WebView2 ready, wired=" + _wired);
    }

    public async Task<DynamicResult> ProbeAsync(string url, CancellationToken ct, int navTimeoutSec = 50)
    {
        if (_interactive)
            return new DynamicResult(false, null, new List<string>(), "X 登录窗口正打开，请登录完成后关闭该窗口再探测", 0);
        await EnsureReadyAsync(ct);   // 幂等：确保 CoreWebView2 就绪
        _wv.CoreWebView2.IsMuted = true;   // 每个 URL 探测前再确认静音
        _netUrls.Clear();             // 每个 URL 独立收集，不跨站混入
        _xFocalId = XResolver.TryParse(url, out var xTarget) ? xTarget.Id : null;
        lock (_xFocalGate) _xFocalMedia.Clear();
        Interlocked.Exchange(ref _xJsonResponses, 0);
        Interlocked.Exchange(ref _xHtmlResponses, 0);
        var navCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var domTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        EventHandler<CoreWebView2NavigationCompletedEventArgs>? onDone = null;
        onDone = (_, e) =>
        {
            _wv.CoreWebView2.NavigationCompleted -= onDone;
            RdLog.Info("dyn", $"NavigationCompleted success={e.IsSuccess} ms={sw.ElapsedMilliseconds}");
            navTcs.TrySetResult(e.IsSuccess);
        };
        _wv.CoreWebView2.NavigationCompleted += onDone;
        EventHandler<CoreWebView2DOMContentLoadedEventArgs>? onDom = null;
        onDom = (_, _) =>
        {
            _wv.CoreWebView2.DOMContentLoaded -= onDom;
            RdLog.Info("dyn", $"DOMContentLoaded ms={sw.ElapsedMilliseconds}");
            domTcs.TrySetResult(true);
        };
        _wv.CoreWebView2.DOMContentLoaded += onDom;

        _wv.CoreWebView2.Navigate(url);
        try
        {
            // 快路径：DOMContentLoaded 先到就不等完整 load——广告/统计请求把 load 拖到 10–25s
            // （实测 hanime2 每页），而媒体清单在 DOMContentLoaded 后 3s 窗口期内大多已注入。
            await Task.WhenAny(navTcs.Task, domTcs.Task).WaitAsync(TimeSpan.FromSeconds(navTimeoutSec), navCts.Token);
        }
        catch (TimeoutException)
        {
            _wv.CoreWebView2.NavigationCompleted -= onDone;
            _wv.CoreWebView2.DOMContentLoaded -= onDom;
            _xFocalId = null;
            return new DynamicResult(false, null, new List<string>(), "导航超时（" + navTimeoutSec + "s）", (int)sw.ElapsedMilliseconds);
        }

        // ── 早鸟预取（与窗口期并行，不占探测时间）──
        // 首个事件一到就先扫一遍媒体链：若已有带签名的视频链，立刻并行抽帧。
        // 比「等完窗口期再预取」多出整个窗口期的重叠时间（实测约 1.5s），直接压「点探测→封面出现」。
        // 纯尽力而为：扫不到就照常走窗口期，不影响探测结果。
        var earlyTask = EarlyPrefetchAsync(ct);

        // 等待窗口期：媒体清单常在导航完成后异步出现。默认 1.5s——
        // 实测同批 12 页多轮对照：发现数在 15–19 间抖动（409202/409204 两页本身 1–3 抖动），
        // 与窗口期 1.5s/2.0s/2.5s/3.0s 无可靠关联；而 1.5s 把「点探测→封面出现」从 7.7s 压到 5.4s。
        // 零媒体时仍有兜底（等完整 load 再收一次）。可用 MILIU_DYN_SETTLE_MS 覆盖。
        var settleMs = 1500;
        if (int.TryParse(Environment.GetEnvironmentVariable("MILIU_DYN_SETTLE_MS"), out var ms) && ms >= 0) settleMs = ms;
        await Task.Delay(settleMs, CancellationToken.None);

        var finalUrl = _wv.CoreWebView2.Source;
        var media = new List<string>();
        string? title = null;
        var primaryUrls = new List<string>();
        string? primaryPoster = null;
        int primaryWidth = 0, primaryHeight = 0;
        // 播放器身份表：url → family（跨 CDN 的同一段视频靠它认出同族）
        var families = new Dictionary<string, string>(StringComparer.Ordinal);

        // 采集一遍（DOM 媒体 + performance 资源 + 网络层 URL + body-scan + WebSocket 帧）；可多次调用累积
        async Task CollectOnceAsync()
        {
            try
            {
                // 渲染器卡死时 ExecuteScriptAsync 永不返回（实测 binancezh.info：导航 1ms 失败后整体挂起 >12 分钟；
                // 实测 hanime2 409582 渲染器无响应时白等满 15s）——限时 4s：已有静态腿 + 网络层 URL，
                // 不值得为挂死的渲染器多等，超时按空结果继续。
                string raw;
                try { raw = await _wv.CoreWebView2.ExecuteScriptAsync(CollectJs).WaitAsync(TimeSpan.FromSeconds(4)); }
                catch (TimeoutException) { RdLog.Warn("dyn", "ExecuteScript 超时 4s（渲染器无响应），按空结果继续"); raw = "{}"; }
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("dom", out var dom))
                    foreach (var v in dom.EnumerateArray()) media.Add(v.GetString() ?? "");
                // 播放器身份表：url → family（跨 CDN 的同一段视频靠它认出同族）
                if (doc.RootElement.TryGetProperty("media", out var mediaArr))
                {
                    foreach (var m in mediaArr.EnumerateArray())
                    {
                        var u = m.TryGetProperty("url", out var uu) ? uu.GetString() : null;
                        var f = m.TryGetProperty("family", out var ff) ? ff.GetString() : null;
                        if (!string.IsNullOrEmpty(u) && !string.IsNullOrEmpty(f)) families[u] = f;
                    }
                }
                if (doc.RootElement.TryGetProperty("perf", out var perf))
                    foreach (var v in perf.EnumerateArray()) media.Add(v.GetString() ?? "");
                if (doc.RootElement.TryGetProperty("title", out var t))
                {
                    var tt = t.GetString();
                    if (!string.IsNullOrWhiteSpace(tt))
                    {
                        tt = tt.Replace("&nbsp;", " ").Trim();
                        if (tt.Length > 300) tt = tt[..300];
                        title ??= tt;
                    }
                }
                if (doc.RootElement.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.Array)
                    foreach (var v in primary.EnumerateArray())
                    {
                        var u = v.GetString();
                        if (!string.IsNullOrWhiteSpace(u) && !primaryUrls.Contains(u, StringComparer.Ordinal)) primaryUrls.Add(u);
                    }
                if (doc.RootElement.TryGetProperty("poster", out var poster))
                {
                    var pp = poster.GetString();
                    if (!string.IsNullOrWhiteSpace(pp)) primaryPoster ??= pp;
                }
                if (primaryWidth <= 0 && doc.RootElement.TryGetProperty("videoW", out var vw) && vw.TryGetInt32(out var ww) && ww > 0) primaryWidth = ww;
                if (primaryHeight <= 0 && doc.RootElement.TryGetProperty("videoH", out var vh) && vh.TryGetInt32(out var hh) && hh > 0) primaryHeight = hh;
            }
            catch (Exception ex)
            {
                RdLog.Warn("dyn", "ExecuteScript 失败: " + ex.Message);
            }
            foreach (var u in _netUrls) media.Add(u.Key);
            lock (_bodiesGate)
            {
                media.AddRange(_bodyHits);   // body-scan：接口响应体 JSON/文本里发现的媒体 URL
                _bodyHits.Clear();
                media.AddRange(_wsHits);     // WebSocket 帧：文本/JSON 帧内的媒体 URL
                _wsHits.Clear();
            }
        }

        await CollectOnceAsync();

        // X/Twitter 登录后的推文详情由页面脚本异步请求 GraphQL 后才带出视频地址。
        // 未登录旧逻辑常在导航完成 1.5s 就收工；这里对 X 多观察最多 6s，直到目标推文的结构化媒体出现。
        if (IsXHost(url) || IsXHost(finalUrl))
        {
            bool FocalFound() { lock (_xFocalGate) return _xFocalMedia.Count > 0; }
            for (int i = 0; i < 12 && !FocalFound() && !ct.IsCancellationRequested; i++)
                await Task.Delay(500, CancellationToken.None);
            if (FocalFound())
            {
                await Task.Delay(200, CancellationToken.None);   // 让同一目标推文的其余媒体落齐
                await CollectOnceAsync();
                RdLog.Info("dyn", "X 登录态会话已结构化命中目标推文媒体");
            }
            else RdLog.Warn("dyn", $"X 页面观察窗口内未命中目标推文（GraphQL JSON {Volatile.Read(ref _xJsonResponses)} 个 / HTML {Volatile.Read(ref _xHtmlResponses)} 个）");
        }

        // 兜底 1：完整 load 还没到 → 再等 1.2s 并补收一次（晚到的网络层 URL 不丢）。
        // 实测那些 load 要 4s 的页，原先白等 2.5s 把探测拖到 4.6s；收紧后约 3.3s。
        if (!navTcs.Task.IsCompleted)
        {
            try { await navTcs.Task.WaitAsync(TimeSpan.FromSeconds(1.2), navCts.Token); } catch { }
            await Task.Delay(300, CancellationToken.None);
            await CollectOnceAsync();
        }
        // 兜底 2：仍零媒体 → 完整等 load 再等 3s 重收（旧语义，保证快路径不丢发现）
        if (media.Count == 0 && !navTcs.Task.IsCompleted)
        {
            try { await navTcs.Task.WaitAsync(TimeSpan.FromSeconds(navTimeoutSec), navCts.Token); } catch { }
            await Task.Delay(3000, CancellationToken.None);
            await CollectOnceAsync();
        }
        _wv.CoreWebView2.DOMContentLoaded -= onDom;
        _wv.CoreWebView2.NavigationCompleted -= onDone;

        List<MediaCandidate>? xMedia = null;
        if (_xFocalId != null)
        {
            lock (_xFocalGate) xMedia = _xFocalMedia.Select(CloneCaptured).ToList();
            RdLog.Info("dyn", $"X 结构捕获：GraphQL JSON 响应 {Volatile.Read(ref _xJsonResponses)} 个 / HTML {Volatile.Read(ref _xHtmlResponses)} 个，目标推文媒体 {xMedia.Count} 条");
            _xFocalId = null;
        }
        // 拿到媒体即算成功：load 迟迟不完成时旧逻辑会 50s 超时判失败，白丢已到手的清单
        bool ok = navTcs.Task.IsCompletedSuccessfully ? navTcs.Task.Result : media.Count > 0 || (xMedia?.Count ?? 0) > 0;
        if (primaryUrls.Count > 0 || !string.IsNullOrEmpty(primaryPoster))
            RdLog.Info("dyn", $"主播放器线索：{primaryUrls.Count} 个媒体地址，封面={(string.IsNullOrEmpty(primaryPoster) ? "无" : "有")}");
        return new DynamicResult(ok, finalUrl, media.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).ToList(), null, (int)sw.ElapsedMilliseconds, title, families, xMedia, primaryUrls, primaryPoster, primaryWidth, primaryHeight);
    }

    private static MediaCandidate CloneCaptured(MediaCandidate c) => new()
    {
        Url = c.Url, Kind = c.Kind, Ext = c.Ext, Source = c.Source, Tiers = c.Tiers.ToList(), Variants = c.Variants,
        Encrypted = c.Encrypted, Drm = c.Drm, Title = c.Title, ThumbnailUrl = c.ThumbnailUrl,
        PlayerFamily = c.PlayerFamily, FamilyUrls = c.FamilyUrls?.ToList(),
    };

    private static bool IsXHost(string? url)
    {
        try
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            var h = u.Host.ToLowerInvariant();
            return h is "x.com" or "twitter.com" || h.EndsWith(".x.com") || h.EndsWith(".twitter.com");
        }
        catch { return false; }
    }

    /// 打开可见的 X 登录窗口（复用同一个 WebView2 profile，登录 cookie 自动留给后续探测使用）。
    /// 只导航到 X 官方登录页；不读取、不记录、不向第三方发送账号或密码。
    public async Task OpenXLoginAsync(string loginUrl = "https://x.com/login", CancellationToken ct = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DynamicProbe));
        await EnsureReadyAsync(ct);
        _interactive = true;
        var wa = SystemParameters.WorkArea;
        _win.WindowState = WindowState.Normal;
        _win.Title = "X 登录 · Rip（登录完成后直接关闭本窗口）";
        _win.ShowInTaskbar = true;
        _win.ShowActivated = true;
        _win.Topmost = true;
        _win.Width = Math.Min(1180, Math.Max(820, wa.Width - 120));
        _win.Height = Math.Min(840, Math.Max(620, wa.Height - 120));
        _win.Left = wa.Left + Math.Max(0, (wa.Width - _win.Width) / 2);
        _win.Top = wa.Top + Math.Max(0, (wa.Height - _win.Height) / 2);
        _win.Show();
        _win.Activate();
        _wv.Focus();
        _wv.CoreWebView2.Navigate(loginUrl);
        RdLog.Info("xauth", "已打开 X 登录窗口（使用 Rip 自己的持久 WebView2 profile）");
    }

    private void EndInteractive()
    {
        _interactive = false;
        try
        {
            _win.Topmost = false;
            _win.Hide();
            _win.ShowInTaskbar = false;
            _win.ShowActivated = false;
            _win.Title = "Miliu probe";
            _win.WindowState = WindowState.Normal;
            _win.Width = 1280;
            _win.Height = 800;
            _win.Left = -32000;
            _win.Top = -32000;
            RdLog.Info("xauth", "X 登录窗口已关闭，回到离屏探测");
        }
        catch (Exception ex) { RdLog.Warn("xauth", "收起登录窗口异常: " + ex.Message); }
        try { InteractiveSessionEnded?.Invoke(); } catch { }
    }

    /// 登录态判据：WebView2 profile 的 x.com 域存在非空 auth_token（HttpOnly 可读到存在性）。
    /// 只记布尔结果，不写 cookie 名称之外的值，不输出 token。是否真正有效仍以实际访问 X 为准。
    public async Task<bool> HasXSessionAsync(CancellationToken ct = default)
    {
        try
        {
            await EnsureReadyAsync(ct);
            if (_wv.CoreWebView2 == null) return false;
            foreach (var origin in new[] { "https://x.com", "https://twitter.com" })
            {
                var cookies = await _wv.CoreWebView2.CookieManager.GetCookiesAsync(origin)
                    .WaitAsync(TimeSpan.FromSeconds(10), ct);
                if (cookies.Any(c => string.Equals(c.Name, "auth_token", StringComparison.Ordinal) &&
                                     !string.IsNullOrWhiteSpace(c.Value)))
                {
                    RdLog.Info("xauth", "检测到 X 登录态（auth_token 存在，值不记录）");
                    return true;
                }
            }
            RdLog.Info("xauth", "未检测到 X 登录态");
            return false;
        }
        catch (Exception ex)
        {
            RdLog.Warn("xauth", "读取 X 登录态失败: " + ex.Message);
            return false;
        }
    }

    /// 仅清除 x.com / twitter.com 的 cookie，不影响 profile 中其他站点。
    public async Task ClearXSessionAsync(CancellationToken ct = default)
    {
        await EnsureReadyAsync(ct);
        if (_wv.CoreWebView2 == null) return;
        int n = 0;
        foreach (var origin in new[] { "https://x.com", "https://twitter.com" })
        {
            try
            {
                var cookies = await _wv.CoreWebView2.CookieManager.GetCookiesAsync(origin)
                    .WaitAsync(TimeSpan.FromSeconds(10), ct);
                foreach (var c in cookies)
                {
                    var d = c.Domain.TrimStart('.').ToLowerInvariant();
                    if (d != "x.com" && !d.EndsWith(".x.com") && d != "twitter.com" && !d.EndsWith(".twitter.com")) continue;
                    _wv.CoreWebView2.CookieManager.DeleteCookiesWithDomainAndPath(c.Name, c.Domain, c.Path);
                    n++;
                }
            }
            catch (Exception ex) { RdLog.Warn("xauth", "清除 cookie 失败: " + ex.Message); }
        }
        RdLog.Info("xauth", $"已清除 X/Twitter cookie（{n} 条，仅本站域名）");
    }

    public void Dispose()
    {
        _disposed = true;
        _interactive = false;
        try { _wv?.Dispose(); } catch { }
        try { _win.Close(); } catch { }
    }
}
