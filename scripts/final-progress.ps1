# final-progress.ps1 - one-line progress snapshot for the 30-minute wrap-up test.
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$done = 0; $ok = 0; $nc = 0; $ff = 0
$total = 260
$totalFile = Join-Path $dir 'build\sitelist\final-total.txt'
if (Test-Path $totalFile) { [void][int]::TryParse([string]([System.IO.File]::ReadLines($totalFile) | Select-Object -First 1), [ref]$total) }
$files = Get-ChildItem -Path (Join-Path $dir 'results') -Filter 'final-w*.jsonl' -ErrorAction SilentlyContinue
foreach ($f in $files) {
    foreach ($line in [System.IO.File]::ReadLines($f.FullName)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $done++
        if ($line -match '"outcome"\s*:\s*"OK"') { $ok++ }
        elseif ($line -match '"outcome"\s*:\s*"NO_CANDIDATE"') { $nc++ }
        else { $ff++ }
    }
}
$alive = 0
$pidsFile = Join-Path $dir 'build\logs\final\pids.txt'
if (Test-Path $pidsFile) {
    foreach ($w in [System.IO.File]::ReadLines($pidsFile)) {
        if ($w -match '^\d+$') { if (Get-Process -Id ([int]$w) -ErrorAction SilentlyContinue) { $alive++ } }
    }
}
$elapsed = '?'
$startFile = Join-Path $dir 'build\logs\final\start.txt'
if (Test-Path $startFile) {
    $t0 = [datetime]::ParseExact([string]([System.IO.File]::ReadLines($startFile) | Select-Object -First 1), 'yyyy-MM-dd HH:mm:ss', $null)
    $s = [int]((Get-Date) - $t0).TotalSeconds
    $elapsed = ('{0:d2}:{1:d2}' -f [int][math]::Floor($s / 60), ($s % 60))
}
$rate = 'n/a'
if ($done -gt 0 -and $elapsed -ne '?') {
    $mm = [int]$elapsed.Substring(0, 2); $ss = [int]$elapsed.Substring(3, 2)
    $mins = ($mm * 60 + $ss) / 60.0
    $eta = [math]::Round(($total - $done) * $mins / $done, 1)
    $rate = ('eta=' + $eta + 'min')
}
Write-Output ('elapsed=' + $elapsed + ' done=' + $done + '/' + $total + ' ok=' + $ok + ' noCand=' + $nc + ' fail=' + $ff + ' alive=' + $alive + '/8 ' + $rate)
