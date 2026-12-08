// QualityFamily.cs — 同族画质变体判据（逐字移植 Mac 版 RDSameQualityVariantFamily 语义）
//   目的：同一段视频的不同画质（…/480x852/a.mp4、…/720x1280/a.mp4）在列表里只占一行，
//   档位仍在「画质档位」下拉里选。Mac 版第 34 轮实现，Windows 版此前完全缺失。
using System.Text.RegularExpressions;
using IO = System.IO;

namespace Miliu.Probe;

public static class QualityFamily
{
    private static readonly HashSet<string> ManifestExts = new(StringComparer.OrdinalIgnoreCase)
        { "m3u8", "mpd" };

    public static bool IsManifestExt(string ext) => ManifestExts.Contains(ext);

    /// 路径分段（去掉查询串与空段）
    public static List<string> Segments(Uri u)
    {
        var segs = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segs.Count > 0)
        {
            var last = segs[^1];
            var dot = last.LastIndexOf('.');
            if (dot > 0) segs[^1] = last[..dot];   // 末段去扩展名，便于逐段比较
        }
        return segs;
    }

    /// 分辨率形态：720x1280 / 1280X720（3–4 位纯数字 × 3–4 位纯数字）
    /// w/h 按原样返回，档位判定由调用方取短边（竖屏 720x1280 的高度是 720 不是 1280）。
    public static bool TryResolutionToken(string token, out int w, out int h)
    {
        w = h = 0;
        if (string.IsNullOrEmpty(token) || token.Length > 12) return false;
        var parts = token.Split('x', 'X', '\u00d7');
        if (parts.Length == 2)
        {
            if (parts[0].Length is < 3 or > 4 || parts[1].Length is < 3 or > 4) return false;
            if (!int.TryParse(parts[0], out w) || !int.TryParse(parts[1], out h)) return false;
            return w > 0 && h > 0;
        }
        // 480p / 720p / 1080p / 2160p 这类档位后缀：直接给高度
        if (token.Length is >= 3 and <= 5 && (token[^1] is 'p' or 'P'))
        {
            var num = token[..^1];
            if (int.TryParse(num, out var v) && v > 0)
            {
                h = v;
                w = (int)Math.Round(v * 16.0 / 9.0);
                return true;
            }
        }
        return false;
    }

    /// 文件名主干（去扩展名后去掉分辨率后缀）：a-720p → a；再与 b-1080p 的 a 比较
    public static bool TryStemWithResolution(string stem, out string baseName, out int w, out int h)
    {
        baseName = "";
        w = h = 0;
        var m = Regex.Match(stem, @"^(?<base>.+?)[-_](?<res>\d{3,4}p)$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        baseName = m.Groups["base"].Value;
        return TryResolutionToken(m.Groups["res"].Value, out w, out h);
    }

    /// 同族判定：同 host + 共同路径前缀 ≥1 段 + 第一处不同分量是分辨率形态
    public static bool Same(Uri a, Uri b)
    {
        if (string.IsNullOrEmpty(a.Host) || string.IsNullOrEmpty(b.Host)) return false;
        if (!string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)) return false;

        var extA = IO.Path.GetExtension(a.AbsolutePath).TrimStart('.').ToLowerInvariant();
        var extB = IO.Path.GetExtension(b.AbsolutePath).TrimStart('.').ToLowerInvariant();
        if (extA.Length == 0 || extB.Length == 0) return false;

        // 原始路径分段（含扩展名）用于「路径完全相同」的判定，
        // 去扩展名的分段用于逐段比较——否则 index.m3u8 与 index.mp4 会被当成同一条路径。
        var rawA = a.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var rawB = b.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawA.Length == rawB.Length && rawA.SequenceEqual(rawB, StringComparer.Ordinal)) return false;

        var sa = Segments(a);
        var sb = Segments(b);
        if (sa.Count == 0 || sb.Count == 0) return false;

        int common = 0;
        while (common < Math.Min(sa.Count, sb.Count) && sa[common] == sb[common]) common++;

        // 清单与直链同族（同一媒体 ID 下的两种交付形式）：目录相同、仅扩展名不同
        if (common == sa.Count && common == sb.Count && IsManifestExt(extA) != IsManifestExt(extB)) return true;
        if (common == 0) return false;                                // 共同前缀为空：不同视频
        if (common >= sa.Count || common >= sb.Count) return false;   // 前缀关系：不是变体
        if (!string.Equals(extA, extB, StringComparison.OrdinalIgnoreCase)) return false;  // 画质变体要求扩展名一致

        var ta = sa[common];
        var tb = sb[common];
        if (TryResolutionToken(ta, out _, out _) && TryResolutionToken(tb, out _, out _)) return true;

        // 末段文件名型分辨率后缀（a-720p.mp4 / a-1080p.mp4）
        if (common == sa.Count - 1 && common == sb.Count - 1)
        {
            if (TryStemWithResolution(ta, out var baseA, out _, out _) &&
                TryStemWithResolution(tb, out var baseB, out _, out _) &&
                baseA.Length > 0 && string.Equals(baseA, baseB, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// 跨 CDN 镜像判据（保守）：同一媒体的不同 CDN 域名，文件名主干与目录结构完全一致。
    /// 实测 hanime2 这类站点：同一段视频的 720p 在多个镜像域名下同名同路径，
    /// 只差 host。判据要求「末段文件名完全相同」+「路径对称（段数相同）」+「档位相同」，
    /// 三条同时成立才合并 —— 避免把不同站的同名文件误并。
    public static bool SameMirror(MediaCandidate a, MediaCandidate b)
    {
        if (a.Kind == "Image" || b.Kind == "Image") return false;
        if (!Uri.TryCreate(a.Url, UriKind.Absolute, out var ua)) return false;
        if (!Uri.TryCreate(b.Url, UriKind.Absolute, out var ub)) return false;
        if (string.Equals(ua.Host, ub.Host, StringComparison.OrdinalIgnoreCase)) return false;  // 同 host 走 Same()

        var sa = ua.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var sb = ub.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (sa.Length == 0 || sa.Length != sb.Length) return false;          // 结构必须对称
        if (!string.Equals(sa[^1], sb[^1], StringComparison.OrdinalIgnoreCase)) return false;  // 末段文件名必须完全相同

        // 档位必须一致且非空（档位是「这是同一段视频」的佐证，不是猜的）
        var ta = a.Tiers.Count > 0 ? a.Tiers : (TierFromUrl(a.Url) is { } t1 ? new List<string> { t1 } : new());
        var tb = b.Tiers.Count > 0 ? b.Tiers : (TierFromUrl(b.Url) is { } t2 ? new List<string> { t2 } : new());
        if (ta.Count == 0 || tb.Count == 0) return false;
        return ta.Intersect(tb, StringComparer.Ordinal).Any();
    }

    /// 从 URL 推测画质档位（360p / 480p / 720p…），
    /// 只认分辨率分量与文件名后缀，不伪造标准档。
    /// 竖屏 720x1280 的高度是短边 720，所以取 min(w,h)。
    public static string? TierFromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        foreach (var seg in Segments(u))
        {
            if (TryResolutionToken(seg, out var w, out var h))
            {
                var t = TierOf(Math.Min(w, h));
                if (t != null) return t;
            }
            if (TryStemWithResolution(seg, out _, out var w2, out var h2))
            {
                var t = TierOf(Math.Min(w2, h2));
                if (t != null) return t;
            }
        }
        return null;
    }

    /// 高度 → 档位名（360p/480p/720p/1080p/1440p/2160p；非标准档返回 null，不伪造）
    /// 容差 48px（对齐 Mac 版：短边 568 距 480 偏 88 > 48 → 不生成档位）
    public static string? TierOf(int height)
    {
        if (height <= 0) return null;
        if (height >= 2100) return "2160p";
        if (height >= 1400) return "1440p";
        if (height >= 1040) return "1080p";
        if (height >= 700) return "720p";
        if (height >= 440) return "480p";
        if (height >= 330) return "360p";
        return null;
    }
}
