# aggregate-batch.ps1 — 汇总 probebatch 逐站 JSONL → results/batch-summary.md
# 口径：三类互斥结果 OK / NO_CANDIDATE / FETCH_FAIL；两个失败率分母均为清单站点数。
param(
    [string]$Dir = 'D:\Projects\miliu-windows',
    [string]$Glob = 'batch-w*.jsonl',
    [string]$ListPath = '',
    [string]$OutPath = ''
)

$ErrorActionPreference = 'Stop'
if (-not $ListPath) { $ListPath = Join-Path $Dir 'build\sitelist\domains-3000.txt' }
$listed = @(Get-Content $listPath | Where-Object { $_.Trim().Length -gt 0 })
$listedCount = $listed.Count

$rows = @{}
$files = Get-ChildItem -Path (Join-Path $Dir 'results') -Filter $Glob -ErrorAction SilentlyContinue
foreach ($f in $files) {
    foreach ($line in [System.IO.File]::ReadLines($f.FullName)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try { $o = $line | ConvertFrom-Json } catch { continue }
        if (-not $o.domain) { continue }
        $rows[$o.domain] = $o
    }
}

$recorded = $rows.Count
$ok = 0; $noCand = 0; $fetchFail = 0
$reasons = @{}
$failSamples = @()
foreach ($k in $rows.Keys) {
    $o = $rows[$k]
    switch ($o.outcome) {
        'OK' { $ok++ }
        'NO_CANDIDATE' { $noCand++ }
        default { $fetchFail++ }
    }
    if ($o.outcome -ne 'OK') {
        $r = if ($o.reason) { [string]$o.reason } else { '(no reason)' }
        if ($o.outcome -eq 'FETCH_FAIL') {
            # 按错误类型归类（reason 字段是自造文案，诊断价值在 error 里）
            $e = [string]$o.error
            if ($e -match 'EOF or 0 bytes|handshake|SSL|TLS|schannel') { $r = 'TLS/连接层失败（握手被中断，多为 CDN/DNS/广告基础设施根域名）' }
            elseif ($e -match 'HTTP 502') { $r = 'HTTP 502（网关/代理不可达）' }
            elseif ($e -match 'HTTP 404') { $r = 'HTTP 404（根路径无页面）' }
            elseif ($e -match 'HTTP 403') { $r = 'HTTP 403（反爬拦截）' }
            elseif ($e -match 'HTTP 400') { $r = 'HTTP 400' }
            elseif ($e -match 'timed out|超时|canceled|cancelled') { $r = '超时' }
            elseif ($e -match 'BLOCKED|策略') { $r = '策略拦截' }
            else { $r = '其他: ' + ($e -replace '\d+', 'N') }
        }
        $norm = ($r -replace '\d+', 'N')
        if ($reasons.ContainsKey($norm)) { $reasons[$norm]++ } else { $reasons[$norm] = 1 }
    }
    if ($o.outcome -eq 'FETCH_FAIL' -and $failSamples.Count -lt 12) {
        $failSamples += [pscustomobject]@{ domain = $o.domain; scheme = $o.scheme; reason = $o.reason; error = $o.error; ms = $o.ms }
    }
}

$missing = @($listed | Where-Object { -not $rows.ContainsKey($_) })
$denom = $listedCount
$fetchFailRate = if ($denom -gt 0) { [math]::Round($fetchFail / $denom * 100, 2) } else { 0 }
$noCandRate = if ($denom -gt 0) { [math]::Round($noCand / $denom * 100, 2) } else { 0 }
$okRate = if ($denom -gt 0) { [math]::Round($ok / $denom * 100, 2) } else { 0 }
$recDenom = if ($recorded -gt 0) { $recorded } else { 1 }
$okRecRate = [math]::Round($ok / $recDenom * 100, 2)
$noCandRecRate = [math]::Round($noCand / $recDenom * 100, 2)
$fetchFailRecRate = [math]::Round($fetchFail / $recDenom * 100, 2)

$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine('# miliu Windows batch summary')
[void]$md.AppendLine('')
[void]$md.AppendLine("- generated: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
[void]$md.AppendLine("- listed sites (denominator): $listedCount")
[void]$md.AppendLine("- recorded: $recorded (not yet run: $($missing.Count))")
[void]$md.AppendLine('')
[void]$md.AppendLine('## outcome')
[void]$md.AppendLine('')
[void]$md.AppendLine('| class | sites | pct of listed | pct of recorded |')
[void]$md.AppendLine('|---|---|---|---|')
[void]$md.AppendLine("| OK | $ok | $okRate% | $okRecRate% |")
[void]$md.AppendLine("| NO_CANDIDATE | $noCand | $noCandRate% | $noCandRecRate% |")
[void]$md.AppendLine("| FETCH_FAIL | $fetchFail | $fetchFailRate% | $fetchFailRecRate% |")
[void]$md.AppendLine('')
[void]$md.AppendLine('## two failure rates (target <= 5% each)')
[void]$md.AppendLine('')
[void]$md.AppendLine('| metric | measured | target | verdict |')
[void]$md.AppendLine('|---|---|---|---|')
[void]$md.AppendLine("| fetch failure rate | $fetchFailRate% | <=5% | $(if ($fetchFailRate -le 5) { 'PASS' } else { 'FAIL' }) |")
[void]$md.AppendLine("| no-candidate rate | $noCandRate% | <=5% | $(if ($noCandRate -le 5) { 'PASS' } else { 'FAIL' }) |")
if ($missing.Count -gt 0) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("> 注意：尚有 $($missing.Count) 站未跑完，上表比率是**对清单分母**的中间读数，不代表最终结论；判定以全量跑完（recorded = listed）为准。")
    [void]$md.AppendLine("> 已跑样本内的比率：抓取层失败 $fetchFailRecRate% / 无候选 $noCandRecRate%（分母 = 已记录 $recorded 站）")
}
[void]$md.AppendLine('')
[void]$md.AppendLine('## failure reason breakdown')
[void]$md.AppendLine('')
[void]$md.AppendLine('| reason (digits normalized to N) | sites |')
[void]$md.AppendLine('|---|---|')
foreach ($kv in ($reasons.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 25)) {
    [void]$md.AppendLine("| $($kv.Key) | $($kv.Value) |")
}
[void]$md.AppendLine('')
[void]$md.AppendLine('## fetch-failure samples (first 12)')
[void]$md.AppendLine('')
[void]$md.AppendLine('| domain | scheme | reason | error | ms |')
[void]$md.AppendLine('|---|---|---|---|---|')
foreach ($s in $failSamples) {
    $err = if ($s.error) { ($s.error -replace '\|', '/') } else { '' }
    if ($err.Length -gt 120) { $err = $err.Substring(0, 120) }
    [void]$md.AppendLine("| $($s.domain) | $($s.scheme) | $($s.reason) | $err | $($s.ms) |")
}
if ($missing.Count -gt 0) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("## not yet run (first 20 of $($missing.Count))")
    [void]$md.AppendLine('')
    [void]$md.AppendLine(($missing | Select-Object -First 20) -join ', ')
}
if (-not $OutPath) { $OutPath = Join-Path $Dir 'results\batch-summary.md' }
[void][System.IO.File]::WriteAllText($outPath, $md.ToString(), (New-Object System.Text.UTF8Encoding($false)))
Write-Output "listed=$listedCount recorded=$recorded notrun=$($missing.Count)"
Write-Output "OK=$ok ($okRate%) NO_CANDIDATE=$noCand ($noCandRate%) FETCH_FAIL=$fetchFail ($fetchFailRate%)"
Write-Output "summary -> $outPath"
