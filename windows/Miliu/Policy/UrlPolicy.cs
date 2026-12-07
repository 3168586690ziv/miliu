// UrlPolicy.cs — 模块 17｜URL 安全策略（逐字移植自 src/Features/ResourceDetector/URLPolicy.m）
using Microsoft.Win32;
using System.Text.RegularExpressions;
using Miliu.Infra;

namespace Miliu.Policy;

public enum UrlVerdict
{
    Allowed,
    BlockedScheme,          // 仅允许 http/https（含 file://）
    BlockedCustomScheme,    // 不支持的自定义协议 / 无法解析
    BlockedLoopback,
    BlockedPrivate,
    BlockedLinkLocal,
    BlockedManagement,
    BlockedReserved,
    BlockedDNSTimeout,
    BlockedDNSError,
    BlockedDNSBusy,
}

public sealed record UrlDecision(bool Allowed, UrlVerdict Verdict, string UserMessage)
{
    public static UrlDecision Allow() => new(true, UrlVerdict.Allowed, "");
    public static UrlDecision Block(UrlVerdict v, string msg) => new(false, v, msg);
}

public static class UrlPolicyMessages
{
    public static string For(UrlVerdict v) => v switch
    {
        UrlVerdict.BlockedScheme      => "地址被安全策略阻止：仅允许 http/https 协议",
        UrlVerdict.BlockedCustomScheme=> "地址被安全策略阻止：不支持的自定义协议",
        UrlVerdict.BlockedLoopback    => "地址被安全策略阻止：本地回环地址不可探测",
        UrlVerdict.BlockedPrivate     => "地址被安全策略阻止：私网地址不可探测",
        UrlVerdict.BlockedLinkLocal   => "地址被安全策略阻止：链路本地地址不可探测",
        UrlVerdict.BlockedManagement  => "地址被安全策略阻止：本机管理地址不可探测",
        UrlVerdict.BlockedReserved    => "地址被安全策略阻止：保留/无效地址不可探测",
        UrlVerdict.BlockedDNSTimeout  => "DNS 解析超时：网络波动或 DNS 服务暂时不可用，稍后重试可能恢复",
        UrlVerdict.BlockedDNSError    => "DNS 解析失败：域名不存在或无法解析",
        UrlVerdict.BlockedDNSBusy     => "DNS 校验暂时繁忙，请稍后重试",
        _ => "地址被安全策略阻止",
    };
}

public static class UrlPolicy
{
    // ---- 系统代理与 fake-ip（第 39 轮语义）----
    private static readonly object Gate = new();
    private static bool? _override;
    private static bool _cached;
    private static DateTime _cachedAt;

    /// 198.18.0.0/15：RFC 2544 保留段，同时是 Clash 等代理 fake-ip 的默认段。
    public static bool IsProxyFakeIpRange(string ip)
    {
        if (string.IsNullOrEmpty(ip)) return false;
        var cat = IpPolicy.CategoryForIpString(ip);
        if (cat != IpCategory.Reserved) return false;
        var parts = ip.Split('.');
        if (parts.Length != 4) return false;
        if (!uint.TryParse(parts[0], out var a) || a != 198) return false;
        if (!uint.TryParse(parts[1], out var b)) return false;
        return b == 18 || b == 19;
    }

