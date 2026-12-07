# precheck-pool.ps1 - pre-filter Tranco domains into a pool of reachable websites.
# PASS = an HTTP status received via the SAME proxy path as the probe (https first, http retry).
# NOTE: no -L redirect following - url_effective stays == requested URL, so results attribute exactly
#       to the requested domain (apex->www redirects would otherwise be mis-attributed and lost).
#       A 301/302 counts as PASS: the server answered. Residual cases (redirect-to-dead, 404-after-redirects)
#       stay in the pool honestly and are counted by the probe itself.
# FAIL = DNS/connect/TLS/timeout + proxy-generated dead signals: 502/504 count as FAIL
#       (2026-12-06 test: a nonexistent domain passed via proxy 502 - exactly V1's dead-target class).
#       503 stays PASS: real sites answer 503 transiently. Output: precheck.jsonl + domains-prefiltered-3000.txt
param([string]$CandidateFile = '')

$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$csv = Join-Path $dir 'build\sitelist\top-1m.csv'
$outJsonl = Join-Path $dir 'build\sitelist\precheck.jsonl'
$outList = Join-Path $dir 'build\sitelist\domains-prefiltered-3000.txt'
$proxy = 'http://127.0.0.1:7897'
$target = 3000
$maxCandidates = 6000
$batch = 100

if (Test-Path $outJsonl) { Remove-Item $outJsonl -Force }
if (Test-Path $outList) { Remove-Item $outList -Force }

$candidates = @()
if ($CandidateFile -and (Test-Path $CandidateFile)) {
    # 外部候选清单（如 Curlie 媒体分类候选）：按文件顺序，逐域可达性预检
    foreach ($line in [System.IO.File]::ReadLines($CandidateFile)) {
        $d = $line.Trim()
        if ($d.Length -eq 0 -or $d.StartsWith('#')) { continue }
        if ($d -notmatch '^[A-Za-z0-9._-]+\.[A-Za-z]{2,}$') { continue }
        $candidates += $d
        if ($candidates.Count -ge $maxCandidates) { break }
    }
} else {
    foreach ($line in [System.IO.File]::ReadLines($csv)) {
        $parts = $line.Split(',')
        if ($parts.Length -lt 2) { continue }
        $d = $parts[1].Trim()
        if ($d.Length -eq 0) { continue }
        if ($d -notmatch '^[A-Za-z0-9._-]+\.[A-Za-z]{2,}$') { continue }
        $candidates += $d
        if ($candidates.Count -ge $maxCandidates) { break }
    }
}
Write-Output ("candidates=" + $candidates.Count)

$result = @{}
foreach ($d in $candidates) { $result[$d] = @{ pass = $false; scheme = ''; status = 0 } }

function Run-CurlBatch([string[]]$urls) {
    $args = @('--parallel', '--parallel-max', '8', '-sS', '-m', '15', '--connect-timeout', '5', '-x', $script:proxy)
    foreach ($u in $urls) { $args += '-o'; $args += 'NUL'; $args += $u }
    $args += '-w'; $args += '%{http_code} %{url_effective}' + [char]10
    $out = & curl.exe @args 2>$null
    return $out
}

# 扫描唯一出口：四份拷贝收敛于此（2026-12-06 漂移教训）
function Add-ScanResults([object]$lines, [string]$scheme) {
    foreach ($line in @($lines)) {
        if ($line -match '^(\d{3}) (https?://[^/]+)') {
            $code = [int]$Matches[1]
            $host2 = ([uri]$Matches[2]).Host
            if ($result.ContainsKey($host2) -and $code -ge 100 -and $code -lt 600 -and $code -ne 502 -and $code -ne 504) {
                $result[$host2].pass = $true; $result[$host2].scheme = $scheme; $result[$host2].status = $code
            }
        }
    }
}

# pass 1: https
$urls = @()
foreach ($d in $candidates) {
    $urls += ('https://' + $d + '/')
    if ($urls.Count -ge $batch) {
        Add-ScanResults (Run-CurlBatch $urls) 'https'
        $urls = @()
    }
}
if ($urls.Count -gt 0) { Add-ScanResults (Run-CurlBatch $urls) 'https' }

# pass 2: http retry for https-failures
$fails = @($candidates | Where-Object { -not $result[$_].pass })
Write-Output ("pass1HttpsPass=" + ($candidates.Count - $fails.Count) + " failList=" + $fails.Count)
$urls = @()
foreach ($d in $fails) {
    $urls += ('http://' + $d + '/')
    if ($urls.Count -ge $batch) {
        Add-ScanResults (Run-CurlBatch $urls) 'http'
        $urls = @()
    }
}
if ($urls.Count -gt 0) { Add-ScanResults (Run-CurlBatch $urls) 'http' }

# write results in candidate order, take first 3000 passes
$passed = 0; $checked = 0
$sb = New-Object System.Text.StringBuilder
foreach ($d in $candidates) {
    $checked++
    $r = $result[$d]
    if ($r.pass) { $passed++ }
    $passStr = 'false'
    if ($r.pass) { $passStr = 'true' }
    [void]$sb.AppendLine(('{"domain":"' + $d + '","pass":' + $passStr + ',"scheme":"' + $r.scheme + '","status":' + $r.status + '}'))
    if ($checked % 200 -eq 0) {
        [System.IO.File]::AppendAllText($outJsonl, $sb.ToString())
        [void]$sb.Clear()
    }
}
[System.IO.File]::AppendAllText($outJsonl, $sb.ToString())

$pool = @()
foreach ($d in $candidates) {
    if ($result[$d].pass) { $pool += $d }
    if ($pool.Count -ge $target) { break }
}
[System.IO.File]::WriteAllLines($outList, $pool)
Write-Output ("checked=" + $checked + " passed=" + $passed + " pool=" + $pool.Count)
Write-Output 'PRECHECK_DONE'
