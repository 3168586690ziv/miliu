// ThumbnailService.cs — 缩略图加载：全链并发竞速 + 内存缓存 + 并发限流 + 实时进度。
//   历史问题（实测日志）：合并行只带一个 URL，抽帧时那条链可能 403/过期，就整张图空白；
//   而日志里同一视频的镜像链其实能成功（14004B）。所以改为多候选并发竞速，首个出图即取消其余。
//   进度：真实信号驱动——各链已用时间/单链预算 + 已完成链数，映射到 8..95，出图即 100。
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu.Preview;

/// 缩略图加载进度（UI 进度条直接绑定）。Percent 0..100 单调不减；Stage 为阶段文案。
public sealed record ThumbProgress(int Percent, string Stage, int Done, int Total, double ElapsedSec);

public static class ThumbnailService
{
    // 同一媒体只抽一次（UI 反复点选同一行不重复跑 ffmpeg）
    private static readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> Cache = new(StringComparer.Ordinal);
    // 全局 ffmpeg 并发上限。实测 A/B（同批 12 页各两轮）：槽位 10 比 6 尾部明显更好——
    // 抽帧最慢 7341→3718ms、>4s 由 3/32→0/32、稳态感知 p90 5.8→4.6s、最慢 39.7→5.9s
    // （池里 12 条链时，前 6 条若都慢，后面更快的链要排队）。MILIU_THUMB_GATE 可覆盖。
    private static int GateSize =>
        int.TryParse(Environment.GetEnvironmentVariable("MILIU_THUMB_GATE"), out var n) && n > 0 ? n : 10;
    private static readonly SemaphoreSlim Gate = new(GateSize, GateSize);

    // 单 URL 结果缓存（探测期预取用）：URL 身份（去签名）→ 图。
    // 探测期先抽主链，聚合后 UI 再来要整族时直接命中，不必重抽——感知时间从 探测+抽帧 降到 max(两者)。
    private static readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> UrlCache =
        new(StringComparer.Ordinal);

    /// 测试钩子：清空两级缓存（thumbui 两阶段取证用，避免上一阶段命中缓存）
    internal static void ClearCachesForTest()
    {
        Cache.Clear();
        UrlCache.Clear();
        // 磁盘缓存也要清：否则阶段 B 关了预取、清了内存缓存，仍会读盘瞬时返回，
        // 进度条按「120ms 内完成不显示」规则不会出现（实测取证踩到过）
        try
        {
            if (Directory.Exists(AppPaths.ThumbCacheDir))
                foreach (var f in Directory.GetFiles(AppPaths.ThumbCacheDir, "*.jpg")) File.Delete(f);
        }
        catch { /* 清缓存失败不影响取证主流程 */ }
    }

