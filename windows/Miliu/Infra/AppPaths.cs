// AppPaths.cs — 成品化：把原先写死的 D:\Projects\miliu-windows\... 绝对路径改成按用户环境推导。
// 不修的话，装到别的机器上会：设置静默存不下、下载队列 WAL 抛异常、默认下载目录不存在、
// HLS 下载 / HLS 预览 / 缩略图因找不到 ffmpeg 直接不可用。
using System.IO;

namespace Miliu.Infra;

public static class AppPaths
{
    /// 应用数据目录：%LOCALAPPDATA%\Rip —— 设置、下载队列 WAL、日志都放这里。
    /// 自动化验收可用 RIP_DATA_DIR 指向隔离目录，避免碰到用户正在使用的存档/队列/WebView2 profile。
    public static string DataDir { get; } = ResolveDataDir();

    private static string ResolveDataDir()
    {
        var overridden = Environment.GetEnvironmentVariable("RIP_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overridden)) return Path.GetFullPath(overridden.Trim());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rip");
    }

    public static string PrefsFile => Path.Combine(DataDir, "prefs.json");
    public static string QueueWalFile => Path.Combine(DataDir, "queue.wal");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string TmpDir => Path.Combine(DataDir, "tmp");           // ffmpeg 预览样本 / 缩略图 / curl 临时文件
    public static string ThumbCacheDir => Path.Combine(DataDir, "thumbs"); // 缩略图磁盘缓存（复探同一页秒出）
    public static string Wv2DataDir => Path.Combine(DataDir, "wv2data");   // WebView2 探测用的 UserDataFolder

    /// 默认下载目录：%USERPROFILE%\Downloads\Rip
    public static string DefaultDownloadDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Rip");

    /// 随包分发的 ffmpeg（成品放在 exe 同目录）；找不到再兜底开发机路径，保证开发机照常可用。
    public static string? FfmpegPath
    {
        get
        {
            var beside = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(beside)) return beside;
            var dev = @"D:\Projects\miliu-windows\tools\ffmpeg.exe";
            if (File.Exists(dev)) return dev;
            return null;
        }
    }
}
