# count-code-lines.ps1 — 版本号统计（对齐 Mac 版 scripts/count-code-lines.py 的字节级物理行数语义）
#   输出 build\generated\version.txt = v<代码行数>.<fixRound>；打印且仅打印三行版本信息。
#   代码行数：Miliu/ 下 .cs/.xaml 物理行数——空行、注释行全部计入；文件末尾无换行的最后一行也计入；
#             按字节统计（Latin1 解码保持字节↔字符一一对应），不受控制台码页/GBK 误读影响。
#   fixRound：PROJECT_VERSION.json 唯一事实源，脚本只读不写；显式按 UTF-8 解码（文件无 BOM），
#             解析失败立即抛错终止构建——宁可构建失败，也不写出版本链残缺的版本号。
$ErrorActionPreference = "Stop"
$root = "D:\Projects\miliu-windows\Miliu"
$latin = [System.Text.Encoding]::GetEncoding(28591)

$total = 0
Get-ChildItem $root -Recurse -Include *.cs,*.xaml -File | ForEach-Object {
    $p = $_.FullName.ToLowerInvariant()
    if ($p.Contains("\bin\") -or $p.Contains("\obj\")) { return }
    $bytes = [System.IO.File]::ReadAllBytes($_.FullName)
    if ($bytes.Length -eq 0) { return }
    $text = $latin.GetString($bytes)
    $n = [System.Text.RegularExpressions.Regex]::Matches($text, "\n").Count
    if ($bytes[$bytes.Length - 1] -ne 0x0A) { $n++ }   # 末行没有换行符时仍算一行
    $total += $n
}

$fixRaw = [System.IO.File]::ReadAllText("D:\Projects\miliu-windows\PROJECT_VERSION.json", [System.Text.Encoding]::UTF8)
$fixRound = ($fixRaw | ConvertFrom-Json).fixRound
if (-not $fixRound) { throw "PROJECT_VERSION.json 的 fixRound 解析失败（编码或内容异常），拒绝生成残缺版本号" }

$version = "v$total.$fixRound"
New-Item -ItemType Directory -Force -Path "D:\Projects\miliu-windows\build\generated" | Out-Null
Set-Content -Path "D:\Projects\miliu-windows\build\generated\version.txt" -Value $version -Encoding UTF8
# 纯数字版（major.minor = 行数.fixRound）：生成 version.props 供 csproj 评估期静态 Import，
# 灌进 exe 属性 AssemblyVersion/FileVersion/InformationalVersion（此前 exe 属性恒为 1.0.0.0）
$propsPath = "D:\Projects\miliu-windows\build\generated\version.props"
@"
<Project>
  <PropertyGroup>
    <AssemblyVersion>$total.$fixRound</AssemblyVersion>
    <FileVersion>$total.$fixRound</FileVersion>
    <InformationalVersion>v$total.$fixRound</InformationalVersion>
    <Version>$total.$fixRound</Version>
  </PropertyGroup>
</Project>
"@ | Set-Content -Path $propsPath -Encoding UTF8
Write-Output "CODE_LINES=$total"
Write-Output "FIX_ROUND=$fixRound"
Write-Output "DISPLAY_VERSION=$version"
