// SubpageLinks.cs — 总站探测·子页面链接提取 + 翻页多形态
//   （移植自 SubpageLinkExtractor.m / MultiPageResourceProbe.m / pagination-styles 语义：
//    同源判定 scheme+host+有效端口；去碎片；基本实体解码；跨页按资源身份去重聚合。）
using System.Text.RegularExpressions;

namespace Miliu.Probe;

public static class SubpageLinks
{
    /// 基本实体解码（单遍：&amp; &lt; &gt; &quot; &apos; &nbsp; 数字/十六进制实体）。
    public static string DecodeBasicEntities(string s)
    {
        if (string.IsNullOrEmpty(s) || !s.Contains('&')) return s;
        return Regex.Replace(s, "&(amp|lt|gt|quot|apos|nbsp|#x[0-9a-fA-F]+|#[0-9]+);", m =>
        {
            var name = m.Groups[1].Value;
            return name switch
            {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "nbsp" => " ",
                _ => name.StartsWith("#x", StringComparison.OrdinalIgnoreCase)
                    ? (uint.TryParse(name[2..], System.Globalization.NumberStyles.HexNumber, null, out var vh) && vh is > 0 and <= 0xFFFF
                        ? char.ConvertFromUtf32((int)vh) : m.Value)
                    : (uint.TryParse(name[1..], out var vd) && vd is > 0 and <= 0xFFFF
                        ? char.ConvertFromUtf32((int)vd) : m.Value),
            };
        });
    }

    /// 同源判定：scheme + host + 有效端口（显式默认端口视同缺省）。
    public static bool SameOrigin(Uri a, Uri b)
    {
        if (a.Scheme != b.Scheme || a.Host != b.Host) return false;
        return EffectivePort(a) == EffectivePort(b);
    }

    private static int EffectivePort(Uri u) =>
        u.Port == -1 ? (u.Scheme == "https" ? 443 : 80) : u.Port;

    private static readonly string[] SkipPrefixes = { "javascript:", "mailto:", "tel:", "data:", "about:" };

    /// 从 HTML 提取同源子页面链接（去碎片、去重、保序）。
    public static List<string> Extract(string html, string pageUrl)
    {
        var outList = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Uri baseUri;
        try { baseUri = new Uri(pageUrl); } catch { return outList; }
        foreach (Match m in Regex.Matches(html, @"<a\b[^>]*?href\s*=\s*[""']([^""'#]*)(?:#[^""']*)?[""'][^>]*>(.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var href = DecodeBasicEntities(m.Groups[1].Value.Trim());
            if (href.Length == 0) continue;
            var low = href.ToLowerInvariant();
            if (SkipPrefixes.Any(p => low.StartsWith(p))) continue;
            if (low.StartsWith("//")) href = baseUri.Scheme + ":" + href;
            string abs;
            try { abs = new Uri(baseUri, href).AbsoluteUri; }
            catch { continue; }
            if (!Miliu.Policy.UrlPolicy.EvaluateTextUrl(abs).Allowed) continue;
            if (!SameOrigin(new Uri(abs), baseUri)) continue;
            if (seen.Add(abs)) outList.Add(abs);
        }
        return outList;
    }

    /// 翻页多形态自适应（pagination-styles）：?page= / /page/N / _pN / index_N.html。
    /// 从当前 URL 识别形态并生成 2..K 页（≤K=5）；识别不出返回空（只测当前页）。
    public static List<string> PaginationCandidates(string pageUrl, int maxPages = 5)
    {
        var outList = new List<string>();
        try
        {
            var u = new Uri(pageUrl);
            var path = u.AbsolutePath;
            var query = u.Query;
            string Pattern(int n) => n.ToString();

            if (Regex.IsMatch(query, @"[?&]page=\d+", RegexOptions.IgnoreCase))
            {
                for (int n = 2; n <= maxPages + 1; n++)
                    outList.Add(WithQueryPage(u, Pattern(n)));
            }
            else if (Regex.IsMatch(path, @"/page/\d+/?$", RegexOptions.IgnoreCase))
            {
                for (int n = 2; n <= maxPages + 1; n++)
                    outList.Add(new Uri(u, Regex.Replace(path, @"/page/\d+/?$", $"/page/{n}/", RegexOptions.IgnoreCase)).AbsoluteUri);
            }
            else if (Regex.IsMatch(path, @"_p\d+(\.\w+)?$", RegexOptions.IgnoreCase))
            {
                for (int n = 2; n <= maxPages + 1; n++)
                    outList.Add(new Uri(u, Regex.Replace(path, @"_p\d+", $"_p{n}", RegexOptions.IgnoreCase)).AbsoluteUri);
            }
            else if (Regex.IsMatch(path, @"index_?\d*\.html?$", RegexOptions.IgnoreCase) &&
                     Regex.IsMatch(path, @"index_?\d+\.html?$", RegexOptions.IgnoreCase))
            {
                for (int n = 2; n <= maxPages + 1; n++)
                    outList.Add(new Uri(u, Regex.Replace(path, @"index_?\d+\.html?$", $"index_{n}.html", RegexOptions.IgnoreCase)).AbsoluteUri);
            }
        }
        catch { }
        return outList.Where(x => !x.Equals(pageUrl, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static string WithQueryPage(Uri u, string page)
    {
        if (string.IsNullOrEmpty(u.Query))
            return new Uri(u, u.AbsolutePath + $"?page={page}").AbsoluteUri;
        var replaced = Regex.Replace(u.Query, @"([?&])page=\d+", m => $"{m.Groups[1].Value}page={page}", RegexOptions.IgnoreCase);
        if (replaced == u.Query) replaced = u.Query + $"&page={page}";
        return new Uri(u, u.AbsolutePath + replaced).AbsoluteUri;
    }
}
