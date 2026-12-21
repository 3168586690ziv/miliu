// HlsDownloader.cs — HLS 分片流式下载 + ffmpeg 合流
//   （移植自 RDStreamPlan / RDStreamDownloadTask 语义：分片自己下载（逐分片过安全策略），
//    playlist URI 改写为本地路径，AES-128 密钥作为独立资源下载并校验 16 字节，
//    解密与合流交给随包 ffmpeg——其网络协议已禁用，与 Mac 版分工一致。）
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Miliu.Infra;
using Miliu.Policy;
using Miliu.Probe;

namespace Miliu.Download;

public sealed record HlsOutcome(bool Ok, string FilePath, string? Error, int Segments, bool Encrypted);

/// 断点状态：只保存稳定分片名签名与各分片期望长度，不保存临时签名 URL/密钥。
internal sealed class HlsResumeState
{
    public int Version { get; set; } = 1;
    public int Segments { get; set; }
    public string Signature { get; set; } = "";
    public long TotalBytes { get; set; }
    public long[]? Lengths { get; set; }
    public string CreatedAt { get; set; } = "";
}

public static class HlsDownloader
{
    public static string? FfmpegPath => AppPaths.FfmpegPath;

    public static async Task<HlsOutcome> DownloadAsync(
        string manifestUrl, string? referer, string destDir, string? suggestedName, string? wantTier, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null, int maxConnections = 8, string? workKeyOverride = null)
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
        Directory.CreateDirectory(destDir);
        var outName = Downloader.FileNameFrom(manifestUrl, suggestedName);
        var outPath = Path.Combine(destDir, outName);
        // 断点目录必须稳定：同一个输出名+同一主机的清单尾路径 → 同一目录；不再用随机 ticks。
        var workKey = !string.IsNullOrWhiteSpace(workKeyOverride) && Regex.IsMatch(workKeyOverride, "^[0-9a-f]{20}$")
            ? workKeyOverride : StableWorkKey(manifestUrl, outName);
        var work = Path.Combine(destDir, ".rip-hls-" + workKey);
        Directory.CreateDirectory(work);
        bool completed = false;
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
            var segRelNames = new List<string>();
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
                            // 续传目录里可能已有上次下载的 key：先移除，确保这次取到的是当前清单对应的最新密钥。
                            try { if (File.Exists(keyPath)) File.Delete(keyPath); } catch { }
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
                segRelNames.Add(StableSegmentName(line));
            }
            if (segUrls.Count == 0) return new HlsOutcome(false, "", "清单中没有分片", 0, encrypted);

            // 顺序编号 + 多路并发；已完整落盘的分片直接复用，未完成 .part 由 Downloader Range 续传。
            var segList = segUrls.Distinct().ToList();
            var results = new (string Url, string Local, string? Err)?[segList.Count];
            var signature = ResumeSignature(segRelNames);
            var allowPreflight = progress != null && Environment.GetEnvironmentVariable("MILIU_HLS_NO_PREFLIGHT") != "1";
            var statePath = Path.Combine(work, "resume.json");
            HlsResumeState? state = allowPreflight ? LoadResumeState(statePath) : null;
            long? totalBytes = null;
            long[]? lengths = null;
            if (state != null && state.Segments == segList.Count && state.Signature == signature
                && state.Lengths is { Length: > 0 } saved && saved.Length == segList.Count && state.TotalBytes > 0)
            {
                totalBytes = state.TotalBytes;
                lengths = saved;
                RdLog.Info("hls", $"发现断点：{segList.Count} 个分片的清单签名一致，复用已保存总大小 {totalBytes.Value} 字节，跳过 HEAD 预检");
            }
            else
            {
                if (state != null)
                {
                    RdLog.Warn("hls", $"旧断点清单已变化（原 {state.Segments} 片 / 现 {segList.Count} 片），清理旧分片缓存重新开始");
                    foreach (var old in Directory.EnumerateFiles(work))
                    {
                        if (Path.GetFileName(old) is "resume.json" or "local.m3u8" or "merged.mp4") File.Delete(old);
                        else if (Path.GetFileName(old).StartsWith("seg-", StringComparison.Ordinal) || Path.GetFileName(old).StartsWith("key-", StringComparison.Ordinal)) File.Delete(old);
                    }
                }
                // 先向服务器预读各分片 Content-Length，拿到整条 HLS 的总字节后再开始下载。
                // 这样大小列从一开始就是稳定的「已下 / 总量」，不会每秒把已下载量误当成总大小。
                if (allowPreflight)
                {
                    progress!.Report(new DownloadProgress(0, null, 0, segList.Count, Preparing: true));
                    var swSize = Stopwatch.StartNew();
                    (totalBytes, lengths) = await ProbeTotalBytesAsync(segList, referer ?? baseUrl, progress, ct);
                    RdLog.Info("hls", totalBytes.HasValue
                        ? $"总量预检完成 {segList.Count} 个分片，总大小 {totalBytes.Value} 字节，耗时 {swSize.ElapsedMilliseconds}ms"
                        : $"总量预检未取得完整 Content-Length（{segList.Count} 个分片，耗时 {swSize.ElapsedMilliseconds}ms），下载期间明确显示为已下载量");
                    if (totalBytes.HasValue && lengths != null)
                        SaveResumeState(statePath, new HlsResumeState
                        {
                            Segments = segList.Count, Signature = signature, TotalBytes = totalBytes.Value, Lengths = lengths,
                            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        });
                }
            }

            // 断点盘点：完整分片必须长度吻合（有服务器长度时）；正好写完但尚未改名的 .part 扶正；
            // 不完整的 .part / 多连接子片保留，Downloader 会从已有字节发 Range 续传。
            maxConnections = Math.Clamp(maxConnections, 2, 16);
            var segBytes = new long[segList.Count];
            var completedSeg = new bool[segList.Count];
            int resumedDone = 0;
            long resumedBytes = 0;
            for (int idx = 0; idx < segList.Count; idx++)
            {
                var name = $"seg-{idx:D6}.ts";
                var target = Path.Combine(work, name);
                var part = target + ".part";
                long? expected = lengths is { Length: > 0 } ls && idx < ls.Length ? ls[idx] : null;
                if (File.Exists(target))
                {
                    var len = new FileInfo(target).Length;
                    if (len > 0 && (expected == null || expected.Value == len))
                    {
                        completedSeg[idx] = true; segBytes[idx] = len; resumedDone++; resumedBytes += len; continue;
                    }
                    try { File.Delete(target); } catch { }
                }
                if (File.Exists(part))
                {
                    var len = new FileInfo(part).Length;
                    if (len > 0 && expected != null && len == expected.Value)
                    {
                        try
                        {
                            File.Move(part, target, true);
                            completedSeg[idx] = true; segBytes[idx] = len; resumedDone++; resumedBytes += len; continue;
                        }
                        catch { }
                    }
                    if (len <= 0 || (expected != null && len > expected.Value)) { try { File.Delete(part); } catch { } }
                }
                // 多连接分片可能留下 .part.p0/.part.p1：只计入初始字节，由 Downloader 自己续传合并。
                foreach (var sub in Directory.EnumerateFiles(work, name + ".part.*"))
                {
                    try { segBytes[idx] += new FileInfo(sub).Length; } catch { }
                }
                resumedBytes += segBytes[idx];
            }
            bool wasResumed = resumedDone > 0 || resumedBytes > 0;
            if (wasResumed)
                RdLog.Info("hls", $"断点续传：复用 {resumedDone}/{segList.Count} 个完整分片，已落盘 {resumedBytes} 字节，待下载 {segList.Count - resumedDone} 个分片");
            else
                RdLog.Info("hls", $"从头下载：{segList.Count} 个分片，总量 {(totalBytes.HasValue ? totalBytes.Value + " 字节" : "未知")}");
            progress?.Report(new DownloadProgress(resumedBytes, totalBytes, resumedDone, segList.Count, Resumed: wasResumed));

            // 分片按小文件分别下载，但界面要看到「已下载多少 / 多快」：把每片的实时字节汇总。
            var progressGate = new object();
            int segDone = resumedDone;
            long lastProgressAt = 0;
            void ReportProgress(bool merging = false, bool force = false)
            {
                lock (progressGate)
                {
                    var now = Environment.TickCount64;
                    if (!force && !merging && now - lastProgressAt < 50) return;
                    lastProgressAt = now;
                    long sum = 0;
                    for (int bi = 0; bi < segBytes.Length; bi++) sum += Volatile.Read(ref segBytes[bi]);
                    progress?.Report(new DownloadProgress(sum, totalBytes, Volatile.Read(ref segDone), segList.Count, merging, Resumed: wasResumed));
                }
            }
            RdLog.Info("hls", $"并行下载 {maxConnections} 路，共 {segList.Count} 个分片（待下载 {segList.Count - resumedDone}）");
            var semaphore = new SemaphoreSlim(maxConnections);
            var tasks = segList.Select(async (segUrl, idx) =>
            {
                if (completedSeg[idx])
                {
                    results[idx] = (segUrl, Path.Combine(work, $"seg-{idx:D6}.ts"), null);
                    return;
                }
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
            ReportProgress(merging: true, force: true);

            // 3) playlist URI 改写为本地
            var resolved = RewritePlaylist(lines, baseUrl, segMap, keys);
            var localPlaylist = Path.Combine(work, "local.m3u8");
            await File.WriteAllTextAsync(localPlaylist, string.Join("\n", resolved), new UTF8Encoding(false));

            // 4) ffmpeg 合流到断点目录里的临时成品：中途失败/断电不会留下半截 .mp4 冒充成品，
            //    全部合流成功后才原子改名到最终路径。
            var mergedPath = Path.Combine(work, "merged.mp4");
            var args = $"-y -allowed_extensions ALL -protocol_whitelist file,crypto " +
                       $"-i \"{localPlaylist}\" -c copy -bsf:a aac_adtstoasc \"{mergedPath}\"";
            var (exitCode, stderr) = await RunFfmpegAsync(ffmpeg, args, ct);
            if (exitCode != 0 || !File.Exists(mergedPath) || new FileInfo(mergedPath).Length == 0)
                return new HlsOutcome(false, "", $"ffmpeg 合流失败 exit={exitCode}: {Tail(stderr, 400)}", segIndex, encrypted);
            File.Move(mergedPath, outPath, overwrite: true);
            completed = true;
            RdLog.Info("hls", $"合流完成 {outPath} bytes={new FileInfo(outPath).Length}");
            return new HlsOutcome(true, outPath, null, segIndex, encrypted);
        }
        finally
        {
            if (completed) { try { Directory.Delete(work, recursive: true); } catch { } }
            else RdLog.Info("hls", $"下载未完成，已保留断点目录 {work}");
        }
    }

    /// 并发 HEAD 预读全部分片的 Content-Length；只收服务器明确返回的长度，30 秒未收齐按未知处理。
    private static async Task<(long? Total, long[]? Lengths)> ProbeTotalBytesAsync(
        List<string> segUrls, string referer, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(30));
        long sum = 0, lastReport = 0;
        int ok = 0, done = 0, unknown = 0;
        var lengths = new long[segUrls.Count];
        var gate = new SemaphoreSlim(64);
        var watch = Stopwatch.StartNew();
        var tasks = segUrls.Select(async (u, index) =>
        {
            try
            {
                await gate.WaitAsync(linked.Token);
                try
                {
                    var len = await Downloader.ProbeContentLengthAsync(u, referer, linked.Token);
                    if (len.HasValue) { lengths[index] = len.Value; Interlocked.Add(ref sum, len.Value); Interlocked.Increment(ref ok); }
                    else Interlocked.Exchange(ref unknown, 1);
                }
                finally { gate.Release(); }
            }
            catch (OperationCanceledException) { Interlocked.Exchange(ref unknown, 1); }
            catch { Interlocked.Exchange(ref unknown, 1); }
            finally
            {
                var n = Interlocked.Increment(ref done);
                var now = Environment.TickCount64;
                if (n == segUrls.Count || now - Interlocked.Read(ref lastReport) >= 100)
                {
                    if (Interlocked.Exchange(ref lastReport, now) != now)
                        progress?.Report(new DownloadProgress(0, null, Volatile.Read(ref done), segUrls.Count, Preparing: true));
                }
            }
        }).ToList();
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
        progress?.Report(new DownloadProgress(0, null, segUrls.Count, segUrls.Count, Preparing: true));
        RdLog.Info("hls", $"HEAD 总大小探测：成功 {Volatile.Read(ref ok)}/{segUrls.Count}，耗时 {watch.ElapsedMilliseconds}ms");
        return Volatile.Read(ref unknown) == 0 && Volatile.Read(ref ok) == segUrls.Count
            ? (Interlocked.Read(ref sum), lengths) : (null, null);
    }

    private static string StableSegmentName(string raw)
    {
        var s = raw.Trim().Replace("\\/", "/");
        var cut = s.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) s = s[..cut];
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1] : s;
    }

    private static string ResumeSignature(List<string> stableNames)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", stableNames)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// 首次下载时算出的断点目录键；任务存档保存它，刷新签名地址后继续复用同一目录。
    public static string StableWorkKey(string manifestUrl, string outName)
    {
        string host = "", tail = "";
        try
        {
            var u = new Uri(manifestUrl);
            host = u.Host.ToLowerInvariant();
            var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            tail = string.Join("/", parts.TakeLast(2));
        }
        catch { }
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(host + "|" + tail + "|" + outName.ToLowerInvariant()));
        return Convert.ToHexString(bytes)[..20].ToLowerInvariant();
    }

    private static HlsResumeState? LoadResumeState(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<HlsResumeState>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    private static void SaveResumeState(string path, HlsResumeState state)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { RdLog.Warn("hls", $"保存断点状态失败（不影响本次下载）: {ex.Message}"); }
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
