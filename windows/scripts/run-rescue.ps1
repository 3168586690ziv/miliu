# run-rescue.ps1 - rescue w1's remaining sites after the dynamic-leg hang was confirmed.
# w1's shard minus completed domains minus the hang site (binancezh, handled separately),
# split into 2 rescue workers appending into results/final-w1.jsonl (aggregate glob covers it).
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$env:DOTNET_ROOT = 'D:\Tools\dotnet'
$env:MILIU_PROXY = 'http://127.0.0.1:7897'
$logs = Join-Path $dir 'build\logs\final'
$w1List = Join-Path $dir 'build\sitelist\final-w1.txt'
$w1Jsonl = Join-Path $dir 'results\final-w1.jsonl'
$done = @{}
foreach ($line in [System.IO.File]::ReadLines($w1Jsonl)) {
    if ($line -match '"domain"\s*:\s*"([^"]+)"') { $done[$Matches[1].ToLower()] = 1 }
}
$todo = @()
foreach ($line in [System.IO.File]::ReadLines($w1List)) {
    $d = $line.Trim().ToLower()
    if ($d.Length -eq 0) { continue }
    if ($done.ContainsKey($d)) { continue }
    if ($d -eq 'binancezh.info') { continue }
    $todo += $d
}
Write-Output ('rescue_todo=' + $todo.Count)
$half = [int][math]::Ceiling($todo.Count / 2)
$firstHalf = @()
for ($i = 0; $i -lt $half; $i++) { $firstHalf += $todo[$i] }
$secondHalf = @()
for ($i = $half; $i -lt $todo.Count; $i++) { $secondHalf += $todo[$i] }
[System.IO.File]::WriteAllLines((Join-Path $dir 'build\sitelist\final-r1.txt'), $firstHalf)
[System.IO.File]::WriteAllLines((Join-Path $dir 'build\sitelist\final-r2.txt'), $secondHalf)
$procs = @()
foreach ($i in 1..2) {
    $env:MILIU_WV2_PROFILE = Join-Path $dir ('build\wv2-r' + $i)
    $env:MILIU_LOG_DIR = $logs
    New-Item -ItemType Directory -Force -Path $env:MILIU_WV2_PROFILE | Out-Null
    $list = Join-Path $dir ('build\sitelist\final-r' + $i + '.txt')
    $p = Start-Process -FilePath (Join-Path $dir 'Miliu\bin\Debug\net10.0-windows\Miliu.exe') -ArgumentList 'probebatch', '--list', $list, '--out', $w1Jsonl -WorkingDirectory $dir -RedirectStandardOutput (Join-Path $logs ('r' + $i + '.out.log')) -RedirectStandardError (Join-Path $logs ('r' + $i + '.err.log')) -WindowStyle Hidden -PassThru
    $procs += $p.Id
    Start-Sleep -Milliseconds 300
}
Write-Output ('RESCUE_LAUNCHED ' + (($procs | ForEach-Object { [string]$_ }) -join ','))
foreach ($w in $procs) { Wait-Process -Id $w -Timeout 600 -ErrorAction SilentlyContinue }
Write-Output 'RESCUE_DONE'
exit 0
