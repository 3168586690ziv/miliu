# count-code-lines.ps1 — 版本号统计（对齐 Mac 版 scripts/count-code-lines.py + generate-version.sh）
#   输出 build\generated\version.txt = v<代码行数>.<fixRound>；打印且仅打印三行版本信息。
#   代码行数：Miliu/ 下 .cs/.xaml 物理行数（含空行注释）；fixRound：PROJECT_VERSION.json 唯一事实源，脚本只读不写。
$ErrorActionPreference = "Stop"
$root = "D:\Projects\miliu-windows\Miliu"
$total = 0
Get-ChildItem $root -Recurse -Include *.cs,*.xaml -File | ForEach-Object {
    if ($_.FullName -match '\\(bin|obj)\\') { return }
    $total += (Get-Content $_.FullName -ErrorAction SilentlyContinue | Measure-Object -Line).Lines
}
$fixRound = (Get-Content "D:\Projects\miliu-windows\PROJECT_VERSION.json" -Raw | ConvertFrom-Json).fixRound
$version = "v$total.$fixRound"
New-Item -ItemType Directory -Force -Path "D:\Projects\miliu-windows\build\generated" | Out-Null
Set-Content -Path "D:\Projects\miliu-windows\build\generated\version.txt" -Value $version -Encoding UTF8
Write-Output "CODE_LINES=$total"
Write-Output "FIX_ROUND=$fixRound"
Write-Output "DISPLAY_VERSION=$version"
