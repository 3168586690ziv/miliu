# build-installer.ps1 — 回填 .iss 的版本号（取自成品的 version.txt）并编译安装器
# 用法：powershell -File build-installer.ps1
# 版本号第一段是代码行数，每次改代码都会变，所以不能写死在 .iss 里。
$ErrorActionPreference = 'Stop'

$root    = 'D:\Projects\miliu-windows'
$pubDir  = Join-Path $root 'build\publish\win-x64'
$issPath = Join-Path $root 'tools\rip-installer.iss'
$iscc    = 'C:\Program Files\Inno Setup 7\ISCC.exe'

$verFile = Join-Path $pubDir 'version.txt'
if (-not (Test-Path $verFile)) { throw "找不到 $verFile —— 先跑自包含发布" }

# WebView2 引导器（1.8MB，二进制不入库）：缺失时自动从微软官方 fwlink 取
$wv2 = Join-Path $root 'tools\MicrosoftEdgeWebView2Setup.exe'
if (-not (Test-Path $wv2)) {
    Write-Output "WebView2 引导器缺失，自动下载（fwlink 2124703, ~1.8MB）…"
    curl.exe -sL -o $wv2 'https://go.microsoft.com/fwlink/?linkid=2124703'
    if (-not (Test-Path $wv2)) { throw "WebView2 引导器下载失败，请手动从 https://go.microsoft.com/fwlink/?linkid=2124703 下载到 tools\MicrosoftEdgeWebView2Setup.exe" }
}

$ver = ([System.IO.File]::ReadAllText($verFile)).Trim([char]0xFEFF, ' ', "`r", "`n")
if ($ver -notmatch '^v[0-9]+\.[0-9]+$') { throw "版本号格式不对：$ver" }

$iss = [System.IO.File]::ReadAllText($issPath)
$iss = [regex]::Replace($iss, '#define MyAppVersion ".*?"', ('#define MyAppVersion "' + $ver + '"'))
# 带 BOM 写回：.iss 里有中文（注释 + StatusMsg），无 BOM 会被 ISCC 按 ANSI 读成乱码
[System.IO.File]::WriteAllText($issPath, $iss, (New-Object System.Text.UTF8Encoding($true)))
Write-Output ("版本号已回填为 " + $ver)

if (-not (Test-Path $iscc)) { throw "找不到 ISCC.exe：$iscc" }
& $iscc $issPath
if ($LASTEXITCODE -ne 0) { throw ("ISCC 编译失败，退出码 " + $LASTEXITCODE) }

$out = Join-Path $root ('build\installer\Rip-Setup-' + $ver + '.exe')
if (Test-Path $out) {
    Write-Output ("安装器已生成：" + $out + "  (" + [math]::Round((Get-Item $out).Length / 1MB, 1) + " MB)")
} else {
    throw "编译说成功但找不到 $out"
}
