// MainWindow.xaml.cs — 主窗口：探测页（左列表+状态栏/右详情）· 下载页 · 设置页 · 顶栏网址行（仅探测页）· 右上角版本号
//   版本号链路对齐 AGENTS.md：v<行数>.<fixRound>，构建期生成，顶栏右上角小字浅灰不可交互。
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Miliu.Download;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu;

public sealed record DownloadRow(string UrlShort, string State, string SizeText, string Backend, string Path)
{
    public string Key { get; init; } = Guid.NewGuid().ToString("N");
    public double Progress { get; init; }             // 0-100，驱动进度条
    public string ProgressText { get; init; } = "0%"; // 进度条右侧的百分比文字（一律显示，0% 也显示）
    public string RateText { get; init; } = "—";       // 实时下载速率（如 12.3 MB/s）
}

/// 下载速率采样：按字节增量/时间增量做平滑，避免 20 路并发或 HLS 四路分片的瞬时抖动。
internal sealed class RateMeter
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private long _lastBytes;
    private TimeSpan _lastAt = TimeSpan.Zero;
    private double _rate;

    public double Sample(long bytes)
    {
        var now = _sw.Elapsed;
        var dt = (now - _lastAt).TotalSeconds;
        if ((_lastAt == TimeSpan.Zero || dt >= 0.2) && dt > 0)
        {
            var inst = Math.Max(0, bytes - _lastBytes) / dt;
            _rate = _rate <= 0 ? inst : _rate * 0.65 + inst * 0.35;
            _lastBytes = bytes;
            _lastAt = now;
        }
        if (_rate <= 0 && now.TotalSeconds > 0) _rate = Math.Max(0, bytes) / now.TotalSeconds;
        return _rate;
    }
}

public sealed partial class MainWindow : Window
{
    private DynamicProbe? _dyn;
    private ProbeService? _svc;
    private ProbeResult? _lastProbe;
    private MediaCandidate? _selected;
    private int _thumbSeq;   // 缩略图加载序号：过期请求的进度回调不再动 UI
    private readonly ObservableCollection<DownloadRow> _downloadRows = new();
    private Prefs _prefs = Prefs.Load();
    private Task? _warmTask;
    private bool _resumeStarted;
    private const int MaxResumeAttempts = 3;

    public MainWindow()
    {
        InitializeComponent();
        DownloadList.ItemsSource = _downloadRows;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        VersionInfo.Load();
        VersionText.Text = VersionInfo.Display;
        // 程序化设 UI 期间抑制 PrefChanged/FilterChanged 回存：不抑制的话，
        // 「先设位置（此时性能下拉还是 XAML 默认 1）→ 后设性能」的顺序会把存档里的
        // 性能档/两个过滤开关全部反向覆盖（实测：VideoOnly=true 重启后必变 false）
        _loadingPrefs = true;
        try
        {
            // 旧的「只显示视频 / 清单」与「只显示图片」同时勾选会互相抵消成空列表，恢复为显示全部。
            if (_prefs.VideoOnly && _prefs.ImageOnly)
            {
                _prefs = _prefs with { VideoOnly = false, ImageOnly = false };
                _prefs.Save();
                RdLog.Info("prefs", "内容过滤两项旧存档同时打开，已恢复为显示全部");
            }
            PrefDownloadDir.Text = _prefs.DownloadDir;
            PrefPerf.SelectedIndex = _prefs.PerformanceStandard ? 1 : 0;
            PrefVideoOnly.IsChecked = _prefs.VideoOnly;
            PrefImageOnly.IsChecked = _prefs.ImageOnly;
        }
        finally { _loadingPrefs = false; }
        ApplyFilter();
        StartProgressWave();
        _warmTask = WarmUpProbe();
        _ = ResumePendingDownloadsAsync();
    }

    /// 预热动态腿：窗口加载完就把 WebView2 环境建起来（离屏、全程静音）。
    /// 实测首屏冷启动要 8.7–18.9s（环境创建 + 首次导航），预热后用户点「探测」时环境已就绪。
    /// 尽力而为：失败不影响探测（探测路径仍会按需创建）。
    private async Task WarmUpProbe()
    {
        try
        {
            if (_dyn != null) return;
            _dyn = new DynamicProbe();
            _dyn.InteractiveSessionEnded -= OnXInteractiveSessionEnded;
            _dyn.InteractiveSessionEnded += OnXInteractiveSessionEnded;
            _dyn.Show();
            await _dyn.EnsureReadyAsync(CancellationToken.None);
            await RefreshXSessionStatusAsync();
        }
        catch (Exception ex)
        {
            RdLog.Warn("dyn", "预热失败（探测时按需重建）: " + ex.Message);
            if (XLoginStatus != null) XLoginStatus.Text = "登录态检查失败（详见日志）";
        }
    }

