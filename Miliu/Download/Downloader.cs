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

public static class Downloader
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseProxy = true,
        SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
    });

    static Downloader()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36");
        Http.Timeout = TimeSpan.FromMinutes(10);
    }

    public static async Task<DownloadOutcome> DownloadToFileAsync(
        string url, string? referer, string destDir, string? suggestedName, CancellationToken ct)
    {
        var d = UrlPolicy.EvaluateTextUrl(url);
        if (!d.Allowed) return new DownloadOutcome(false, 0, "", d.UserMessage);

        Directory.CreateDirectory(destDir);
        var finalName = FileNameFrom(url, suggestedName);
        var target = UniquePath(Path.Combine(destDir, finalName));
        var partPath = target + ".part";

        // HttpClient 路径
        var first = await DownloadViaHttpAsync(url, referer, partPath, ct);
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
        if (!ShouldFallback(first.Error)) return first;
        RdLog.Warn("download", $"HttpClient 失败（{first.Error}），curl 回退 {url}");
        var second = await DownloadViaCurlAsync(url, referer, partPath, ct);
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
        string url, string? referer, string partPath, CancellationToken ct)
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
        string name = suggested ?? "";
        if (string.IsNullOrWhiteSpace(name))
        {
            try
            {
                var u = new Uri(url);
                name = Path.GetFileName(u.AbsolutePath);
            }
            catch { }
            if (string.IsNullOrWhiteSpace(name)) name = "media";
            var qm = Regex.Match(url, @"[?&](?:secure|token|sig)=[^&]*,(\d{9,12})");
            // 文件名不带签名参数
        }
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (clean.Length > 120) clean = clean[..120];
        return clean;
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