    /// Windows 版本：读用户级 WinINET 代理（与 Mac CFNetworkCopySystemProxySettings 语义对齐）。
    public static bool SystemProxyIsActive()
    {
        lock (Gate)
        {
            if (_override.HasValue) return _override.Value;
            var now = DateTime.UtcNow;
            if (_cachedAt != default && (now - _cachedAt).TotalSeconds < 30) return _cached;
            bool active = false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                var enable = key?.GetValue("ProxyEnable");
                if (enable is int i && i != 0) active = true;
                else if (enable is long l && l != 0) active = true;
            }
            catch (Exception ex) { RdLog.Warn("policy", "读取系统代理失败: " + ex.Message); }
            _cached = active;
            _cachedAt = now;
            return active;
        }
    }

    public static void SetSystemProxyActiveOverride(bool? ov)
    {
        lock (Gate) { _override = ov; _cachedAt = default; }
    }

    private static bool ShouldTreatAsProxyFakeIp(string ip) =>
        IsProxyFakeIpRange(ip) && SystemProxyIsActive();

    private static bool IsLocalhostHost(string host)
    {
        var h = host.ToLowerInvariant();
        return h == "localhost" || h == "localhost.localdomain" || h.EndsWith(".localhost");
    }

    /// 主机名是否为 IP 字面量（严格 dotted-decimal / 含冒号的 v6）。
    private static bool IsIpLiteral(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var parts = host.Split('.');
        if (parts.Length == 4 && host.All(c => char.IsDigit(c) || c == '.'))
        {
            bool ok = parts.All(p => p.Length is >= 1 and <= 3 && p.All(char.IsDigit)
                                     && uint.TryParse(p, out var o) && o <= 255);
            return ok;
        }
        return host.Contains(':');
    }

    private static UrlDecision Block(UrlVerdict v) => UrlDecision.Block(v, UrlPolicyMessages.For(v));

    /// 文本阶段校验：scheme + 用户信息 + 主机字面量分类。
    public static UrlDecision EvaluateTextUrl(string? urlString)
    {
        if (string.IsNullOrWhiteSpace(urlString)) return Block(UrlVerdict.BlockedReserved);
        Uri? url;
        try { url = new Uri(urlString.Trim(), UriKind.Absolute); }
        catch { return Block(UrlVerdict.BlockedCustomScheme); }
        var scheme = url.Scheme.ToLowerInvariant();
        if (scheme != "http" && scheme != "https")
            return Block(scheme == "file" ? UrlVerdict.BlockedScheme : UrlVerdict.BlockedCustomScheme);
        var host = url.Host;
        // 拒绝任何形式的 URL 内嵌凭据（含空 userinfo https://@host —— NSURL 的
        // user != nil 连空 userinfo 都算，.NET 的 UserInfo 是空串，需查原文）。
        bool hasUserinfo = Regex.IsMatch(urlString.Trim(),
            @"^[A-Za-z][A-Za-z0-9+.\-]*://[^/?#]*@");
        if (string.IsNullOrEmpty(host) || hasUserinfo)
            return Block(UrlVerdict.BlockedReserved);
        if (IsLocalhostHost(host)) return Block(UrlVerdict.BlockedLoopback);
        if (IsIpLiteral(host) && !ShouldTreatAsProxyFakeIp(host))
        {
            var cat = IpPolicy.CategoryForIpString(host);
            if (cat != IpCategory.Public)
            {
                var v = cat switch
                {
                    IpCategory.Loopback => UrlVerdict.BlockedLoopback,
                    IpCategory.LinkLocal => UrlVerdict.BlockedLinkLocal,
                    IpCategory.Reserved => UrlVerdict.BlockedReserved,
                    _ => UrlVerdict.BlockedPrivate,
                };
                return Block(v);
            }
        }
        // 公网主机名待 DNS 检查；预解析不等于连接 IP 绑定，防不住 DNS rebinding。
        return UrlDecision.Allow();
    }

    /// 解析后逐 IP fail-closed 校验。
    public static UrlDecision EvaluateResolvedIp(Uri url, string ip)
    {
        if (url == null) return Block(UrlVerdict.BlockedReserved);
        if (ShouldTreatAsProxyFakeIp(ip)) return UrlDecision.Allow();
        var cat = IpPolicy.CategoryForIpString(ip);
        if (cat == IpCategory.Public) return UrlDecision.Allow();
        var v = cat switch
        {
            IpCategory.Loopback => UrlVerdict.BlockedLoopback,
            IpCategory.LinkLocal => UrlVerdict.BlockedLinkLocal,
            IpCategory.Reserved => UrlVerdict.BlockedReserved,
            _ => UrlVerdict.BlockedPrivate,
        };
        return Block(v);
    }

    public static UrlDecision EvaluateResolvedIps(Uri url, IReadOnlyList<string> ips)
    {
        if (url == null) return Block(UrlVerdict.BlockedReserved);
        if (ips == null || ips.Count == 0) return Block(UrlVerdict.BlockedReserved);
        foreach (var ip in ips)
        {
            var d = EvaluateResolvedIp(url, ip);
            if (!d.Allowed) return d;   // 任一 IP 危险即拒绝
        }
        return UrlDecision.Allow();
    }

    /// 重定向目标按完整文本 URL 重新校验，并禁止 HTTPS 降级到 HTTP。
    public static UrlDecision EvaluateRedirect(Uri target, Uri current)
    {
        if (target == null) return Block(UrlVerdict.BlockedReserved);
        var d = EvaluateTextUrl(target.AbsoluteUri);
        if (!d.Allowed)
        {
            RdLog.Warn("probe", $"重定向被安全策略阻止 verdict={d.Verdict} host={target.Host ?? "(无host)"} 原因={d.UserMessage}");
            return d;
        }
        if (current.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            target.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            RdLog.Warn("probe", $"重定向被安全策略阻止 原因=HTTPS 降级到 HTTP host={target.Host ?? "(无host)"}");
            return UrlDecision.Block(UrlVerdict.BlockedScheme, "地址被安全策略阻止：不允许 HTTPS 降级到 HTTP");
        }
        return d;
    }
}
