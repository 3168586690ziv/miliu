# run-final-batch.ps1 - launch 8 probebatch workers for the 30-minute wrap-up test.
# Hard deadline: 30 min test window, then 2 min drain, then force-kill survivors.
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$exe = Join-Path $dir 'Miliu\bin\Debug\net10.0-windows\Miliu.exe'
$env:DOTNET_ROOT = 'D:\Tools\dotnet'
$logs = Join-Path $dir 'build\logs\final'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$env:MILIU_PROXY = 'http://127.0.0.1:7897'
[System.IO.File]::WriteAllText((Join-Path $logs 'start.txt'), (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
$pids = New-Object System.Collections.Generic.List[int]
foreach ($i in 1..8) {
    $env:MILIU_WV2_PROFILE = Join-Path $dir ('build\wv2-w' + $i)
    $env:MILIU_LOG_DIR = $logs
    New-Item -ItemType Directory -Force -Path $env:MILIU_WV2_PROFILE | Out-Null
    $p = Start-Process -FilePath $exe -ArgumentList 'probebatch', '--list', (Join-Path $dir ('build\sitelist\final-w' + $i + '.txt')), '--out', (Join-Path $dir ('results\final-w' + $i + '.jsonl')) -WorkingDirectory $dir -RedirectStandardOutput (Join-Path $logs ('w' + $i + '.out.log')) -RedirectStandardError (Join-Path $logs ('w' + $i + '.err.log')) -WindowStyle Hidden -PassThru
    $pids.Add($p.Id)
    Start-Sleep -Milliseconds 300
}
$pidStrs = @(); foreach ($w in $pids) { $pidStrs += [string]$w }
[System.IO.File]::WriteAllLines((Join-Path $logs 'pids.txt'), $pidStrs)
Write-Output ('LAUNCHED ' + ($pidStrs -join ','))
$deadline = (Get-Date).AddMinutes(30)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 10
    $alive = @()
    foreach ($w in $pids) { if (Get-Process -Id $w -ErrorAction SilentlyContinue) { $alive += $w } }
    if ($alive.Count -eq 0) { Write-Output 'ALL_DONE'; exit 0 }
}
$aliveStr = @(); foreach ($w in $pids) { if (Get-Process -Id $w -ErrorAction SilentlyContinue) { $aliveStr += [string]$w } }
Write-Output ('T30_ALIVE=' + ($aliveStr -join ','))
Start-Sleep -Seconds 120
foreach ($w in $pids) {
    $p = Get-Process -Id $w -ErrorAction SilentlyContinue
    if ($p) { Stop-Process -Id $w -Force; Write-Output ('KILLED ' + $w) }
}
Write-Output 'RUNNER_DONE'