    /// 设置页的 X 登录态提示：只看 Rip 自己的 WebView2 profile 是否存在 auth_token，不显示任何 cookie 值。
    private async Task RefreshXSessionStatusAsync()
    {
        bool has = false;
        try { if (_dyn != null) has = await _dyn.HasXSessionAsync(CancellationToken.None); }
        catch (Exception ex) { RdLog.Warn("xauth", "刷新登录态提示失败: " + ex.Message); }
        if (XLoginStatus != null)
            XLoginStatus.Text = has ? "已检测到 X 登录态" : "未检测到登录态（公共内容仍可解析）";
        if (XLoginStatus != null)
            XLoginStatus.ToolTip = has
                ? "Rip 内置浏览器保存了 X 登录态。公开推文优先走公开解析；公开解析拿不到时再用登录态访问 X。"
                : "匿名也能解析公开推文；要探测仅登录可见的推文，请点「登录 X…」在 Rip 内置窗口登录一次。";
    }

    private void OnXInteractiveSessionEnded() => _ = RefreshXSessionStatusAsync();

    private async void OnXLogin(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_dyn == null)
            {
                _dyn = new DynamicProbe();
                _dyn.InteractiveSessionEnded -= OnXInteractiveSessionEnded;
                _dyn.InteractiveSessionEnded += OnXInteractiveSessionEnded;
                _dyn.Show();
                await Task.Delay(200);
            }
            XLoginStatus.Text = "登录窗口已打开，登录后请关闭该窗口";
            await _dyn.OpenXLoginAsync();
        }
        catch (Exception ex)
        {
            XLoginStatus.Text = "登录窗口打开失败（详见日志）";
            RdLog.Error("xauth", "打开 X 登录窗口失败: " + ex.Message);
        }
    }

    private async void OnXLogout(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_dyn == null) return;
            await _dyn.ClearXSessionAsync();
            XLoginStatus.Text = "未检测到登录态（公共内容仍可解析）";
            XLoginStatus.ToolTip = "已清除 Rip 内置浏览器里的 X/Twitter 登录 cookie，其他站点不受影响。";
        }
        catch (Exception ex) { RdLog.Warn("xauth", "清除 X 登录态失败: " + ex.Message); }
    }

    /// 内容过滤（对齐 Mac 版语义）：只显示视频 = 排除图片；只显示图片 = 只保留图片；同开 = 空。
    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        if (PrefVideoOnly == null || PrefImageOnly == null) return;
        _prefs = _prefs with { VideoOnly = PrefVideoOnly.IsChecked == true, ImageOnly = PrefImageOnly.IsChecked == true };
        _prefs.Save();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_lastProbe == null) return;
        IEnumerable<MediaCandidate> q = _lastProbe.Candidates;
        if (_prefs.VideoOnly) q = q.Where(c => c.Kind != "Image");
        if (_prefs.ImageOnly) q = q.Where(c => c.Kind == "Image");
        CandidateList.ItemsSource = q.ToList();
    }

    /// 测试钩子：注入探测结果（不改真实探测状态，仅 uigeomtest 用）。
    internal void SetProbeForTest(ProbeResult? r) => _lastProbe = r;

    /// 测试钩子：取当前列表实际显示的候选（用于校验内容过滤器）。
    internal List<MediaCandidate> VisibleCandidatesForTest() =>
        (CandidateList.ItemsSource as IEnumerable<MediaCandidate>)?.ToList() ?? new List<MediaCandidate>();

    /// 测试钩子：读/写上次探测结果。
    internal ProbeResult? LastProbeForTest => _lastProbe;

    /// 进度条「后浪推前浪」：把共享渐变刷的 X 平移一个周期（1.5 倍条宽），靠 RepeatBehavior 无限循环。
    /// 周期里只有中段 16% 是亮带，所以任何时刻最多一条波纹：扫到头 → 空一小段 → 下一条从左边推进来。
    /// 只有「下载中」的行会用这把刷子（见 XAML 里的 DataTrigger），其余状态是静止纯色。
    private void StartProgressWave()
    {
        if (FindResource("WaveBrush") is not LinearGradientBrush wave) return;
        if (wave.RelativeTransform is not TranslateTransform shift) return;
        shift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, 1.5, new Duration(TimeSpan.FromSeconds(1.5)))
            { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void NavChanged(object sender, RoutedEventArgs e)
    {
        if (PageProbe == null) return;   // XAML 初始化期间触发
        PageProbe.Visibility = TabProbe.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDownloads.Visibility = TabDownloads.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = TabSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AnimateProbeInputRow(TabProbe.IsChecked == true);
    }

    /// 顶栏的网址输入行只在探测页出现：切页时先淡出/淡入，动画结束再真正折叠/展开，避免突然消失。
    /// 每次过渡都先清掉上一段动画并显式写入起点值，连点页签也不会跳变。
    private void AnimateProbeInputRow(bool show)
    {
        var targets = new FrameworkElement[] { UrlInput, ProbeBtn, ModeCombo };
        foreach (var t in targets) t.BeginAnimation(UIElement.OpacityProperty, null);
        if (show)
        {
            foreach (var t in targets) { t.Visibility = Visibility.Visible; t.Opacity = 0; }
            var fadeIn = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180)))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            foreach (var t in targets) t.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        }
        else
        {
            foreach (var t in targets) t.Opacity = 1;
            var fadeOut = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(180)))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            fadeOut.Completed += (_, _) =>
            {
                if (TabProbe.IsChecked != true)
                    foreach (var t in targets) t.Visibility = Visibility.Collapsed;
            };
            foreach (var t in targets) t.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }
    }

    // ---- 探测 ----
    private async void OnProbe(object sender, RoutedEventArgs e)
    {
        // 批量探测（Mac 版语义：一次粘贴多个网址，≤20 个，排队串行，结果跨网址按资源身份去重聚合）
        var urls = UrlInput.Text
            .Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (urls.Count == 0) { ProbeStatus.Text = "请输入网址"; return; }
        if (_dyn == null)
        {
            _dyn = new DynamicProbe();
            _dyn.Show();                     // 离屏隐藏窗口（全程静音）
            await Task.Delay(400);
        }
        _svc ??= new ProbeService(_dyn);
        ProbeBtn.IsEnabled = false;
        ProbeStatus.Text = $"探测中…（{urls.Count} 个网址）";
        try
        {
            var site = ModeCombo.SelectedIndex == 1;
            ProbeResult merged = new() { InputUrl = string.Join(" | ", urls), Status = "OK" };
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var failureReasons = new List<string>();
            var done = 0;
            foreach (var url in urls)
            {
                ProbeResult r;
                try { r = site ? await _svc.ProbeSiteAsync(url) : await _svc.ProbeAsync(url, CancellationToken.None); }
                catch (Exception ex) { r = new ProbeResult { InputUrl = url, Status = "FAILED", Error = ex.Message }; }
                done++;
                if (r.Status != "OK" && !string.IsNullOrWhiteSpace(r.Reason ?? r.Error))
                    failureReasons.Add((r.Reason ?? r.Error)!.Trim());
                if (string.IsNullOrEmpty(merged.FinalUrl)) merged.FinalUrl = r.FinalUrl;
                merged.Title ??= r.Title;
                foreach (var c in r.Candidates)
                    if (seenIds.Add(ProbeService.IdentityKey(c.Url)))
                        merged.Candidates.Add(c);
                ProbeStatus.Text = $"探测中…（{done}/{urls.Count}）　累计候选 {merged.Candidates.Count}";
            }
            merged.Candidates = merged.Candidates
                .OrderByDescending(c => c.Tiers.Count)
                .ThenByDescending(c => c.Kind == "Manifest" ? 2 : c.Kind == "Video" ? 1 : 0)
                .ToList();
            _lastProbe = merged;
            // 必须走过滤器：直接塞 merged.Candidates 会绕过「只显示视频/只显示图片」，
            // 探测后把全部 50+ 条图片也铺出来（实测症状：开了只显示视频却看到一堆 image）。
            ApplyFilter();
            var shown = (CandidateList.ItemsSource as IEnumerable<MediaCandidate>)?.ToList()
                        ?? merged.Candidates;

            // 自动选中首个视频行并等缩略图：Mac 版语义「缩略图成功才算探测完成」——
            // 先报「探测中…（正在取缩略图）」，拿到图或确认失败后再定格状态，用户不会
            // 看到「OK」之后封面还空着等半天。
            var first = shown.FirstOrDefault(c => c.Kind is "Video" or "Manifest")
                        ?? shown.FirstOrDefault();
            if (first != null)
            {
                CandidateList.SelectedItem = first;
                ProbeStatus.Text = $"探测完成，正在取缩略图…（候选 {shown.Count}/{merged.Candidates.Count}）";
                var referer = string.IsNullOrEmpty(merged.FinalUrl) ? null : merged.FinalUrl;
                // 自动选中会触发 OnCandidateSelected → LoadThumbnailAsync；两条路径用序号守卫，
                // 谁后发起谁驱动进度条，过期的那条不再动 UI。
                var seq = ++_thumbSeq;
                var task = Preview.ThumbnailService.GetAsync(first, referer, CancellationToken.None,
                    new Progress<Preview.ThumbProgress>(p => ShowThumbProgressValue(p, seq)));
                // 命中预取/缓存时几乎瞬时返回：120ms 内完成就不显示进度条，避免闪一下
                if (!task.IsCompleted)
                {
                    await Task.Delay(120);
                    if (!task.IsCompleted) ShowThumbProgress(true, seq);
                }
                var img = await task;
                if (ThumbProgressOverlay.Visibility == Visibility.Visible)
                    await Task.Delay(150);   // 进度条在 100% 停留 150ms，用户能看清「到顶」再消失
                ShowThumbProgress(false, seq);
                var filterNote = shown.Count != merged.Candidates.Count
                    ? $"（已过滤，共 {merged.Candidates.Count}）" : "";
                ProbeStatus.Text = (img != null ? "OK" : "OK（缩略图不可用）")
                                 + $"　候选 {shown.Count}{filterNote}（{urls.Count} 个网址去重后）"
                                 + (merged.Title != null ? "　" + merged.Title : "");
            }
            else
            {
                if (merged.Candidates.Count > 0)
                {
                    ProbeStatus.Text = $"OK　候选 0（已按内容过滤隐藏）　原始 {merged.Candidates.Count} 条";
                }
                else
                {
                    var why = string.Join("；", failureReasons.Distinct());
                    ProbeStatus.Text = why.Length > 0 ? "失败：" + why : "未发现可下载的媒体资源";
                }
            }
        }
        catch (Exception ex)
        {
            ProbeStatus.Text = "探测异常：" + ex.Message;
        }
        finally { ProbeBtn.IsEnabled = true; }
    }

    private void OnCandidateSelected(object sender, SelectionChangedEventArgs e)
    {
        _selected = CandidateList.SelectedItem as MediaCandidate;
        if (_selected == null) { DownloadBtn.IsEnabled = false; return; }
        DetailTitle.Text = DisplayTitle(_lastProbe?.Title, _selected.Url);
        DetailSource.Text = _selected.Source;
        DetailUrl.Text = _selected.Url;
        TierCombo.ItemsSource = _selected.Tiers.Count > 0 ? _selected.Tiers : new[] { "原始画质" };
        TierCombo.SelectedIndex = 0;
        var previewable = _selected.Kind is "Video" or "Manifest" && !_selected.Drm;
        DownloadBtn.IsEnabled = _selected.Kind is "Video" or "Manifest";
        PreviewBtn.IsEnabled = previewable;
        _ = LoadThumbnailAsync(_selected);
    }

    private async Task LoadThumbnailAsync(MediaCandidate c)
    {
        DetailThumb.Source = null;
        var referer = string.IsNullOrEmpty(_lastProbe?.FinalUrl) ? null : _lastProbe?.FinalUrl;
        var seq = ++_thumbSeq;
        try
        {
            var task = Preview.ThumbnailService.GetAsync(c, referer, CancellationToken.None,
                new Progress<Preview.ThumbProgress>(p => ShowThumbProgressValue(p, seq)));
            // 命中预取/缓存时几乎瞬时返回：120ms 内完成就不显示进度条，避免闪一下
            if (!task.IsCompleted)
            {
                await Task.Delay(120);
                if (!task.IsCompleted) ShowThumbProgress(true, seq);
            }
            var img = await task;
            if (img != null && _selected == c) DetailThumb.Source = img;
            if (ThumbProgressOverlay.Visibility == Visibility.Visible)
                await Task.Delay(150);   // 进度条在 100% 停留 150ms，用户能看清「到顶」再消失
        }
        catch (Exception ex) { RdLog.Warn("thumb", "缩略图异常: " + ex.Message); }
        finally { ShowThumbProgress(false, seq); }
    }

    /// 缩略图加载进度条：显示/隐藏（seq 守卫——过期请求不再动 UI）
    private void ShowThumbProgress(bool on, int seq)
    {
        if (seq != _thumbSeq) return;
        ThumbProgressOverlay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        ThumbProgressBar.Value = 0;
        ThumbProgressText.Text = "0%";
    }

    /// 进度回调：真实信号（各链已用时间/预算 + 已完成链数），100ms 心跳；界面只显示百分比
    private void ShowThumbProgressValue(Preview.ThumbProgress p, int seq)
    {
        if (seq != _thumbSeq) return;
        ThumbProgressBar.Value = p.Percent;
        ThumbProgressText.Text = $"{p.Percent}%";
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var cand = _selected;
        var referer = string.IsNullOrEmpty(_lastProbe?.FinalUrl) ? null : _lastProbe?.FinalUrl;
        PreviewBtn.IsEnabled = false;
        DownloadHint.Text = "准备预览…";
        try
        {
            var title = _lastProbe?.Title ?? cand.Ext;
            // 直链视频/音频：新播放器在线播完整视频，原生进度条可拖动、可选画质/倍速/音量；
            // Chromium 解不了的编码或防盗链源会由播放器自动回退到 ffmpeg 代理兼容样本。
            if (Preview.PreviewWindow.CanStreamDirectly(cand))
            {
                var options = Preview.PreviewWindow.BuildDirectOptions(cand);
                Preview.PreviewWindow.ShowPreview(new Preview.PreviewRequest(title, options, referer, cand.ThumbnailUrl, cand, AllowFallback: true));
                DownloadHint.Text = "播放器已打开";
                return;
            }
            // HLS/DASH 等浏览器不能直接吃的清单：维持既有 ffmpeg 抽样，再把本地样本交给同一新播放器。
            var plan = await Preview.PreviewService.PrepareAsync(cand, referer);
            if (!plan.Ok)
            {
                DownloadHint.Text = plan.Error;
                return;
            }
            var isLocal = plan.Kind is "hls-sample" or "direct-sample";
            DownloadHint.Text = plan.Kind == "hls-sample" ? "HLS 抽样预览（前 10 秒）"
                             : plan.Kind == "direct-sample" ? "直链抽样预览（前 10 秒）" : "";
            var sampleOption = new Preview.PreviewOption(isLocal ? "兼容样本" : "在线播放", plan.Source!, isLocal);
            Preview.PreviewWindow.ShowPreview(new Preview.PreviewRequest(title, new[] { sampleOption }, referer, null, cand, AllowFallback: false));
        }
        finally { PreviewBtn.IsEnabled = true; }
    }

    // ---- 下载 ----
    private async void OnDownload(object sender, RoutedEventArgs e)
    {
        if (_selected == null || _lastProbe == null || _svc == null) return;
        var cand = _selected;
        var referer = string.IsNullOrEmpty(_lastProbe.FinalUrl) ? null : _lastProbe.FinalUrl;
        var dest = _prefs.DownloadDir;
        Directory.CreateDirectory(dest);
        // HLS 清单最终由 ffmpeg 合流成 MP4；输出名必须是 .mp4，不能沿用清单后缀 .m3u8 让 muxer 再写清单。
        var outputExt = cand.Ext == "m3u8" ? "mp4" : cand.Ext;
        var name = Downloader.FileNameFrom(cand.Url,
            string.IsNullOrEmpty(_lastProbe.Title) ? null : _lastProbe.Title + "." + outputExt);
        var row = new DownloadRow(Shorten(cand.Url), "排队中", "0 B", "-", dest + "\\…");
        _downloadRows.Add(row);
        DownloadBtn.IsEnabled = false;
        DownloadHint.Text = "已加入下载队列";
        TabDownloads.IsChecked = true;

        var jobId = Guid.NewGuid().ToString("N")[..12];
        var sourcePage = _lastProbe.InputUrl?.Trim() ?? "";
        if (sourcePage.Contains(" | ", StringComparison.Ordinal) || !sourcePage.StartsWith("http", StringComparison.OrdinalIgnoreCase)) sourcePage = "";
        var job = new ResumableJob
        {
            Id = jobId, Url = cand.Url, Referrer = referer ?? "", SourcePageUrl = sourcePage,
            Title = _lastProbe.Title ?? "", Kind = cand.Kind, Ext = cand.Ext, Tiers = cand.Tiers.ToList(),
            DestDir = dest, SuggestedName = name, Connections = _prefs.PerformanceStandard ? 20 : 2, State = "running",
            WorkKey = cand.Ext == "m3u8" ? HlsDownloader.StableWorkKey(cand.Url, name) : null,
        };
        ResumeStore.RemoveForTarget(dest, name, jobId);
        ResumeStore.Save(job);
        await ExecuteDownloadAsync(job, row, new QueueWal(AppPaths.QueueWalFile), recovery: false);
    }

    /// 新任务与重启恢复共用同一执行链：进度落同一下载行，任务存档只在成功后删除。
    private async Task ExecuteDownloadAsync(ResumableJob job, DownloadRow row, QueueWal wal, bool recovery)
    {
        job.Attempts++;
        job.State = "running";
        job.LastError = null;
        ResumeStore.Save(job);
        var referer = string.IsNullOrEmpty(job.Referrer) ? null : job.Referrer;
        wal.AppendEnqueued(new Dictionary<string, object?> { ["id"] = job.Id, ["url"] = job.Url, ["quality"] = job.Tiers.LastOrDefault() ?? "", ["resume"] = recovery }, _downloadRows.Count - 1);
        wal.AppendStarted(job.Id);
        var rateMeter = new RateMeter();
        var progress = new Progress<DownloadProgress>(p =>
        {
            if (!p.Preparing) wal.AppendProgress(job.Id, DownloadPercent(p));   // WAL 内部 5% 步进节流；预检不算下载进度
            // 20 路并发回调/Progress 投递可能乱序：百分比只前进不倒退；最新字节与速率覆盖展示。
            _ = ReplaceRow(row, r => ApplyTransferProgress(r, p, rateMeter));
        });
        await ReplaceRow(row, r => r with { State = recovery ? "恢复中" : "准备中" });
        try
        {
            DownloadOutcome outcome;
            if (job.Ext.Equals("m3u8", StringComparison.OrdinalIgnoreCase))
            {
                var tier = job.Tiers.Count > 0 ? job.Tiers.Max() : null;
                var h = await HlsDownloader.DownloadAsync(job.Url, referer, job.DestDir, job.SuggestedName, tier, CancellationToken.None, progress,
                    job.Connections >= 16 ? 16 : 2, job.WorkKey);
                outcome = h.Ok
                    ? new DownloadOutcome(true, new FileInfo(h.FilePath).Length, h.FilePath, null, "hls")
                    : new DownloadOutcome(false, 0, "", h.Error, "hls");
            }
            else
            {
                outcome = await Downloader.DownloadToFileAsync(job.Url, referer, job.DestDir, job.SuggestedName, CancellationToken.None, progress, job.Connections);
            }
            wal.AppendTerminal(job.Id, outcome.Ok ? 0 : 1);
            wal.CompactIfNeeded();
            if (outcome.Ok) ResumeStore.Delete(job.Id);
            else
            {
                job.State = "interrupted";
                job.LastError = outcome.Error;
                ResumeStore.Save(job);
                RdLog.Warn("resume", $"任务 {job.Id} 中断，保留断点待续传：{outcome.Error}");
            }
            await ReplaceRow(row, r => r with
            {
                State = outcome.Ok ? "已成功" : "已失败",
                SizeText = outcome.Ok ? FormatBytes(outcome.Bytes) : (outcome.Bytes > 0 ? FormatBytes(outcome.Bytes) : r.SizeText),
                RateText = outcome.Ok ? (outcome.Backend == "hls" ? "合流完成" : "完成") : "已停止",
                Backend = outcome.Backend,
                Path = outcome.Ok ? outcome.FilePath : (outcome.Error ?? ""),
                Progress = outcome.Ok ? 100 : r.Progress,
                ProgressText = outcome.Ok ? "100%" : r.ProgressText,
            });
            if (!outcome.Ok) DownloadHint.Text = "已暂停，保留断点待续传：" + outcome.Error;
        }
        catch (Exception ex)
        {
            wal.AppendTerminal(job.Id, 1);
            job.State = "interrupted";
            job.LastError = ex.Message;
            ResumeStore.Save(job);
            await ReplaceRow(row, r => r with { State = "已暂停", RateText = "已停止", Path = ex.Message });
            DownloadHint.Text = "已暂停，保留断点待续传";
        }
        finally { DownloadBtn.IsEnabled = true; }
    }

    /// 启动时恢复未完成任务（包括上次被强制关闭/断电的任务）。只自动重试有限次数；
    /// 页面任务重新探测刷新签名地址，磁盘上的已验证分片/部分文件原样复用。
    private async Task ResumePendingDownloadsAsync()
    {
        if (_resumeStarted) return;
        _resumeStarted = true;
        List<ResumableJob> jobs;
        try { jobs = ResumeStore.LoadAll(); } catch { return; }
        if (jobs.Count == 0) return;
        try { if (_warmTask != null) await _warmTask; } catch { }
        if (_dyn != null) _svc ??= new ProbeService(_dyn);
        foreach (var job in jobs)
        {
            if (job.Attempts >= MaxResumeAttempts)
            {
                job.State = "failed";
                job.LastError ??= "自动续传多次未完成，等待重新探测下载";
                ResumeStore.Save(job);
                continue;
            }
            var row = new DownloadRow(Shorten(job.Url), "恢复中", "0 B", "-", job.DestDir + "\\…");
            _downloadRows.Add(row);
            TabDownloads.IsChecked = true;
            DownloadHint.Text = "发现未完成下载，正在检查断点…";
            RdLog.Info("resume", $"发现未完成任务 {job.Id}，第 {job.Attempts + 1} 次尝试，复用已有断点");
            await TryRefreshJobUrlAsync(job);
            try { await ExecuteDownloadAsync(job, row, new QueueWal(AppPaths.QueueWalFile), recovery: true); }
            catch (Exception ex) { RdLog.Warn("resume", $"恢复任务 {job.Id} 异常：{ex.Message}"); }
        }
    }

    private async Task TryRefreshJobUrlAsync(ResumableJob job)
    {
        try
        {
            if (_dyn == null || _svc == null || string.IsNullOrWhiteSpace(job.SourcePageUrl)
                || string.Equals(job.SourcePageUrl, job.Url, StringComparison.OrdinalIgnoreCase)) return;
            // 只刷新网页型来源的 HLS 签名；直链本身带时效且无法从旧地址续期时保留原地址再试。
            var pagePath = new Uri(job.SourcePageUrl).AbsolutePath;
            if (pagePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || pagePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return;
            var r = await _svc.ProbeAsync(job.SourcePageUrl, CancellationToken.None);
            if (r.Status != "OK") { RdLog.Warn("resume", $"刷新任务 {job.Id} 来源页失败 status={r.Status}，仍尝试原地址"); return; }
            var match = r.Candidates.FirstOrDefault(c => c.Ext.Equals(job.Ext, StringComparison.OrdinalIgnoreCase) && c.Kind == job.Kind);
            if (match == null) { RdLog.Warn("resume", $"刷新任务 {job.Id} 未找到同类型媒体，仍尝试原地址"); return; }
            job.Url = match.Url;
            if (!string.IsNullOrEmpty(r.FinalUrl)) job.Referrer = r.FinalUrl;
            if (!string.IsNullOrWhiteSpace(r.Title)) job.Title = r.Title;
            job.Tiers = match.Tiers.ToList();
            ResumeStore.Save(job);
            RdLog.Info("resume", $"已刷新任务 {job.Id} 的签名地址，类型 {match.Kind}/{match.Ext}");
        }
        catch (Exception ex) { RdLog.Warn("resume", $"刷新任务 {job.Id} 地址异常：{ex.Message}"); }
    }

    private static string Shorten(string url) => url.Length <= 52 ? url : url[..49] + "…";

    internal static string FormatBytes(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / 1073741824.0:F2} GB";
        if (bytes >= 1L << 20) return $"{bytes / 1048576.0:F1} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:F0} KB";
        return $"{Math.Max(0, bytes)} B";
    }

    internal static string FormatRate(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)) return "—";
        if (bytesPerSecond >= 1048576) return $"{bytesPerSecond / 1048576.0:F1} MB/s";
        if (bytesPerSecond >= 1024) return $"{bytesPerSecond / 1024.0:F0} KB/s";
        return $"{bytesPerSecond:F0} B/s";
    }

    internal static double DownloadPercent(DownloadProgress p)
    {
        // 直链：字节/总字节；HLS：已完成分片/总分片。封顶 99，终态落盘后才写 100。
        double pct = p.ItemsTotal > 0
            ? (double)p.ItemsDone / p.ItemsTotal * 100.0
            : p.BytesTotal is > 0 ? (double)p.BytesDone / p.BytesTotal.Value * 100.0 : 0;
        return Math.Clamp(pct, 0, 99);
    }

    /// 把一次传输进度落到当前下载行：实时大小/总量、速率、百分比。纯展示逻辑可单测。
    internal static DownloadRow ApplyTransferProgress(DownloadRow current, DownloadProgress p, RateMeter meter)
    {
        if (p.Preparing)
        {
            // Progress<T> 跨线程投递可能乱序：一旦已进入真实下载/合流，忽略迟到的预检快照。
            if (current.State is not ("准备中" or "读取大小")) return current;
            return current with { State = "读取大小", SizeText = "总量计算中…", RateText = "准备中" };
        }
        var next = Math.Max(current.Progress, DownloadPercent(p));
        var sizeText = p.BytesTotal is > 0
            ? $"{FormatBytes(p.BytesDone)} / {FormatBytes(p.BytesTotal.Value)}"
            : p.BytesDone > 0 ? $"已下 {FormatBytes(p.BytesDone)}" : "总量未知";
        var rateText = p.Merging ? "合并中" : p.BytesDone > 0 ? FormatRate(meter.Sample(p.BytesDone)) : "等待数据";
        return current with
        {
            State = p.Merging ? "合并中" : p.Resumed ? "续传中" : "下载中",
            Progress = next,
            ProgressText = $"{next:F0}%",
            SizeText = sizeText,
            RateText = rateText,
        };
    }

    /// 标题选择兜底：优先页面标题；直接媒体地址没有页面标题时取末段文件名或主机名。
    /// 永不把空标题渲染成「未知标题」；页面文案与资源真实来源保持一致。
    internal static string DisplayTitle(string? pageTitle, string? mediaUrl)
    {
        if (!string.IsNullOrWhiteSpace(pageTitle)) return pageTitle.Trim();
        try
        {
            var u = new Uri(mediaUrl ?? "");
            var name = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath)).Trim();
            if (name.Length > 0) return name;
            if (!string.IsNullOrWhiteSpace(u.Host)) return u.Host;
        }
        catch { }
        return "未命名视频";
    }

    private async Task ReplaceRow(DownloadRow old, Func<DownloadRow, DownloadRow> map)
    {
        ReplaceRowByKey(_downloadRows, old, map);
        await Task.CompletedTask;
    }

    /// 下载行身份是 Key，不是对象的引用或显示值：每次 with 都会生成新记录，且开始下载时
    /// 第一件事就是把「排队中」替换成「下载中」。旧实现用 IndexOf(old) 后，后续进度回调拿的
    /// 初始 row 已不在集合里，全部静默丢弃 → 界面永远停在下载中 0%，成功/失败也不刷新。
    /// 这里按 Key 在当前集合定位，并用当前行做映射，保证进度、终态、后端和保存路径都能落回同一行。
    internal static bool ReplaceRowByKey(ObservableCollection<DownloadRow> rows, DownloadRow stamp, Func<DownloadRow, DownloadRow> map)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Key != stamp.Key) continue;
            rows[i] = map(rows[i]);
            return true;
        }
        return false;
    }

    // ---- 设置 ----
    private bool _loadingPrefs;   // OnLoaded 程序化设 UI 时置位：抑制事件回存（否则 XAML 默认值会反过来覆盖存档）
    private void PrefChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        if (PrefDownloadDir == null || PrefPerf == null) return;
        // XAML 初始化期间 TextBox 还是空的，此时不能把空路径写进设置（否则下载会落到空目录）
        if (string.IsNullOrWhiteSpace(PrefDownloadDir.Text)) return;
        // 必须 with 保字段：位置构造 new Prefs(...) 会把 VideoOnly/ImageOnly 打回 false
        // （实测：重启后「只显示视频/图片」全被抹成关，就是这行干的）
        _prefs = _prefs with { DownloadDir = PrefDownloadDir.Text.Trim(), PerformanceStandard = PrefPerf.SelectedIndex == 1 };
        _prefs.Save();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择下载位置" };
        if (dlg.ShowDialog(this) == true)
            PrefDownloadDir.Text = dlg.FolderName;
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(RdLog.LogDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = RdLog.LogDir,
            UseShellExecute = true,
        });
    }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        try { _dyn?.Dispose(); } catch { }
    }
}

