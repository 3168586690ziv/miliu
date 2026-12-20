// PreviewService.cs — 在线预览（RDPreviewController 等价）：
//   直链 mp4/mov/m4a/mp3 → MediaElement 直接流播（不落盘，对齐 Mac「预览不落盘」语义）；
//   HLS（含 AES-128）→ 随包 ffmpeg 抽前 10 秒解密成临时样本 → 本地播放；DRM 拒绝给可读理由。
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Miliu.Download;
using Miliu.Infra;
using Miliu.Probe;

namespace Miliu.Preview;

public sealed record PreviewPlan(
    bool Ok, string Kind, string? Source, string? Error, bool Encrypted, bool Drm);

public static class PreviewService
{
    /// ffmpeg 不读 Windows 的 WinINET 系统代理；不显式传参会直连 CDN（实测 video.twimg.com 被重置 -10054）。
    /// 这里读取当前用户代理设置（或测试注入的 MILIU_PROXY），生成 ffmpeg 的 HTTP(S) 代理输入参数。
    private static string FfmpegProxyArgs()
    {
        string? proxy = Environment.GetEnvironmentVariable("MILIU_PROXY");
        if (string.IsNullOrWhiteSpace(proxy))
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                var enabled = key?.GetValue("ProxyEnable");
                if (enabled == null || Convert.ToInt64(enabled) == 0) return "";
                var server = key?.GetValue("ProxyServer") as string;
                if (string.IsNullOrWhiteSpace(server)) return "";
                if (server.Contains('='))
                {
                    foreach (var part in server.Split(';'))
                    {
                        var kv = part.Split('=', 2);
                        if (kv.Length == 2 && kv[0] is "http" or "https" && !string.IsNullOrWhiteSpace(kv[1]))
                        { proxy = kv[1]; break; }
                    }
                }
                else proxy = server;
            }
            catch { return ""; }
        }
        if (string.IsNullOrWhiteSpace(proxy)) return "";
        proxy = proxy.Trim();
        if (!Regex.IsMatch(proxy, @"^[a-zA-Z][a-zA-Z0-9+.-]*://")) proxy = "http://" + proxy;
        return $"-http_proxy \"{proxy}\" ";
    }

    public static async Task<PreviewPlan> PrepareAsync(MediaCandidate c, string? referer, CancellationToken ct = default)
    {
        // 判定（RDPreviewEligibility 语义）：DRM/DASH/WebM 拒并给可读理由；直链与 HLS 放行
        if (c.Kind == "Manifest" && c.Ext == "mpd")
            return new PreviewPlan(false, "DASH", null, "DASH 清单暂不支持预览（下载不受影响）", false, c.Drm);
        if (c.Drm)
        {
            return new PreviewPlan(false, "DRM", null, "DRM 保护：此流受版权技术保护（如 FairPlay），不提供预览", false, true);
        }
        if (c.Ext is "m3u8")
        {
            var ffmpeg = HlsDownloader.FfmpegPath;
            if (ffmpeg == null) return new PreviewPlan(false, "hls", null, "ENVIRONMENT：ffmpeg 未就位", c.Encrypted, false);
            var tmp = Path.Combine(AppPaths.TmpDir, "miliu-preview-" + Guid.NewGuid().ToString("N")[..8] + ".mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
            var proxyArgs = FfmpegProxyArgs();
            var args = $"-y -allowed_extensions ALL -protocol_whitelist file,http,https,tcp,tls,crypto,httpproxy " +
                       "-user_agent \"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\" " +
                       (referer != null ? $"-headers \"Referer: {referer}\" " : "") +
                       proxyArgs +
                       $"-i \"{c.Url}\" -t 10 -c copy -movflags +faststart \"{tmp}\"";
            var (exit, err) = await RunFfmpeg(ffmpeg, args, ct);
            if (exit != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                try { File.Delete(tmp); } catch { }
                return new PreviewPlan(false, "hls", null, "HLS 抽样失败：" + Tail(err, 300), c.Encrypted, false);
            }
            return new PreviewPlan(true, "hls-sample", tmp, null, c.Encrypted, false);
        }
        if (MediaExt.IsVideo(c.Ext) || MediaExt.IsAudio(c.Ext))
        {
            // 直链也先抽前 10 秒到本地再播：WPF MediaElement 带不了 Referer/UA，
            // 而 hanime2 这类签名链没 Referer 实测 403（下载/抽帧都靠带 Referer 才通）——直播必挂。
            // 本地样本不受此限；ffmpeg 没就位或抽样失败再退回直播 URL（万一该 CDN 不要 Referer）。
            var ffmpeg = HlsDownloader.FfmpegPath;
            if (ffmpeg != null)
            {
                // 多链逐试（与抽帧同一套排序：带签名优先、**低档位优先**——实测 1080p 主链
                // -c copy 也能 20s 超时，而 480p 链几秒就抽完；预览给用户看内容，低档位足够）
                foreach (var url in ThumbnailService.CandidateUrls(c).Take(4))
                {
                    ct.ThrowIfCancellationRequested();
                    var outExt = MediaExt.IsVideo(c.Ext) ? "mp4" : c.Ext;   // 音频保持原容器（mp3→mp3，-c copy 才合法）
                    var tmp = Path.Combine(AppPaths.TmpDir, "miliu-preview-" + Guid.NewGuid().ToString("N")[..8] + "." + outExt);
                    Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
                    var proxyArgs = FfmpegProxyArgs();
                    var args = $"-y -protocol_whitelist file,http,https,tcp,tls,crypto,httpproxy " +
                               "-user_agent \"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\" " +
                               (referer != null ? $"-headers \"Referer: {referer}\" " : "") +
                               proxyArgs +
                               $"-i \"{url}\" -t 10 -c copy -movflags +faststart \"{tmp}\"";
                    var (exit, err) = await RunFfmpeg(ffmpeg, args, ct, TimeSpan.FromSeconds(8));
                    if (exit == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 100_000)
                        return new PreviewPlan(true, "direct-sample", tmp, null, false, false);
                    try { File.Delete(tmp); } catch { }
                    RdLog.Warn("preview", $"直链抽样失败 exit={exit} :: {Tail(err, 160)} :: {url}");
                }
            }
            return new PreviewPlan(true, "direct", c.Url, null, false, false);
        }
        return new PreviewPlan(false, "unknown", null, "该资源类型不支持预览", false, false);
    }

    private static async Task<(int exit, string stderr)> RunFfmpeg(string ffmpeg, string args, CancellationToken ct, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg, Arguments = args, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        var errTask = p.StandardError.ReadToEndAsync();
        var timeoutTask = Task.Delay(timeout ?? TimeSpan.FromMinutes(3), CancellationToken.None);
        try
        {
            var done = await Task.WhenAny(p.WaitForExitAsync(ct), timeoutTask);
            if (done == timeoutTask)
            {
                RdLog.Warn("preview", $"ffmpeg 超时强杀（{(timeout ?? TimeSpan.FromMinutes(3)).TotalSeconds}s）");
                try { p.Kill(true); } catch { }
                return (-999, "ffmpeg 超时");
            }
            return (p.ExitCode, await errTask);
        }
        catch (OperationCanceledException)
        {
            // 竞速取消也必须杀进程：否则落败的 ffmpeg 会继续下载直到自己结束（残留进程）。
            try { p.Kill(true); } catch { }
            throw;
        }
    }

    private static string Tail(string s, int len)
    {
        s = (s ?? "").Trim();
        return s.Length <= len ? s : s[^len..];
    }

    /// 缩略图（RDThumbnailGenerator 语义）：ffmpeg -ss 3 抽一帧；直链/HLS 都支持；失败返回 null。
    public static Task<string?> GenerateThumbnailAsync(MediaCandidate c, string? referer, CancellationToken ct = default)
        => GenerateThumbnailFromUrlAsync(c.Url, referer, ct);

    /// 按单条 URL 抽帧（多候选回退时逐条调用）。
    /// 加了 -seek_timestamp 与更宽松的协议白名单：实测有些 CDN 需要跟随重定向。
    public static async Task<string?> GenerateThumbnailFromUrlAsync(string url, string? referer, CancellationToken ct = default, int timeoutSec = 12)
    {
        var ffmpeg = HlsDownloader.FfmpegPath;
        if (ffmpeg == null) return null;
        var thumb = Path.Combine(AppPaths.TmpDir, "miliu-thumb-" + Guid.NewGuid().ToString("N")[..8] + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
        var proxyArgs = FfmpegProxyArgs();
        var args = $"-y -ss 3 -protocol_whitelist file,http,https,tcp,tls,crypto,httpproxy " +
                   "-reconnect 1 -reconnect_streamed 1 -reconnect_delay_max 2 " +
                   "-analyzeduration 1000000 -probesize 1000000 " +
                   "-user_agent \"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\" " +
                   (referer != null ? $"-headers \"Referer: {referer}\" " : "") +
                   proxyArgs +
                   $"-i \"{url}\" -an -sn -frames:v 1 -vf scale=320:-2 -update 1 \"{thumb}\"";
        // 单链上限默认 12s（串行回退时代）；并发竞速时调用方放宽到 18s——慢 CDN 有机会出图，
        // 落败链会被首个成功者取消，不会白等满额。-reconnect：CDN 偶发断流自动重试。
        int exit; string err;
        try
        {
            (exit, err) = await RunFfmpeg(ffmpeg, args, ct, TimeSpan.FromSeconds(timeoutSec));
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(thumb); } catch { }
            throw;   // 进程已由 RunFfmpeg 杀掉，清掉临时文件后向上抛
        }
        if (exit == 0 && File.Exists(thumb) && new FileInfo(thumb).Length > 500)
        {
            RdLog.Info("thumb", $"缩略图生成 {new FileInfo(thumb).Length}B :: {url}");
            return thumb;
        }
        RdLog.Warn("thumb", $"缩略图失败 exit={exit} :: {Tail(err, 160)} :: {url}");
        try { File.Delete(thumb); } catch { }
        return null;
    }
}
