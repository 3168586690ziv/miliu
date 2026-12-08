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
    private static readonly SemaphoreSlim Gate = new(2, 2);   // 最多 2 个 ffmpeg 并发，免得拖慢探测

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
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 图片不走 ffmpeg：直接把图片本身当缩略图（ffmpeg 对 webp/png 静态图会
            // 报 "no packets" 或超时，实测 GitHub 页面全失败）。
            if (c.Kind == "Image")
                return await LoadImageDirectAsync(c.Url, ct).ConfigureAwait(false);

            // 候选链：带签名的优先（无签名的静态链常 403），逐条回退。
            foreach (var url in CandidateUrls(c))
            {
                ct.ThrowIfCancellationRequested();
                var path = await PreviewService.GenerateThumbnailFromUrlAsync(url, referer, ct).ConfigureAwait(false);
                if (path == null) continue;
                // 先读进内存再删临时文件：BitmapImage 延迟解码，先删会得到空图。
                byte[] bytes;
                try { bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false); }
                catch { try { File.Delete(path); } catch { } continue; }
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
            RdLog.Warn("thumb", $"全部候选链抽帧失败 :: {c.Url}");
            return null;
        }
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
