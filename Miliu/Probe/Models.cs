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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }
}