public sealed record Prefs(string DownloadDir, bool PerformanceStandard)
{
    public bool VideoOnly { get; init; }
    public bool ImageOnly { get; init; }
    private static string File => AppPaths.PrefsFile;
    public static Prefs Load()
    {
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(File));
            // 序列化用的是属性原名（PascalCase），读取必须同名 —— 原先读 camelCase 必然抛 KeyNotFound，
            // 被 catch 吞掉后每次启动都回落默认值，等于「下载位置 / 下载性能」从来没存下来过。
            var dir = doc.RootElement.GetProperty("DownloadDir").GetString();
            if (string.IsNullOrWhiteSpace(dir)) dir = AppPaths.DefaultDownloadDir;
            var vo = doc.RootElement.TryGetProperty("VideoOnly", out var vp) && vp.GetBoolean();
            var io = doc.RootElement.TryGetProperty("ImageOnly", out var ip) && ip.GetBoolean();
            return new Prefs(dir, doc.RootElement.GetProperty("PerformanceStandard").GetBoolean())
            { VideoOnly = vo, ImageOnly = io };
        }
        catch { return new(AppPaths.DefaultDownloadDir, true); }
    }
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File,
                System.Text.Json.JsonSerializer.Serialize(this, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 设置写不进去不阻塞主流程 */ }
    }
}
