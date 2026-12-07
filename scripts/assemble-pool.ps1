# assemble-pool.ps1 - assemble the media candidate list from the curlie crawl log.
# Filters out entries discovered from meta pages (e.g. /public/abuse) to keep the pool type-pure;
# dedupes domains defensively; preserves first-seen order (the order the precheck will consume).
$ErrorActionPreference = 'Stop'
$dir = 'D:\Projects\miliu-windows'
$inLog = Join-Path $dir 'build\sitelist\curlie-crawl.jsonl'
$outCand = Join-Path $dir 'build\sitelist\media-candidates.txt'
$metaCount = 0
$seen = @{}
$out = @()
if (-not (Test-Path $inLog)) { Write-Output 'crawl log missing'; exit 1 }
foreach ($line in [System.IO.File]::ReadLines($inLog)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    try { $o = $line | ConvertFrom-Json } catch { continue }
    if (-not $o.domain) { continue }
    if ($o.page -and ([string]$o.page).ToLower().Contains('/public/')) { $metaCount++; continue }
    $d = ([string]$o.domain).Trim().ToLower()
    if ($seen.ContainsKey($d)) { continue }
    $seen[$d] = 1
    $out += $d
}
[System.IO.File]::WriteAllLines($outCand, $out)
Write-Output ('metaFiltered=' + $metaCount + ' candidates=' + $out.Count)
Write-Output 'ASSEMBLE_DONE'