    /// 探测期预取：抽单条链并按 URL 身份缓存（后续整族请求会命中）。
    public static Task<ImageSource?> PrefetchAsync(string url, string? referer, CancellationToken ct = default)
    {
        var key = ProbeService.IdentityKey(url);
        return UrlCache.GetOrAdd(key, _ => new Lazy<Task<ImageSource?>>(
            () => ExtractOneAsync(url, referer, ct), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private const int RaceCap = 12;           // 竞速池上限：整族链都排队，Gate 限 6 并发，失败即补位
    private const int ChainTimeoutSec = 10;   // 单链预算：挂死的链 10s 就让出槽位给排队的快链（实测成功链 ≤8.1s）
    private const double ExpectedSec = 4.0;   // 进度条时间分量的分母：按典型出图时长校准（实测中位 2s），
                                              // 否则按 10s 预算算，条形会在 40% 附近直接跳到 100%

    // 域名出图速度记忆：同站点多次探测会学到哪个镜像 CDN 快，用它给候选链排序压尾部
    private static readonly ConcurrentDictionary<string, (long TotalMs, int Count)> HostStats =
        new(StringComparer.OrdinalIgnoreCase);

    /// 取缩略图（成功返回已 Freeze 的 BitmapSource，可跨线程绑定）。失败返回 null。
    /// progress：实时进度（首个调用方驱动；复用缓存/进行中请求的调用方只收到「复用」与终态）。
    public static Task<ImageSource?> GetAsync(MediaCandidate c, string? referer, CancellationToken ct = default,
        IProgress<ThumbProgress>? progress = null)
    {
        var key = MediaCacheKey(c);
        if (Cache.TryGetValue(key, out var existing))
        {
            if (progress != null) _ = ReportSharedAsync(existing.Value, progress);
            return existing.Value;
        }
        var mine = new Lazy<Task<ImageSource?>>(
            () => LoadAsync(c, referer, ct, progress), LazyThreadSafetyMode.ExecutionAndPublication);
        var actual = Cache.GetOrAdd(key, mine);
        if (!ReferenceEquals(actual, mine) && progress != null)
            _ = ReportSharedAsync(actual.Value, progress);
        return actual.Value;
    }

    /// 复用进行中/已完成的请求时：上报「复用」与终态（不重复驱动进度，避免进度条乱跳）
    private static async Task ReportSharedAsync(Task<ImageSource?> task, IProgress<ThumbProgress> progress)
    {
        try
        {
            progress.Report(new ThumbProgress(8, "复用进行中的请求", 0, 0, 0));
            var img = await task.ConfigureAwait(false);
            progress.Report(new ThumbProgress(100, img != null ? "就绪" : "不可用", 0, 0, 0));
        }
        catch { /* 复用路径的进度上报失败不影响主流程 */ }
    }

    /// 缓存键：URL 去掉签名参数（同一条链换签名不该重新抽帧）
    private static string MediaCacheKey(MediaCandidate c) =>
        ProbeService.IdentityKey(c.Url) + "|" + string.Join(",", c.Tiers);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static async Task<ImageSource?> LoadAsync(MediaCandidate c, string? referer, CancellationToken ct,
        IProgress<ThumbProgress>? progress)
    {
        var sw = Stopwatch.StartNew();

        // 图片不走 ffmpeg：直接把图片本身当缩略图（ffmpeg 对 webp/png 静态图会
        // 报 "no packets" 或超时，实测 GitHub 页面全失败）。
        if (c.Kind == "Image")
        {
            progress?.Report(new ThumbProgress(8, "下载图片", 0, 1, 0));
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var img = await LoadImageDirectAsync(c.Url, ct).ConfigureAwait(false);
                progress?.Report(new ThumbProgress(100, img != null ? "就绪" : "不可用", 1, 1, sw.Elapsed.TotalSeconds));
                return img;
            }
            finally { Gate.Release(); }
        }

        // 媒体自带封面（X 推文视频的 pbs.twimg.com 封面图）：直接取真实封面，比 ffmpeg 拉视频抽帧快且稳。
        if (!string.IsNullOrWhiteSpace(c.ThumbnailUrl))
        {
            progress?.Report(new ThumbProgress(8, "加载封面", 0, 1, 0));
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var poster = await LoadImageDirectAsync(c.ThumbnailUrl!, ct).ConfigureAwait(false);
                if (poster != null)
                {
                    RdLog.Info("thumb", $"封面就绪 {sw.ElapsedMilliseconds}ms :: {c.ThumbnailUrl}");
                    progress?.Report(new ThumbProgress(100, "就绪", 1, 1, sw.Elapsed.TotalSeconds));
                    return poster;
                }
                RdLog.Warn("thumb", $"候选封面加载失败，回退抽帧 :: {c.ThumbnailUrl}");
            }
            finally { Gate.Release(); }
        }

        // 全链并发竞速：最多 Gate 条同时抽帧，第一个出图即取消其余（原来逐条串行 12s：
        // N 条链最坏 N×12s，单链挂死会把整族拖死——实测 409579 首链超时 12s 后第二条 2.6s 出图）。
        var urls = CandidateUrls(c).Take(RaceCap).ToList();
        var total = urls.Count;
        var done = 0;
        var finished = 0;   // 终态后不再上报：落败链被取消后的回调会晚到，不能把 100% 打回 76%

        // 进度 = 已完成链占比 + 未完成链的时间进度（单调不减：链完成只会让占比上升）
        void Report(string stage)
        {
            if (progress == null || Volatile.Read(ref finished) != 0) return;
            var elapsed = sw.Elapsed.TotalSeconds;
            var activeFrac = (total - Volatile.Read(ref done)) / (double)Math.Max(total, 1)
                             * Math.Min(elapsed / ExpectedSec, 1.0);
            var doneFrac = Volatile.Read(ref done) / (double)Math.Max(total, 1);
            var pct = (int)Math.Clamp(8 + 87.0 * (doneFrac + activeFrac), 0, 95);
            progress.Report(new ThumbProgress(pct, stage, Volatile.Read(ref done), total, elapsed));
        }

        void OnChainDone() { Interlocked.Increment(ref done); Report("抽帧中"); }

        ImageSource? best = null;
        // 整族失败后补一轮竞速：实测 bkcdn 连接被重置（-10054）、playhubconnect 慢超时这类
        // 瞬时故障，隔 600ms 重试能救回（CDN 抖动时成功率曾探到 80% 线）
        for (int attempt = 0; attempt < 2 && best == null; attempt++)
        {
            if (attempt == 1)
            {
                try { await Task.Delay(600, ct).ConfigureAwait(false); } catch { break; }
                Volatile.Write(ref done, 0);   // 进度计数按新一轮重算
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // 100ms 心跳：进度条实时走动（由真实已用时间驱动，不是假动画）
            using var ticker = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            var tickTask = Task.Run(async () =>
            {
                try { while (await ticker.WaitForNextTickAsync(cts.Token).ConfigureAwait(false)) Report("抽帧中"); }
                catch { /* 取消/结束即停 */ }
            }, CancellationToken.None);
            try
            {
                var tasks = urls.Select(u => RaceOneAsync(u, referer, cts.Token, OnChainDone)).ToList();
                while (tasks.Count > 0)
                {
                    var completedTask = await Task.WhenAny(tasks).ConfigureAwait(false);
                    tasks.Remove(completedTask);
                    var img = await completedTask.ConfigureAwait(false);
                    if (img != null) { best = img; break; }
                }
            }
            finally
            {
                cts.Cancel();   // 取消落败链（RunFfmpeg 会杀进程，不留残留）
                ticker.Dispose();
                try { await tickTask.ConfigureAwait(false); } catch { }
            }
        }

        Volatile.Write(ref finished, 1);   // 终态闸门：此后落败链的晚到回调全部丢弃
        if (best != null)
            progress?.Report(new ThumbProgress(100, "就绪", total, total, sw.Elapsed.TotalSeconds));
        else
        {
            RdLog.Warn("thumb", $"全部候选链抽帧失败 :: {c.Url}");
            progress?.Report(new ThumbProgress(95, "不可用", total, total, sw.Elapsed.TotalSeconds));
        }
        return best;
    }

    /// 单链抽帧（竞速用）：失败/取消都返回 null，不抛——竞速下单个失败不拖累整族。
    private static async Task<ImageSource?> RaceOneAsync(string url, string? referer, CancellationToken ct, Action? onDone)
    {
        // 探测期预取命中：这条链已经在抽了（或已抽完），直接复用
        var urlKey = ProbeService.IdentityKey(url);
        if (UrlCache.TryGetValue(urlKey, out var prefetched))
        {
            try
            {
                var hit = await prefetched.Value.ConfigureAwait(false);
                if (hit != null) { onDone?.Invoke(); return hit; }
            }
            catch { /* 预取失败就按普通链重试 */ }
        }
        try
        {
            // 并发槽位由 ExtractOneAsync 统一抢（这里不能再抢一次，否则 6 个槽被外层占满会死锁）
            var img = await ExtractOneAsync(url, referer, ct).ConfigureAwait(false);
            if (img != null)
                UrlCache.TryAdd(urlKey, new Lazy<Task<ImageSource?>>(() => Task.FromResult<ImageSource?>(img)));
            return img;
        }
        catch { return null; }
        finally { onDone?.Invoke(); }
    }

    /// 磁盘缓存路径：按 URL 身份（去签名）取 SHA256 前 24 位做文件名，避免非法字符
    private static string? DiskPathOf(string url)
    {
        try
        {
            var key = ProbeService.IdentityKey(url);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(key)))[..24];
            return Path.Combine(AppPaths.ThumbCacheDir, hash + ".jpg");
        }
        catch { return null; }
    }

