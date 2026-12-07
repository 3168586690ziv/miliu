# probe-binancezh.ps1 - single probe of the hang site with a 150s watchdog.
# Purpose: check whether the dynamic-leg hang reproduces outside the batch loop.
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$env:DOTNET_ROOT = 'D:\Tools\dotnet'
$env:MILIU_PROXY = 'http://127.0.0.1:7897'
$env:MILIU_WV2_PROFILE = Join-Path $dir 'build\wv2-rz'
$env:MILIU_LOG_DIR = Join-Path $dir 'build\logs\final'
New-Item -ItemType Directory -Force -Path $env:MILIU_WV2_PROFILE | Out-Null
$p = Start-Process -FilePath (Join-Path $dir 'Miliu\bin\Debug\net10.0-windows\Miliu.exe') -ArgumentList 'probe', 'https://binancezh.info/' -WorkingDirectory $dir -RedirectStandardOutput (Join-Path $dir 'build\logs\final\zb.out.log') -RedirectStandardError (Join-Path $dir 'build\logs\final\zb.err.log') -WindowStyle Hidden -PassThru
Write-Output ('ZB_PID=' + $p.Id)
for ($k = 0; $k -lt 15; $k++) {
    Start-Sleep -Seconds 10
    if (-not (Get-Process -Id $p.Id -ErrorAction SilentlyContinue)) {
        Write-Output ('PROBE_EXITED after ~' + (($k + 1) * 10) + 's')
        exit 0
    }
}
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Write-Output 'PROBE_KILLED_TIMEOUT_150S'
exit 0
