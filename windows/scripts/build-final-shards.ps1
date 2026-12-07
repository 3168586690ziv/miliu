# build-final-shards.ps1 - build fresh-site shards for the 30-minute wrap-up test.
# Sources: Tranco top-1m ranks 3001..1e6 (stratified bands) + curlie media candidates (never probed).
# Dedup vs everything previously probed (V1 batch results, smoke, ad-hoc probe jsons, domains-3000).
# Round-robin deals the combined list to 8 shards so every worker gets a balanced difficulty mix.
$ErrorActionPreference = 'Stop'
$dir = 'D:\Projects\miliu-windows'
$csv = Join-Path $dir 'build\sitelist\top-1m.csv'
$candFile = Join-Path $dir 'build\sitelist\curlie-candidates.txt'
$outList = Join-Path $dir 'build\sitelist\final-list.txt'
$outMap = Join-Path $dir 'build\sitelist\final-sources.tsv'
$outTotal = Join-Path $dir 'build\sitelist\final-total.txt'
$shardPrefix = Join-Path $dir 'build\sitelist\final-w'
$shards = 8
$mediaN = 80

# ---- already-tested domain set ----
$tested = @{}
foreach ($f in @(Get-ChildItem -Path (Join-Path $dir 'results') -Filter 'batch-w*.jsonl' -ErrorAction SilentlyContinue)) {
    foreach ($line in [System.IO.File]::ReadLines($f.FullName)) {
        if ($line -match '"domain"\s*:\s*"([^"]+)"') { $tested[$Matches[1].ToLower()] = 1 }
    }
}
foreach ($f in @(Get-ChildItem -Path (Join-Path $dir 'results') -Filter 'probe-*.json' -ErrorAction SilentlyContinue)) {
    foreach ($line in [System.IO.File]::ReadLines($f.FullName)) {
        if ($line -match '"(domain|host)"\s*:\s*"([^"]+)"') { $tested[$Matches[2].ToLower()] = 1 }
    }
}
foreach ($p in @((Join-Path $dir 'build\sitelist\smoke.jsonl'), (Join-Path $dir 'build\sitelist\smoke.txt'))) {
    if (Test-Path $p) {
        foreach ($line in [System.IO.File]::ReadLines($p)) {
            if ($line -match '"domain"\s*:\s*"([^"]+)"') { $tested[$Matches[1].ToLower()] = 1 }
            else {
                $d = $line.Trim().ToLower()
                if ($d -match '^[a-z0-9._-]+\.[a-z]{2,}$') { $tested[$d] = 1 }
            }
        }
    }
}
if (Test-Path (Join-Path $dir 'build\sitelist\domains-3000.txt')) {
    foreach ($line in [System.IO.File]::ReadLines((Join-Path $dir 'build\sitelist\domains-3000.txt'))) {
        $d = $line.Trim().ToLower()
        if ($d -match '^[a-z0-9._-]+\.[a-z]{2,}$') { $tested[$d] = 1 }
    }
}

function IsValid([string]$d) { return ($d -match '^[a-z0-9._-]+\.[a-z]{2,}$') }

# ---- stratified Tranco picks (ranks 3001..1M, evenly spaced per band) ----
$bands = @(
    @{ tag = 'T3001-10k';  lo = 3001;   hi = 10000;   n = 50 },
    @{ tag = 'T10k-50k';   lo = 10001;  hi = 50000;   n = 45 },
    @{ tag = 'T50k-200k';  lo = 50001;  hi = 200000;  n = 35 },
    @{ tag = 'T200k-1M';   lo = 200001; hi = 1000000; n = 50 }
)
$want = @{}
foreach ($b in $bands) {
    $stride = [int][math]::Ceiling(($b.hi - $b.lo + 1) / $b.n)
    for ($r = $b.lo; $r -le $b.hi; $r += $stride) { $want[$r] = $b.tag }
}

$doms = New-Object System.Collections.Generic.List[string]
$tags = New-Object System.Collections.Generic.List[string]
$picked = @{}
$rank = 0
foreach ($line in [System.IO.File]::ReadLines($csv)) {
    $rank++
    if ($rank -gt 1000000) { break }
    if (-not $want.ContainsKey($rank)) { continue }
    $parts = $line.Split(',')
    if ($parts.Length -lt 2) { continue }
    $d = $parts[1].Trim().ToLower()
    if (-not (IsValid $d)) { continue }
    if ($tested.ContainsKey($d)) { continue }
    if ($picked.ContainsKey($d)) { continue }
    $picked[$d] = 1
    $doms.Add($d); $tags.Add([string]$want[$rank])
}
$tancoCount = $doms.Count

# ---- media picks from curlie candidates (evenly spread over the file) ----
$mediaPool = New-Object System.Collections.Generic.List[string]
foreach ($line in [System.IO.File]::ReadLines($candFile)) {
    $d = $line.TrimStart([char]0xFEFF).Trim().ToLower()
    if ($d.Length -eq 0) { continue }
    if (-not (IsValid $d)) { continue }
    if ($tested.ContainsKey($d)) { continue }
    if ($picked.ContainsKey($d)) { continue }
    $mediaPool.Add($d)
}
if ($mediaPool.Count -gt 0) {
    $step = [int][math]::Ceiling($mediaPool.Count / $mediaN)
    for ($j = 0; $j -lt $mediaPool.Count -and $doms.Count -lt ($tancoCount + $mediaN); $j += $step) {
        $picked[$mediaPool[$j]] = 1
        $doms.Add($mediaPool[$j]); $tags.Add('M-curlie')
    }
}

# ---- write list + source map + total ----
[System.IO.File]::WriteAllLines($outList, $doms)
$sb = New-Object System.Text.StringBuilder
for ($i = 0; $i -lt $doms.Count; $i++) { [void]$sb.AppendLine($doms[$i] + "`t" + $tags[$i]) }
[System.IO.File]::WriteAllText($outMap, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
[System.IO.File]::WriteAllText($outTotal, [string]$doms.Count)

# ---- round-robin deal to shards ----
for ($s = 1; $s -le $shards; $s++) {
    $out = New-Object System.Collections.Generic.List[string]
    for ($i = $s - 1; $i -lt $doms.Count; $i += $shards) { $out.Add($doms[$i]) }
    [System.IO.File]::WriteAllLines(($shardPrefix + $s + '.txt'), $out)
}
Write-Output ('tanco=' + $tancoCount + ' media=' + ($doms.Count - $tancoCount) + ' total=' + $doms.Count)
foreach ($b in $bands) {
    $c = 0
    for ($i = 0; $i -lt $tags.Count; $i++) { if ($tags[$i] -eq $b.tag) { $c++ } }
    Write-Output ($b.tag + '=' + $c)
}
Write-Output 'SHARDS_DONE'