    private static ImageSource? TryLoadDisk(string url)
    {
        var path = DiskPathOf(url);
        if (path == null || !File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 500) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            RdLog.Info("thumb", $"磁盘缓存命中 {bytes.Length}B :: {url}");
            return bmp;
        }
        catch { return null; }
    }

    private static void TrySaveDisk(string url, byte[] bytes)
    {
        var path = DiskPathOf(url);
        if (path == null) return;
        try
        {
            Directory.CreateDirectory(AppPaths.ThumbCacheDir);
            File.WriteAllBytes(path, bytes);
        }
        catch { /* 缓存写失败不影响出图 */ }
    }

    /// 真正抽一条链（预取与竞速共用）
    private static async Task<ImageSource?> ExtractOneAsync(string url, string? referer, CancellationToken ct)
    {
        try
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
        try
        {
            // 磁盘缓存命中：复探同一页时直接读盘（冷抽 1.6–3.7s → 读盘几十毫秒）
            var cached = TryLoadDisk(url);
            if (cached != null) return cached;

            var t0 = Stopwatch.GetTimestamp();
            var path = await PreviewService.GenerateThumbnailFromUrlAsync(url, referer, ct, ChainTimeoutSec).ConfigureAwait(false);
            if (path == null) return null;
            // 先读进内存再删临时文件：BitmapImage 延迟解码，先删会得到空图。
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false); }
            catch { try { File.Delete(path); } catch { } return null; }
            try { File.Delete(path); } catch { }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            TrySaveDisk(url, bytes);
            RecordHostSpeed(url, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            RdLog.Info("thumb", $"缩略图就绪 {bytes.Length}B :: {url}");
            return bmp;
        }
        catch { return null; }
        finally { Gate.Release(); }
    }

    /// 图片直连加载：下载字节 → BitmapImage → Freeze（10s 超时，失败返回 null）。
    private static async Task<ImageSource?> LoadImageDirectAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 100) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            RdLog.Info("thumb", $"图片直显 {bytes.Length}B :: {url}");
            return bmp;
        }
        catch (Exception ex)
        {
            RdLog.Warn("thumb", $"图片直显失败 {ex.GetType().Name} :: {url}");
            return null;
        }
    }

    /// 候选链顺序：带签名的链优先（实测无签名的静态链 403，带 secure 的镜像链可抽帧）；
    /// 同签名状态内按**该域名历史出图速度**升序（同站点多次探测会学到哪个镜像 CDN 快），再**低档位优先**
    /// （缩略图只要一帧，小文件 Range 取数少、抽帧更快）。
    /// 同身份（同文件不同签名）只留最新签名一条——重复抽同一个文件白占并发槽位。
    /// 候选链排序（带签名优先、档位低者优先）——预览抽样也用它（低档位文件小、抽样快）
    internal static IEnumerable<string> CandidateUrls(MediaCandidate c)
    {
        var all = new List<string> { c.Url };
        if (c.FamilyUrls != null) all.AddRange(c.FamilyUrls);
        return all
            .GroupBy(ProbeService.IdentityKey, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(ProbeService.LinkExpiryEpochPublic).First())
            .OrderByDescending(u => ProbeService.LinkExpiryEpochPublic(u) > 0)
            .ThenBy(HostSpeedMs)
            .ThenBy(TierNumber)
            .ToList();
    }

    /// 域名历史平均出图耗时（毫秒）；未知域名排中间（3000ms），避免冷启动把陌生域名全排最后。
    private static long HostSpeedMs(string url)
    {
        try
        {
            var host = new Uri(url).Host;
            return HostStats.TryGetValue(host, out var s) && s.Count > 0 ? s.TotalMs / s.Count : 3000;
        }
        catch { return 3000; }
    }

    /// 只记成功链的耗时（失败含被取消的落败链，记进去会污染排序）
    private static void RecordHostSpeed(string url, double ms)
    {
        try
        {
            var host = new Uri(url).Host;
            HostStats.AddOrUpdate(host, _ => ((long)ms, 1), (_, old) => (old.TotalMs + (long)ms, old.Count + 1));
        }
        catch { /* 统计失败不影响出图 */ }
    }

    /// 档位数字（480p→480；无档位→排最后）。只用于排序，不影响档位显示。
    private static int TierNumber(string url)
    {
        var tier = QualityFamily.TierFromUrl(url);
        if (tier == null) return int.MaxValue;
        var digits = new string(tier.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : int.MaxValue;
    }
}
