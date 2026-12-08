// ThumbnailService.cs — 缩略图加载：多候选回退 + 内存缓存 + 并发限流。
//   历史问题（实测日志）：合并行只带一个 URL，抽帧时那条链可能 403/过期，就整张图空白；
//   而日志里同一视频的镜像链其实能成功（14004B）。所以改为按「档位优先 + 镜像回退」逐条试。
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu.Preview;

public static class ThumbnailService
{
    // 同一媒体只抽一次（UI 反复点选同一行不重复跑 ffmpeg）
    private static readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> Cache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Gate = new(4, 4);   // 最多 2 个 ffmpeg 并发，免得拖慢探测

    /// 取缩略图（成功返回已 Freeze 的 BitmapSource，可跨线程绑定）。失败返回 null。
    public static Task<ImageSource?> GetAsync(MediaCandidate c, string? referer, CancellationToken ct = default)
    {
        var key = MediaCacheKey(c);
        return Cache.GetOrAdd(key, _ => new Lazy<Task<ImageSource?>>(
            () => LoadAsync(c, referer, ct), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    /// 缓存键：URL 去掉签名参数（同一条链换签名不该重新抽帧）
    private static string MediaCacheKey(MediaCandidate c) =>
        ProbeService.IdentityKey(c.Url) + "|" + string.Join(",", c.Tiers);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static async Task<ImageSource?> LoadAsync(MediaCandidate c, string? referer, CancellationToken ct)
    {
        // 图片不走 ffmpeg：直接把图片本身当缩略图（ffmpeg 对 webp/png 静态图会
        // 报 "no packets" 或超时，实测 GitHub 页面全失败）。
        if (c.Kind == "Image")
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try { return await LoadImageDirectAsync(c.Url, ct).ConfigureAwait(false); }
            finally { Gate.Release(); }
        }

        // 候选链并发竞速：每波最多 3 条同时抽帧，第一个出图即取消其余。
        // 原来逐条串行（单链 12s 超时）：N 条链最坏 N×12s，且单链挂死会把整族拖死——
        // 实测 409579 首个链超时 12s 后第二条 2.6s 就出图，白等 12s。
        var urls = CandidateUrls(c).Take(9).ToList();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        for (int i = 0; i < urls.Count; i += 3)
        {
            var wave = urls.Skip(i).Take(3).Select(u => RaceOneAsync(u, referer, cts.Token)).ToList();
            while (wave.Count > 0)
            {
                var done = await Task.WhenAny(wave).ConfigureAwait(false);
                wave.Remove(done);
                var img = await done.ConfigureAwait(false);
                if (img != null)
                {
                    cts.Cancel();   // 取消落败链（RunFfmpeg 会杀掉进程，不留残留）
                    return img;
                }
            }
        }
        RdLog.Warn("thumb", $"全部候选链抽帧失败 :: {c.Url}");
        return null;
    }

    /// 单链抽帧（竞速用）：失败/取消都返回 null，不抛——竞速下单个失败不拖累整族。
    private static async Task<ImageSource?> RaceOneAsync(string url, string? referer, CancellationToken ct)
    {
        try
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
        try
        {
            // 单链放宽到 18s：竞速后墙钟时间不再随链数叠加，慢 CDN 有机会出图（提成功率）；
            // 失败链被首个成功者取消，不会白等满额。
            var path = await PreviewService.GenerateThumbnailFromUrlAsync(url, referer, ct, 18).ConfigureAwait(false);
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

    /// 候选链顺序：带签名的链优先（实测无签名的静态链 403，带 secure 的镜像链可抽帧），
    /// 同签名状态内按档位高低。
    private static IEnumerable<string> CandidateUrls(MediaCandidate c)
    {
        var all = new List<string> { c.Url };
        if (c.FamilyUrls != null) all.AddRange(c.FamilyUrls);
        return all.Distinct(StringComparer.Ordinal)
            .OrderByDescending(u => ProbeService.LinkExpiryEpochPublic(u) > 0)
            .ToList();
    }
}
