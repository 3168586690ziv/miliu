# watch-aggregate.ps1 - wait for all probebatch workers to exit, then run the aggregate script.
# Restart-safe: after the recorded PIDs exit, it waits until no Miliu.exe with 'probebatch'
# remains on its command line (covers worker crash + manual restart with a new PID).
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$pidFile = Join-Path $dir 'build\logs\batch\pids.txt'
$ids = @(Get-Content $pidFile | ForEach-Object { [int]$_.Trim() } | Where-Object { $_ -gt 0 })
foreach ($id in $ids) {
  try { Wait-Process -Id $id -Timeout 27000 -ErrorAction Stop } catch { }
}
Start-Sleep -Seconds 60
$deadline = (Get-Date).AddMinutes(90)
while ((Get-Date) -lt $deadline) {
  $still = @(Get-CimInstance Win32_Process -Filter "Name='Miliu.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'probebatch' })
  if ($still.Count -eq 0) { break }
  Start-Sleep -Seconds 60
}
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir 'scripts\aggregate-batch.ps1')
(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') | Set-Content -Path (Join-Path $dir 'build\logs\batch\aggregate-done.txt') -Encoding UTF8
Write-Output 'WATCHER_DONE'
