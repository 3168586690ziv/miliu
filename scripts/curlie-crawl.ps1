# curlie-crawl.ps1 - BFS-crawl curlie.org media categories to build a TYPE-based media-site candidate pool.
# Type-based selection only (human-edited directory categories); NO probe-outcome filtering here.
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$outCand = Join-Path $dir 'build\sitelist\curlie-candidates.txt'
$outLog = Join-Path $dir 'build\sitelist\curlie-crawl.jsonl'
$proxy = 'http://127.0.0.1:7897'
$seeds = @('News','Arts/Movies','Arts/Television','Arts/Animation','Arts/Music','Arts/Radio','Entertainment','Sports','Games/VideoGames')
$denyInternal = @('about','advanced','description','editors','feedback','profile','search','submit','robots.txt','favicon.ico','related','redirect','login','random')
$extRegex = 'href="(https?://(?!curlie\.org|www\.curlie)[^"]+)"'
$intRegex = 'href="((?:https://curlie\.org)?/[A-Za-z][^"]*)"'
$maxPages = 900
$targetDomains = 4200

function RegDomain([string]$h) {
    $parts = $h.ToLower().Split('.')
    $n = $parts.Length
    if ($n -lt 2) { return $null }
    $two = @('co','org','net','gov','ac','edu','com')
    if ($n -ge 3 -and $two -contains $parts[$n-2]) { return ($parts[($n-3)..($n-1)] -join '.') }
    return ($parts[($n-2)..($n-1)] -join '.')
}

$queue = New-Object System.Collections.Generic.Queue[string]
$seenPages = @{}
$domains = @{}   # regDomain -> first url
foreach ($s in $seeds) {
    $u = 'https://curlie.org/' + $s
    $k = $u.ToLower()
    if (-not $seenPages.ContainsKey($k)) { $seenPages[$k] = 1; $queue.Enqueue($u) }
}

$pages = 0
if (Test-Path $outLog) { Remove-Item $outLog -Force }
while ($queue.Count -gt 0 -and $pages -lt $maxPages -and $domains.Count -lt $targetDomains) {
    $batch = @()
    while ($queue.Count -gt 0 -and $batch.Count -lt 8) { $batch += $queue.Dequeue() }
    foreach ($u in $batch) {
        $pages++
        $safe = ($u -replace 'https://curlie\.org/','' -replace '[^A-Za-z0-9]','_')
        if ($safe.Length -gt 120) { $safe = $safe.Substring(0,120) }
        $f = Join-Path $dir ('build\sitelist\pg_' + $pages + '_' + $safe + '.html')
        $code = & curl.exe -sS -m 20 --connect-timeout 8 -x $proxy -A 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36' -o $f -w '%{http_code}' $u 2>$null
        if (-not ("$code" -match '200')) { if (Test-Path $f) { Remove-Item $f -Force }; continue }
        $html = Get-Content $f -Raw -Encoding UTF8
        foreach ($m in [regex]::Matches($html, $extRegex)) {
            try { $h = ([uri]$m.Groups[1].Value).Host } catch { continue }
            $dom = RegDomain $h
            if (-not $dom) { continue }
            if (-not $domains.ContainsKey($dom)) {
                $domains[$dom] = $m.Groups[1].Value
                [System.IO.File]::AppendAllText($outLog, ('{"domain":"' + $dom + '","page":"' + $u + '","url":"' + ($m.Groups[1].Value -replace '"','') + '"}') + [char]10)
            }
        }
        foreach ($m in [regex]::Matches($html, $intRegex)) {
            $iu = $m.Groups[1].Value
            if (-not $iu.StartsWith('https://')) { $iu = 'https://curlie.org' + $iu }
            $iu = $iu.TrimEnd('/')
            $path = $iu -replace 'https://curlie\.org/',''
            $segs = $path.Split('/')
            if ($segs.Count -gt 4) { continue }
            if ($denyInternal -contains ($segs[0].ToLower())) { continue }
            $k = $iu.ToLower()
            if (-not $seenPages.ContainsKey($k)) { $seenPages[$k] = 1; $queue.Enqueue($iu) }
        }
        Remove-Item $f -Force
    }
    Write-Output ('pages=' + $pages + ' domains=' + $domains.Count + ' queue=' + $queue.Count)
}
$domains.Keys | Select-Object -First $targetDomains | Set-Content -Path $outCand -Encoding UTF8
Write-Output ('CANDIDATES=' + $domains.Count + ' PAGES=' + $pages)
Write-Output 'CRAWL_DONE'
