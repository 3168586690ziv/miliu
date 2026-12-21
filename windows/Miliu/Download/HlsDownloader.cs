// HlsDownloader.cs — HLS 分片流式下载 + ffmpeg 合流
//   （移植自 RDStreamPlan / RDStreamDownloadTask 语义：分片自己下载（逐分片过安全策略），
//    playlist URI 改写为本地路径，AES-128 密钥作为独立资源下载并校验 16 字节，
//    解密与合流交给随包 ffmpeg——其网络协议已禁用，与 Mac 版分工一致。）
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Miliu.Infra;
using Miliu.Policy;
using Miliu.Probe;

namespace Miliu.Download;

public sealed record HlsOutcome(bool Ok, string FilePath, string? Error, int Segments, bool Encrypted);

public static class HlsDownloader
{
    public static string? FfmpegPath => AppPaths.FfmpegPath;

    public static async Task<HlsOutcome> DownloadAsync(
        string manifestUrl, string? referer, string destDir, string? suggestedName, string? wantTier, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null)
    {
        var ffmpeg = FfmpegPath;
        if (ffmpeg == null)
            return new HlsOutcome(false, "", "ENVIRONMENT：ffmpeg.exe 未就位（tools/）", 0, false);

        // DRM 明确拒并给可读理由（Mac 版 RDStreamPlan 语义：带具体 METHOD，不误报 METHOD=NONE）
        var head = await StaticProbeFetchText(manifestUrl, referer, ct);
        if (head.Ok && head.Html != null)
        {
            var probeMan = new Miliu.Probe.MediaCandidate { Url = manifestUrl, Ext = "m3u8", Kind = "Manifest" };
            ProbeService.EnrichManifest(probeMan, head.Html, manifestUrl);
            if (probeMan.Drm)
            {
                var method = Regex.Match(head.Html, @"#EXT-X-KEY:METHOD=([A-Za-z0-9-]+)", RegexOptions.IgnoreCase);
                var methodText = method.Success ? method.Groups[1].Value : "DRM";
                return new HlsOutcome(false, "", $"网站返回 DRM 保护（{methodText}）：此流受版权技术保护，软件层面不解密", 0, true);
            }
        }
        var work = Path.Combine(destDir, ".hls-" + DateTime.Now.Ticks);
        Directory.CreateDirectory(work);
        try
        {
            // 1) 拉清单（master → 选档位 → media playlist）
            var playlist = await StaticProbeFetchText(manifestUrl, referer, ct);
            if (!playlist.Ok || playlist.Html == null)
                return new HlsOutcome(false, "", "清单拉取失败：" + playlist.Error, 0, false);
            var text = playlist.Html;
            var encrypted = Regex.IsMatch(text, @"#EXT-X-KEY:METHOD=AES-128", RegexOptions.IgnoreCase);

            if (text.Contains("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            {
                var variant = PickVariant(text, manifestUrl, wantTier);
                if (variant == null) return new HlsOutcome(false, "", "master 清单中无可选变体", 0, encrypted);
                RdLog.Info("hls", $"master → 变体 {variant}");
                playlist = await StaticProbeFetchText(variant, referer, ct);
                if (!playlist.Ok || playlist.Html == null)
                    return new HlsOutcome(false, "", "媒体清单拉取失败：" + playlist.Error, 0, encrypted);
                text = playlist.Html;
            }
            if (!text.Contains("#EXTINF", StringComparison.OrdinalIgnoreCase))
                return new HlsOutcome(false, "", "不是可下载的媒体清单（缺 #EXTINF）", 0, encrypted);

            var baseUrl = playlist.FinalUrl ?? manifestUrl;
            var lines = text.Split('\n').Select(l => l.Trim()).ToList();

            // 2) 逐分片下载（顺序编号；单个分片失败重试一次）
            var segIndex = 0;
            var segMap = new Dictionary<string, string>(StringComparer.Ordinal);   // 原URI → 本地文件
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);     // 原keyURI → 本地key文件
            var segUrls = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.StartsWith("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase) &&
                    line.Contains("METHOD=AES-128", StringComparison.OrdinalIgnoreCase))
                {
                    var mUri = Regex.Match(line, @"URI=""([^""]+)""");
                    if (mUri.Success)
                    {
                        var keyUrl = Abs(baseUrl, mUri.Groups[1].Value);
                        if (keyUrl != null && !keys.ContainsKey(keyUrl))
                        {
                            var keyPath = Path.Combine(work, $"key-{keys.Count}.bin");
                            var d = await Downloader.DownloadToFileAsync(keyUrl, referer ?? baseUrl, work, Path.GetFileName(keyPath), ct);
                            if (!d.Ok) return new HlsOutcome(false, "", "AES 密钥下载失败：" + d.Error, segIndex, true);
                            var keyBytes = await File.ReadAllBytesAsync(keyPath, ct);
                            if (keyBytes.Length != 16)
                                return new HlsOutcome(false, "", $"AES 密钥应为 16 字节，实际 {keyBytes.Length}", segIndex, true);
                            keys[keyUrl] = keyPath;
                        }
                    }
                    continue;
                }
                if (line.StartsWith('#') || line.Length == 0) continue;
                var segUrl = Abs(baseUrl, line);
                if (segUrl == null || segMap.ContainsKey(segUrl) || segUrls.Contains(segUrl)) continue;
                segUrls.Add(segUrl);
            }
            if (segUrls.Count == 0) return new HlsOutcome(false, "", "清单中没有分片", 0, encrypted);

            // 顺序编号 + 4 路并发下载；单个分片失败重试一次
            var segList = segUrls.Distinct().ToList();
            var results = new (string Url, string Local, string? Err)?[segList.Count];
            // 分片按小文件分别下载，但界面要看到「已下载多少 / 多快」：把每片的实时字节汇总。
            // HLS 没有总字节声明，BytesTotal=null；百分比用已完成分片数/总分片数，不冒充字节比例。
            var segBytes = new long[segList.Count];
            var progressGate = new object();
            int segDone = 0;
            void ReportProgress(bool merging = false)
            {
                lock (progressGate)
                {
                    long sum = 0;
                    for (int bi = 0; bi < segBytes.Length; bi++) sum += Volatile.Read(ref segBytes[bi]);
                    progress?.Report(new DownloadProgress(sum, null, Volatile.Read(ref segDone), segList.Count, merging));
                }
            }
            var semaphore = new SemaphoreSlim(4);
            var tasks = segList.Select(async (segUrl, idx) =>
            {
                await semaphore.WaitAsync(ct);
                try
                {
                    var segName = $"seg-{idx:D6}.ts";
                    var ok = false; string? err = null;
                    long finalBytes = 0;
                    var segProgress = new InlineProgress<DownloadProgress>(p =>
                    {
                        Volatile.Write(ref segBytes[idx], Math.Max(0, p.BytesDone));
                        ReportProgress();
                    });
                    for (int attempt = 0; attempt < 2 && !ok; attempt++)
                    {
                        try
                        {
                            var d = await Downloader.DownloadToFileAsync(segUrl, referer ?? baseUrl, work, segName, ct, segProgress);
                            ok = d.Ok; err = d.Error; if (ok) finalBytes = d.Bytes;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            err = ex.InnerException?.Message ?? ex.Message;
                        }
                        if (!ok) RdLog.Warn("hls", $"分片 {idx} 第 {attempt + 1} 次失败：{err}");
                    }
                    results[idx] = ok ? (segUrl, Path.Combine(work, segName), (string?)null) : (segUrl, "", err);
                    if (ok)
                    {
                        Volatile.Write(ref segBytes[idx], finalBytes);
                        Interlocked.Increment(ref segDone);
                        ReportProgress();
                    }
                }
                finally { semaphore.Release(); }
            }).ToList();
            await Task.WhenAll(tasks);
            foreach (var r in results)
            {
                if (r == null) return new HlsOutcome(false, "", "分片下载异常", segIndex, encrypted);
                if (r.Value.Err != null) return new HlsOutcome(false, "", $"分片下载失败：{r.Value.Err}", segIndex, encrypted);
                segMap[r.Value.Url] = r.Value.Local;
                segIndex++;
            }
            if (segIndex == 0) return new HlsOutcome(false, "", "清单中没有分片", 0, encrypted);
            RdLog.Info("hls", $"分片下载完成 {segIndex} 个（encrypted={encrypted}）");
            ReportProgress(merging: true);

            // 3) playlist URI 改写为本地
            var resolved = RewritePlaylist(lines, baseUrl, segMap, keys);
            var localPlaylist = Path.Combine(work, "local.m3u8");
            await File.WriteAllTextAsync(localPlaylist, string.Join("\n", resolved), new UTF8Encoding(false));

            // 4) ffmpeg 合流（分片/密钥全为本地文件；AES 由 crypto 协议解密）
            var outPath = Path.Combine(destDir, Downloader.FileNameFrom(manifestUrl, suggestedName));
            var args = $"-y -allowed_extensions ALL -protocol_whitelist file,crypto " +
                       $"-i \"{localPlaylist}\" -c copy -bsf:a aac_adtstoasc \"{outPath}\"";
            var (exitCode, stderr) = await RunFfmpegAsync(ffmpeg, args, ct);
            if (exitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length == 0)
                return new HlsOutcome(false, "", $"ffmpeg 合流失败 exit={exitCode}: {Tail(stderr, 400)}", segIndex, encrypted);
            RdLog.Info("hls", $"合流完成 {outPath} bytes={new FileInfo(outPath).Length}");
            return new HlsOutcome(true, outPath, null, segIndex, encrypted);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { }
        }
    }

    /// playlist URI 改写（纯函数，供 aestest 单测）：
    /// AES-128 KEY 行的 URI 改指本地密钥；分片行改指本地文件；无法解析的行原样保留。
    public static List<string> RewritePlaylist(
        IReadOnlyList<string> lines, string baseUrl,
        IReadOnlyDictionary<string, string> segMap, IReadOnlyDictionary<string, string> keys)
    {
        var resolved = lines.ToList();
        for (int i = 0; i < resolved.Count; i++)
        {
            var line = resolved[i];
            if (line.StartsWith("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase) &&
                line.Contains("METHOD=AES-128", StringComparison.OrdinalIgnoreCase))
            {
                resolved[i] = Regex.Replace(line, @"URI=""([^""]+)""", m =>
                {
                    var keyUrl = Abs(baseUrl, m.Groups[1].Value);
                    return (keyUrl != null && keys.TryGetValue(keyUrl, out var kp))
                        ? $@"URI=""{kp.Replace('\\', '/')}"""   // playlist URI 里反斜杠会被 ffmpeg 吃掉
                        : m.Value;
                });
                continue;
            }
            if (line.StartsWith('#') || line.Length == 0) continue;
            var segUrl = Abs(baseUrl, line);
            if (segUrl != null && segMap.TryGetValue(segUrl, out var lp))
                resolved[i] = lp.Replace('\\', '/');   // ffmpeg 在 Windows 接受正斜杠绝对路径
        }
        return resolved;
    }

    private static string? PickVariant(string master, string masterUrl, string? wantTier)
    {
        var variants = new List<(int h, string uri)>();
        var arr = master.Split('\n');
        for (int i = 0; i < arr.Length; i++)
        {
            if (!arr[i].StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
            var res = Regex.Match(arr[i], @"RESOLUTION=(\d+)x(\d+)");
            var uri = arr.Skip(i + 1).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#'))?.Trim();
            if (uri == null) continue;
            variants.Add((res.Success ? int.Parse(res.Groups[2].Value) : 0, Abs(masterUrl, uri) ?? uri));
        }
        if (variants.Count == 0) return null;
        if (!string.IsNullOrEmpty(wantTier) && int.TryParse(wantTier.TrimEnd('p'), out var want))
        {
            var match = variants.OrderByDescending(v => v.h).FirstOrDefault(v => v.h >= 0 && v.h <= want);
            if (match.uri != null && match.h >= 0) return match.uri;
        }
        return variants.OrderByDescending(v => v.h).First().uri;   // 默认最高档
    }

    private static string? Abs(string baseUrl, string raw)
    {
        try
        {
            var u = raw.Replace("\\/", "/");
            return u.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? new Uri(u).AbsoluteUri
                : new Uri(new Uri(baseUrl), u).AbsoluteUri;
        }
        catch { return null; }
    }

    private static async Task<Miliu.Probe.StaticResult> StaticProbeFetchText(
        string url, string? referer, CancellationToken ct)
    {
        var sp = new StaticProbe();
        return await sp.FetchViaAsync(url, referer, ct);
    }

    private static async Task<(int exit, string stderr)> RunFfmpegAsync(string ffmpeg, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } throw; }
        return (p.ExitCode, await errTask);
    }

    private static string Tail(string s, int len)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Trim();
        return s.Length <= len ? s : s[^len..];
    }
}

/// 同步直调进度回调：并发分片内部用 Progress<T> 会异步排队/乱序，这里直接汇总字节。
internal sealed class InlineProgress<T> : IProgress<T>
{
    private readonly Action<T> _report;
    public InlineProgress(Action<T> report) => _report = report;
    public void Report(T value) => _report(value);
}
