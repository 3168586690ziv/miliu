// VersionInfo.cs — 版本号 v<代码总行数>.<fixRound>（构建期生成 + 运行时兜底，规则对齐 Mac 版 AGENTS.md）
//   第一段：Miliu/ 下 .cs+.xaml 物理行数（脚本 scripts/count-code-lines.ps1 统计，禁止人工填写）
//   第二段：PROJECT_VERSION.json 的 fixRound（项目历史事实，不得重置/递增，仅 --release-fix 语义在构建成功后 +1）
using System.IO;
using System.Text.Json;

namespace Miliu.Infra;

public static class VersionInfo
{
    public static string Display { get; private set; } = "v0.0";

    public static void Load()
    {
        try
        {
            // 成品：version.txt 随包放在 exe 同目录；开发机：构建期生成的 build/generated/version.txt
            foreach (var p in new[]
            {
                Path.Combine(AppContext.BaseDirectory, "version.txt"),
                @"D:\Projects\miliu-windows\build\generated\version.txt",
            })
            {
                if (!File.Exists(p)) continue;
                var s = File.ReadAllText(p).Trim();
                if (System.Text.RegularExpressions.Regex.IsMatch(s, @"^v[0-9]+\.[0-9]+$")) { Display = s; return; }
            }
        }
        catch { /* 兜底自算 */ }
        Display = $"v{CountCodeLines()}.{ReadFixRound()}";
    }

    /// 与 scripts/count-code-lines.ps1 同一规则：Miliu/ 下 .cs+.xaml 物理行数。
    public static long CountCodeLines()
    {
        long total = 0;
        var root = @"D:\Projects\miliu-windows\Miliu";
        foreach (var f in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not ".cs" and not ".xaml") continue;
            if (f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            try
            {
                using var sr = new StreamReader(f);
                while (sr.ReadLine() != null) total++;
            }
            catch { /* 读不了不计 */ }
        }
        return total;
    }

    public static long ReadFixRound()
    {
        try
        {
            var doc = JsonDocument.Parse(File.ReadAllText(@"D:\Projects\miliu-windows\PROJECT_VERSION.json"));
            return doc.RootElement.GetProperty("fixRound").GetInt64();
        }
        catch { return 0; }
    }
}
