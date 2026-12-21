// Downloader.cs — 下载链 MVP（移植自 DownloadManager.m 的单连接路径 + RDCurlFallbackBackend 语义）
//   完整版（断点续传/多连接/WAL 队列）在 M2 后续轮次补齐。
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Miliu.Infra;
using Miliu.Policy;

namespace Miliu.Download;

public sealed record DownloadOutcome(bool Ok, long Bytes, string FilePath, string? Error, string Backend = "http");

/// 统一进度：BytesDone/BytesTotal 用于实时体积与速率；ItemsDone/ItemsTotal 用于 HLS 分片百分比。
/// Merging=true 表示分片全部落盘、ffmpeg 正在合流（此时不再按网络速率展示）。
/// Preparing=true 表示 HLS 正在预读各分片 Content-Length 计算下载总量（下载尚未开始）；Resumed=true 表示复用已有断点。
public sealed record DownloadProgress(long BytesDone, long? BytesTotal, int ItemsDone = 0, int ItemsTotal = 0, bool Merging = false, bool Preparing = false, bool Resumed = false);

public static class Downloader
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = true,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
        CheckCertificateRevocationList = true,   // 平台层吊销检查（.NET 默认 false → 已吊销证书曾被放行）
        ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
        {
            var ok = Miliu.Policy.TlsTrust.Validate(cert, chain, errors, out var verdict, out var reason);
            if (!ok && verdict != TlsVerdict.Trust)
                RdLog.Warn("tls", $"证书拒绝 verdict={verdict} :: {reason}");
            return ok;
        },
    });

    static Downloader()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
        Http.Timeout = TimeSpan.FromMinutes(10);
    }

    /// 空间预检（Mac 版语义：本批在途总量 + 保底水位 1GB，拒绝理由带具体数字）。
    public static DownloadOutcome? SpacePrecheck(string destDir, long inFlightBytes)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destDir))!);
            var free = drive.AvailableFreeSpace;
            var need = inFlightBytes + 1024L * 1024 * 1024;   // 保底水位 1GB
            if (free < need)
                return new DownloadOutcome(false, 0, "",
                    $"目标卷剩余空间不足：剩余 {free / 1024 / 1024}MB，本批在途需 {inFlightBytes / 1024 / 1024}MB + 保底 1024MB");
            return null;
        }
        catch { return null; }   // 判不了空间不阻塞下载
    }

    public static async Task<DownloadOutcome> DownloadToFileAsync(
        string url, string? referer, string destDir, string? suggestedName, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null, int connections = 4)
    {
        // 空间预检在入队前由调用方执行（携带本批在途总量）；此处兜底单任务水位
        var spaceIssue = SpacePrecheck(destDir, 0);
        if (spaceIssue != null) return spaceIssue;
        // 多连接（性能档语义：省电 2 / 标准 20，对齐 Mac 版 AdaptiveTransferScheduler）：
        // 大文件 + 服务器支持 Range 才分片；其余走单连接。
        if (connections >= 2)
        {
            var multi = await DownloadMultiAsync(url, referer, destDir, suggestedName, connections, ct, progress);
            if (multi != null) return multi;
        }
        return await DownloadSingleAsync(url, referer, destDir, suggestedName, ct, progress);
    }

    /// 返回 null = 服务器不支持多连接（无 Content-Length / 不支持 Range / 文件太小）。
    private static async Task<DownloadOutcome?> DownloadMultiAsync(
        string url, string? referer, string destDir, string? suggestedName, int connections, CancellationToken ct,
        IProgress<DownloadProgress>? progress)
    {
        // Range 探测：bytes=0-0 → 206 + Content-Range total
        var d = UrlPolicy.EvaluateTextUrl(url);
        if (!d.Allowed) return new DownloadOutcome(false, 0, "", d.UserMessage);
        long? total = null;
        Uri current = new(url);
        try
        {
            using var probe = new HttpRequestMessage(HttpMethod.Get, current);
            if (!string.IsNullOrEmpty(referer)) probe.Headers.TryAddWithoutValidation("Referer", referer);
            probe.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
            using var resp = await Http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode == 206)
            {
                var cr = resp.Content.Headers.ContentRange;
                if (cr?.HasLength == true && cr.Length > 8 * 1024 * 1024)
                    total = cr.Length;
                else if (cr?.HasRange == true && cr.From.HasValue && cr.To.HasValue && cr.Length == null)
                {
                    // Content-Range: bytes 0-0/N → N
                    var m = Regex.Match(cr.ToString(), @"/(\d+)$");
                    if (m.Success && long.Parse(m.Groups[1].Value) > 8 * 1024 * 1024)
                        total = long.Parse(m.Groups[1].Value);
                }
            }
            else if ((int)resp.StatusCode == 200)
            {
                var cl = resp.Content.Headers.ContentLength;
                if (cl.HasValue && cl.Value > 8 * 1024 * 1024)
                    total = cl.Value;   // 有的服务器忽略 Range 仍给 200+长度：可分片（分段重下整段）
            }
        }
        catch (Exception ex)
        {
            RdLog.Warn("download", $"多连接探测失败（{ex.InnerException?.Message ?? ex.Message}），改单连接");
            return null;
        }
        if (total == null) return null;

        Directory.CreateDirectory(destDir);
        var finalName = FileNameFrom(url, suggestedName);
        var target = UniquePath(Path.Combine(destDir, finalName));
        var partPath = target + ".part";

        // 切片（20 连接时每片 ≥ 1MB）
        int n = (int)Math.Min(connections, Math.Max(2, total.Value / (1024 * 1024)));
        n = Math.Max(2, Math.Min(n, connections));
        var segLen = total.Value / n;
        var bounds = new (long From, long To)[n];
        for (int i = 0; i < n; i++)
        {
            var from = (long)i * segLen;
            var to = i == n - 1 ? total.Value - 1 : from + segLen - 1;
            bounds[i] = (from, to);
        }
        var partFiles = bounds.Select((_, i) => $"{partPath}.p{i}").ToArray();
        var done = new long[n];
        for (int i = 0; i < n; i++)
            if (File.Exists(partFiles[i])) done[i] = Math.Min(new FileInfo(partFiles[i]).Length, bounds[i].To - bounds[i].From + 1);
        var overall = new ProgressInfoGate(progress, total, done.Any(v => v > 0));
        if (done.Any(v => v > 0)) overall.Report(done.Sum());
        RdLog.Info("download", $"多连接 {n} 路 total={total.Value}");

        var failures = 0;
        await Task.WhenAll(bounds.Select(async (b, i) =>
        {
            try
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    var have = File.Exists(partFiles[i]) ? new FileInfo(partFiles[i]).Length : 0;
                    var need = b.To - b.From + 1;
                    if (have >= need) break;
                    using var req = new HttpRequestMessage(HttpMethod.Get, current);
                    if (!string.IsNullOrEmpty(referer)) req.Headers.TryAddWithoutValidation("Referer", referer);
                    req.Headers.TryAddWithoutValidation("Range", $"bytes={b.From + have}-{b.To}");
                    using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    if ((int)resp.StatusCode != 206) { if (attempt == 3) throw new IOException($"分片 {i} 非 206: {(int)resp.StatusCode}"); continue; }
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(partFiles[i], have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
                    var buf = new byte[128 * 1024];
                    int rn;
                    while ((rn = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, rn), ct);
                        done[i] += rn;
                        overall.Report(done.Select((v, j) => v).Sum());
                    }
                    if (new FileInfo(partFiles[i]).Length >= need) break;
                }
                if (new FileInfo(partFiles[i]).Length < b.To - b.From + 1)
                    throw new IOException($"分片 {i} 未完成");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failures);
                RdLog.Warn("download", $"分片 {i} 失败: {ex.Message}");
            }
        })).ContinueWith(t => { }, ct);

        if (failures > 0)
        {
            foreach (var pf in partFiles) try { File.Delete(pf); } catch { }
            return null;   // 回退单连接
        }
        // 合并分片
        await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
        {
            foreach (var pf in partFiles)
            {
                await using var src = File.OpenRead(pf);
                await src.CopyToAsync(dst, 128 * 1024, ct);
            }
        }
        foreach (var pf in partFiles) try { File.Delete(pf); } catch { }
        overall.Report(total.Value);
        var sig = SignatureCheck(partPath, finalName);
        if (sig != null) { try { File.Delete(partPath); } catch { } return new DownloadOutcome(false, total.Value, "", "伪媒体：" + sig, "multi"); }
        File.Move(partPath, target);
        RdLog.Info("download", $"多连接下载完成 {total.Value} 字节 -> {target}");
        return new DownloadOutcome(true, total.Value, target, null, "multi");
    }

    private sealed class ProgressInfoGate
    {
        private readonly IProgress<DownloadProgress>? _p;
        private readonly long? _total;
        private readonly bool _resumed;
        private readonly object _gate = new();
        private long _lastAt;
        public ProgressInfoGate(IProgress<DownloadProgress>? p, long? total, bool resumed = false) { _p = p; _total = total; _resumed = resumed; }
        /// 20 路并发每读 128KB 就投递一次 UI 会制造数千次无意义刷新；50ms 合并一次，终值必达。
        public void Report(long done)
        {
            bool send;
            lock (_gate)
            {
                var now = Environment.TickCount64;
                send = done >= _total || now - _lastAt >= 50;
                if (send) _lastAt = now;
            }
            if (send) _p?.Report(new DownloadProgress(done, _total, Resumed: _resumed));
        }
    }

    public static async Task<DownloadOutcome> DownloadSingleAsync(
        string url, string? referer, string destDir, string? suggestedName, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null)
    {
        var d = UrlPolicy.EvaluateTextUrl(url);
        if (!d.Allowed) return new DownloadOutcome(false, 0, "", d.UserMessage);

        Directory.CreateDirectory(destDir);
        var finalName = FileNameFrom(url, suggestedName);
        var target = UniquePath(Path.Combine(destDir, finalName));
        var partPath = target + ".part";

        // HttpClient 路径
        var first = await DownloadViaHttpAsync(url, referer, partPath, ct, progress);
        if (first.Ok)
        {
            var sig = SignatureCheck(partPath, finalName);
            if (sig != null)   // 伪媒体：HTTP 200 但内容不是预期容器（Mac 版失败诊断第 7 类）
            {
                try { File.Delete(partPath); } catch { }
                return new DownloadOutcome(false, first.Bytes, "", "伪媒体：" + sig);
            }
            File.Move(partPath, target);
            return first with { FilePath = target };
        }
        // curl 回退（传输失败 / 403 / 429 / 503）
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (!ShouldFallback(first.Error)) return first;
        RdLog.Warn("download", $"HttpClient 失败（{first.Error}），curl 回退 {url}");
        var second = await DownloadViaCurlAsync(url, referer, partPath, ct);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (second.Ok)
        {
            var sig2 = SignatureCheck(partPath, finalName);
            if (sig2 != null)
            {
                try { File.Delete(partPath); } catch { }
                return new DownloadOutcome(false, second.Bytes, "", "伪媒体：" + sig2);
            }
            File.Move(partPath, target);
            return second with { FilePath = target };
        }
        try { File.Delete(partPath); } catch { }
        return first;   // 保留原始失败原因
    }

    /// HLS 分片元数据预检：只发 HEAD 读服务器 Content-Length，不下载分片正文。
    /// 返回 null 表示服务器没给可信长度，调用方必须显示总量未知，不能猜测。
    internal static async Task<long?> ProbeContentLengthAsync(string url, string? referer, CancellationToken ct)
    {
        try
        {
            if (!UrlPolicy.EvaluateTextUrl(url).Allowed) return null;
            using var req = new HttpRequestMessage(HttpMethod.Head, new Uri(url));
            if (!string.IsNullOrEmpty(referer)) req.Headers.TryAddWithoutValidation("Referer", referer);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var len = resp.Content.Headers.ContentLength;
            return len is >= 0 ? len.Value : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// 期望容器签名校验：mp4/m4v/mov→ftyp；webm/mkv→EBML；m3u8→#EXTM3U。
    /// 返回 null = 通过；否则返回描述（不假装成功）。
    private static string? SignatureCheck(string path, string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        string? expected = ext switch
        {
            "mp4" or "m4v" or "mov" or "m4s" => "mp4",
            "webm" or "mkv" => "ebml",
            "m3u8" => "m3u8",
            "flac" => "flac",
            "mp3" or "m4a" or "aac" => "audio",
            _ => null,   // 无法判定容器的扩展名不强校验
        };
        if (expected == null) return null;
        try
        {
            using var fs = File.OpenRead(path);
            var b = new byte[16];
            var n = fs.Read(b, 0, b.Length);
            if (n < 4) return $"文件过小（{n} 字节）";
            switch (expected)
            {
                case "mp4":
                    if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p') return null;
                    break;
                case "ebml":
                    if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return null;
                    break;
                case "m3u8":
                    if (System.Text.Encoding.UTF8.GetString(b, 0, 7) == "#EXTM3U") return null;
                    break;
                case "flac":
                    if (b[0] == 'f' && b[1] == 'L' && b[2] == 'a' && b[3] == 'C') return null;
                    break;
                case "audio":
                    if ((b[0] == 'I' && b[1] == 'D' && b[2] == '3') ||
                        (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) ||
                        (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')) return null;
                    break;
            }
            return $"文件头不是 {expected}（{Convert.ToHexString(b, 0, 8)}）";
        }
        catch (Exception ex)
        {
            return "签名校验失败: " + ex.Message;
        }
    }

    private static bool ShouldFallback(string? err) => err != null &&
        (err.StartsWith("传输失败", StringComparison.Ordinal) ||
         Regex.IsMatch(err, @"HTTP (403|429|503)\b"));

    private static async Task<DownloadOutcome> DownloadViaHttpAsync(
        string url, string? referer, string partPath, CancellationToken ct,
        IProgress<DownloadProgress>? progress = null)
    {
        var current = new Uri(url);
        for (int hop = 0; hop < 8; hop++)
        {
            var d = UrlPolicy.EvaluateTextUrl(current.AbsoluteUri);
            if (!d.Allowed) return new DownloadOutcome(false, 0, partPath, d.UserMessage);
            var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                if (!string.IsNullOrEmpty(referer))
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                if (existing > 0)
                    req.Headers.TryAddWithoutValidation("Range", $"bytes={existing}-");   // 断点续传
                resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                var inner = ex.InnerException?.Message ?? ex.Message;
                RdLog.Warn("download", $"HttpClient 传输失败 {current.AbsoluteUri} :: {inner}");
                return new DownloadOutcome(false, 0, partPath, "传输失败: " + inner);
            }
            using (resp)
            {
                if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var loc = resp.Headers.Location;
                    if (loc == null) return new DownloadOutcome(false, 0, partPath, $"重定向 {hop + 1} 缺少 Location");
                    var target = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                    var rd = UrlPolicy.EvaluateRedirect(target, current);
                    if (!rd.Allowed) return new DownloadOutcome(false, 0, partPath, rd.UserMessage);
                    current = target;
                    continue;
                }
                if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 206)
                    return new DownloadOutcome(false, 0, partPath, $"HTTP {(int)resp.StatusCode} {resp.StatusCode}");
                var resumed = (int)resp.StatusCode == 206 && existing > 0;
                if ((int)resp.StatusCode == 200 && existing > 0)
                    resumed = false;   // 服务器不支持续传：从头重来
                if (!resumed) existing = 0;

                long? expected = resp.Content.Headers.ContentLength;
                long written = 0;
                if (progress != null && existing > 0)
                    progress.Report(new DownloadProgress(existing, expected.HasValue ? expected.Value + existing : null, Resumed: true));
                try
                {
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                    await using (var dst = new FileStream(partPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                    {
                        var buf = new byte[256 * 1024];
                        int n;
                        while ((n = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
                        {
                            await dst.WriteAsync(buf.AsMemory(0, n), ct);
                            written += n;
                            if (progress != null && (written & 0x3FFFFF) == 0)   // 每 4MB 报一次
                                progress.Report(new DownloadProgress(existing + written, expected.HasValue ? expected.Value + existing : (long?)null, Resumed: existing > 0));
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // 读流中断（EOF/连接重置）：按传输失败回退，保留已写字节供续传
                    var inner = ex.InnerException?.Message ?? ex.Message;
                    RdLog.Warn("download", $"读流中断 {current.AbsoluteUri} :: {inner}（已写 {written}）");
                    return new DownloadOutcome(false, existing + written, partPath, "传输失败: " + inner);
                }
                var total = existing + written;
                // 完整性校验：Content-Length 已知时必须一致（206 的长度是剩余部分）
                if (expected.HasValue && expected.Value != (resumed ? written : total))
                {
                    RdLog.Warn("download", $"完整性校验失败 期望 {expected.Value} 实际 {(resumed ? written : total)}");
                    return new DownloadOutcome(false, total, partPath, $"完整性校验失败：期望 {expected.Value} 字节，实际 {(resumed ? written : total)}");
                }
                RdLog.Info("download", $"下载完成 backend=http bytes={total}{(resumed ? " (续传)" : "")} -> {partPath}");
                return new DownloadOutcome(true, total, partPath, null, "http");
            }
        }
        return new DownloadOutcome(false, 0, partPath, "重定向超过 8 跳");
    }

    private static async Task<DownloadOutcome> DownloadViaCurlAsync(
        string url, string? referer, string partPath, CancellationToken ct)
    {
        var proxyArg = GetCurlProxyArg();
        var current = new Uri(url);
        for (int hop = 0; hop < 8; hop++)
        {
            // 逐跳重定向（无 -L）：Location 经 EvaluateRedirect 过安全策略，杜绝绕过边界
            var hdrFile = Path.Combine(Path.GetDirectoryName(partPath)!, $"curlhdr-{Guid.NewGuid():N}.txt");
            var args = $"-sS -m 600 {proxyArg}-A \"{CurlUa}\" " +
                       (referer != null ? $"-e \"{referer}\" " : "") +
                       $"-D \"{hdrFile}\" -o \"{partPath}\" \"{current.AbsoluteUri}\"";
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "curl.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                Arguments = args,
            };
            using var p = Process.Start(psi)!;
            var errTask = p.StandardError.ReadToEndAsync();
            try { await p.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } throw; }
            var err = await errTask;
            var size = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            var statusLine = File.Exists(hdrFile)
                ? (File.ReadLines(hdrFile).FirstOrDefault(l => l.StartsWith("HTTP/")) ?? "")
                : "";
            var mStatus = Regex.Match(statusLine, @"HTTP/[0-9.]+\s+(\d{3})");
            int status = mStatus.Success ? int.Parse(mStatus.Groups[1].Value) : 0;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var loc = File.Exists(hdrFile)
                    ? File.ReadAllLines(hdrFile)
                        .Where(l => l.StartsWith("Location:", StringComparison.OrdinalIgnoreCase))
                        .Select(l => l.Substring(9).Trim()).FirstOrDefault()
                    : null;
                try { File.Delete(hdrFile); } catch { }
                if (loc == null) return new DownloadOutcome(false, 0, partPath, $"重定向 {hop + 1} 缺少 Location");
                var target = Uri.IsWellFormedUriString(loc, UriKind.Absolute) ? new Uri(loc) : new Uri(current, loc);
                var rd = UrlPolicy.EvaluateRedirect(target, current);
                if (!rd.Allowed) return new DownloadOutcome(false, 0, partPath, rd.UserMessage);
                current = target;
                continue;
            }
            try { File.Delete(hdrFile); } catch { }
            if (status != 0 && (status < 200 || status >= 300))
                return new DownloadOutcome(false, size, partPath, $"HTTP {status}");
            if (p.ExitCode != 0 || size == 0)
                return new DownloadOutcome(false, size, partPath, $"curl 传输失败 exit={p.ExitCode} {err?.Trim()}");
            RdLog.Info("download", $"下载完成 backend=curl bytes={size} -> {partPath}");
            return new DownloadOutcome(true, size, partPath, null, "curl");
        }
        return new DownloadOutcome(false, 0, partPath, "重定向超过 8 跳");
    }

    private static string GetCurlProxyArg()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key?.GetValue("ProxyEnable") is int i && i == 0) return "";
            if (key?.GetValue("ProxyEnable") is long l && l == 0) return "";
            if (key?.GetValue("ProxyServer") is string server && !string.IsNullOrWhiteSpace(server))
                return $"-x http://{server.Split(';')[0].Split('=').Last()} ";
        }
        catch { }
        return "";
    }

    private static string CurlUa =>
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static string FileNameFrom(string url, string? suggested)
    {
        string raw = suggested?.Trim() ?? "";
        if (raw.Length == 0)
        {
            try
            {
                var u = new Uri(url);
                raw = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath));
            }
            catch { }
            if (string.IsNullOrWhiteSpace(raw)) raw = "media";
            // AbsolutePath 已去掉签名查询串；文件名不带签名参数。
        }

        // 关键：先把扩展名从「标题 + 后缀」里拆出来，再截断标题主体。
        // 旧实现先截整串 120 字符：长推文标题会把末尾 .mp4 一起截掉，实际内容是 MP4 却没有后缀，
        // Windows 按未知类型打开像乱码，手动补 .mp4 才能播（2026-12-21 真实用户反馈）。
        string ext = "";
        int dot = raw.LastIndexOf('.');
        if (dot > 0 && dot < raw.Length - 1)
        {
            var tail = raw[(dot + 1)..];
            if (tail.Length is >= 1 and <= 8 && tail.All(c => c < 128 && char.IsLetterOrDigit(c)))
            {
                ext = "." + tail.ToLowerInvariant();
                raw = raw[..dot];
            }
        }

        var invalid = Path.GetInvalidFileNameChars();
        var stem = new string(raw.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (stem.Length == 0) stem = "media";
        if (Regex.IsMatch(stem, @"^(?i:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$")) stem = "_" + stem;
        // 120 字符预算包含扩展名；至少给主体留 1 个字符。截断后再清一次尾部点/空格，防止 Windows 吞后缀。
        int maxStem = Math.Max(1, 120 - ext.Length);
        if (stem.Length > maxStem) stem = stem[..maxStem].TrimEnd('.', ' ');
        if (stem.Length == 0) stem = "media";
        return stem + ext;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; i < 1000; i++)
        {
            var cand = Path.Combine(dir, $"{stem}({i}){ext}");
            if (!File.Exists(cand)) return cand;
        }
        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }
}
