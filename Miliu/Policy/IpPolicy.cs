// IpPolicy.cs — 模块 08｜IP 地址分类核心（逐字移植自 src/Shared/Infrastructure/IPAddressPolicy.m）
using System.Net;
using System.Net.Sockets;

namespace Miliu.Policy;

public enum IpCategory { Public = 0, Loopback, Private, LinkLocal, Reserved }

public static class IpPolicy
{
    public static IpCategory CategoryForIPv4(uint ip)
    {
        uint a = (ip >> 24) & 0xFF, b = (ip >> 16) & 0xFF, c = (ip >> 8) & 0xFF;
        if (a == 127) return IpCategory.Loopback;                          // 127.0.0.0/8
        if (a == 0) return IpCategory.Reserved;                           // 0.0.0.0/8
        if (a == 10) return IpCategory.Private;                           // 10.0.0.0/8
        if (a == 172 && b >= 16 && b <= 31) return IpCategory.Private;    // 172.16.0.0/12
        if (a == 192 && b == 168) return IpCategory.Private;              // 192.168.0.0/16
        if (a == 169 && b == 254) return IpCategory.LinkLocal;            // 169.254.0.0/16（含云元数据）
        if (a == 100 && b >= 64 && b <= 127) return IpCategory.Private;   // 100.64.0.0/10 CGNAT
        if (a >= 224 && a <= 239) return IpCategory.Reserved;             // 组播
        if (a >= 240) return IpCategory.Reserved;                         // 保留 + 广播
        if (a == 192 && b == 0 && c == 0) return IpCategory.Reserved;     // 192.0.0.0/24
        if (a == 192 && b == 0 && c == 2) return IpCategory.Reserved;     // 192.0.2.0/24
        if (a == 198 && (b == 18 || b == 19)) return IpCategory.Reserved; // 198.18.0.0/15 基准测试
        if (a == 203 && b == 0 && c == 113) return IpCategory.Reserved;   // 203.0.113.0/24 文档
        return IpCategory.Public;
    }

    public static IpCategory CategoryForIPv6(byte[] addr)
    {
        bool IsZero(byte b) => b == 0;
        // ::
        if (addr.All(b => b == 0)) return IpCategory.Reserved;
        // ::1
        if (addr.Take(15).All(IsZero) && addr[15] == 1) return IpCategory.Loopback;
        // fe80::/10
        if (addr[0] == 0xFE && (addr[1] & 0xC0) == 0x80) return IpCategory.LinkLocal;
        // fec0::/10 站点本地（不可路由公网）
        if (addr[0] == 0xFE && (addr[1] & 0xC0) == 0xC0) return IpCategory.Reserved;
        // IPv4-mapped / IPv4-compatible → 按 v4 处理
        bool v4MappedOrCompat = addr.Take(10).All(IsZero)
            && (addr[10] == 0xFF || addr[10] == 0)
            && (addr[10] == 0 ? addr[11] == 0 : true);
        if (v4MappedOrCompat)
            return CategoryForIPv4((uint)(addr[12] << 24 | addr[13] << 16 | addr[14] << 8 | addr[15]));
        // fc00::/7 唯一本地
        if (addr[0] == 0xFC || addr[0] == 0xFD) return IpCategory.Private;
        // ff00::/8 组播
        if (addr[0] == 0xFF) return IpCategory.Reserved;
        // 2001:db8::/32 文档
        if (addr[0] == 0x20 && addr[1] == 0x01 && addr[2] == 0x0D && addr[3] == 0xB8) return IpCategory.Reserved;
        // 2002::/16 6to4
        if (addr[0] == 0x20 && addr[1] == 0x02) return IpCategory.Reserved;
        // 2001:0000::/32 Teredo
        if (addr[0] == 0x20 && addr[1] == 0x01 && addr[2] == 0x00 && addr[3] == 0x00) return IpCategory.Reserved;
        // NAT64 已知前缀 64:ff9b::/96 与 64:ff9b:1::/48
        byte[] nat64_96 = { 0x00, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0 };
        if (addr.Take(12).SequenceEqual(nat64_96)) return IpCategory.Reserved;
        byte[] nat64_48 = { 0x00, 0x64, 0xFF, 0x9B, 0x00, 0x01 };
        if (addr.Take(6).SequenceEqual(nat64_48)) return IpCategory.Reserved;
        return IpCategory.Public;
    }

    public static IpCategory CategoryForIpString(string? ip)
    {
        if (string.IsNullOrEmpty(ip)) return IpCategory.Reserved;
        // 严格 dotted-decimal（避免 TryParse 宽松匹配，如「1.2.3」）
        var parts = ip.Split('.');
        if (parts.Length == 4)
        {
            uint v = 0; bool ok = true;
            foreach (var p in parts)
            {
                ok &= p.Length is >= 1 and <= 3 && p.All(char.IsDigit) && uint.TryParse(p, out uint o) && o <= 255;
                if (!ok) break;
                v = (v << 8) | uint.Parse(p);
            }
            if (ok) return CategoryForIPv4(v);
        }
        if (ip.Contains(':'))
        {
            try
            {
                var parsed = IPAddress.Parse(ip.Trim('[', ']'));
                if (parsed.AddressFamily == AddressFamily.InterNetworkV6)
                    return CategoryForIPv6(parsed.GetAddressBytes());
            }
            catch { /* fallthrough */ }
        }
        return IpCategory.Reserved;   // 非法字符串 → 保留（宁严勿宽）
    }

    private static uint ToUInt32BE(this byte[] b) =>
        (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
}
