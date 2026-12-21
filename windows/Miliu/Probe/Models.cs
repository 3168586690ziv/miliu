// Models.cs — 探测结果模型（对应 Mac 版 DetectedMedia / MultiPageProbeResult 语义子集）
using System.Text.Json.Serialization;

namespace Miliu.Probe;

public enum MediaKind { Video, Audio, Image, Manifest, Unknown }

public sealed record QualityVariant(int Width, int Height, long Bandwidth, string Url);

public sealed class MediaCandidate
{
    public string Url { get; set; } = "";
    public string Kind { get; set; } = "Unknown";      // Video / Audio / Image / Manifest
    public string Ext { get; set; } = "";
    public string Source { get; set; } = "";           // static / dynamic / net / dom
    public List<string> Tiers { get; set; } = new();   // 360p..2160p（仅视频流）
    public List<QualityVariant>? Variants { get; set; }
    public bool Encrypted { get; set; }                // HLS AES-128（METHOD=AES-128）
    public bool Drm { get; set; }                      // DASH ContentProtection / FairPlay
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }
    /// 视频/推文媒体自带的封面图（如 X 的 pbs.twimg.com 缩略图）。有它时缩略图直接加载封面，
    /// 不必先让 ffmpeg 拉整段视频抽帧；失败仍回退到原有抽帧链。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThumbnailUrl { get; set; }
    /// 播放器身份（动态腿注入脚本给的 data-rd-pid，等价 Mac 版 videoFamilyID）：
    /// 同一个 video 元素及其全部 source 共享一个值。跨 CDN 的同一段视频靠它合并，
    /// 只看 URL 形态合不了（实测同一视频的两个 720p 只差域名）。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlayerFamily { get; set; }
    /// 被合并进本行的同族 URL（含各档位与镜像链）。界面上只显示 Url 一行，
    /// 但抽帧 / 下载失败时可换这些链重试——实测主站 1080p 403 而镜像 720p 可抽帧。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FamilyUrls { get; set; }
    /// 列表「画质」列绑定：没有可验证档位时如实显示原始画质，不显示空值/「无选项」。
    [JsonIgnore]
    public string TiersText => Tiers.Count > 0 ? string.Join(" / ", Tiers) : "原始画质";
    /// 列表「摘要」列绑定：本地化类型说明，避免列表摘要栏空白。
    [JsonIgnore]
    public string Summary => Kind switch
    {
        "Video" => string.IsNullOrEmpty(Ext) ? "视频" : $"{Ext.ToUpperInvariant()} 视频",
        "Manifest" => Ext.Equals("mpd", StringComparison.OrdinalIgnoreCase) ? "DASH 清单" : "HLS 流媒体",
        "Image" => string.IsNullOrEmpty(Ext) ? "图片" : $"{Ext.ToUpperInvariant()} 图片",
        "Audio" => string.IsNullOrEmpty(Ext) ? "音频" : $"{Ext.ToUpperInvariant()} 音频",
        _ => string.IsNullOrEmpty(Ext) ? Kind : Ext.ToUpperInvariant(),
    };
}

public sealed class ProbeResult
{
    public string InputUrl { get; set; } = "";
    public string FinalUrl { get; set; } = "";
    public string Status { get; set; } = "";           // OK / BLOCKED / FAILED
    public string? Reason { get; set; }
    public List<MediaCandidate> Candidates { get; set; } = new();
    public double StaticMs { get; set; }
    public double DynamicMs { get; set; }
    public string? Error { get; set; }
    /// 抓取层事实：静态腿是否拿到页面 / 动态腿导航是否成功。
    /// 用于区分「抓取层失败」（两者皆否）与「无候选」（拿到页面但候选 0）——两者此前都记为 FAILED。
    public bool StaticOk { get; set; }
    public bool DynamicOk { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }
}
