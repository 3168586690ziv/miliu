# run-regression.ps1 - serially run the 6 equivalence suites; exit non-zero if any FAIL/TIMEOUT.
$ErrorActionPreference = 'Continue'
$dir = 'D:\Projects\miliu-windows'
$exe = Join-Path $dir 'Miliu\bin\Debug\net10.0-windows\Miliu.exe'
$env:DOTNET_ROOT = 'D:\Tools\dotnet'
$env:MILIU_PROXY = 'http://127.0.0.1:7897'
$env:MILIU_LOG_DIR = Join-Path $dir 'build\logs\regress'
New-Item -ItemType Directory -Force -Path $env:MILIU_LOG_DIR | Out-Null
$suites = @('policytest', 'waltest', 'aestest', 'integtest', 'uigeomtest', 'tlstest')
$totalPass = 0; $totalFail = 0; $badSuites = @()
foreach ($s in $suites) {
    $out = Join-Path $dir ('results\' + $s + '-latest.txt')
    $err = Join-Path $dir ('build\logs\regress\' + $s + '.err.log')
    $p = Start-Process -FilePath $exe -ArgumentList $s -WorkingDirectory $dir -RedirectStandardOutput $out -RedirectStandardError $err -WindowStyle Hidden -PassThru
    $done = $p.WaitForExit(600000)
    if (-not $done) {
        Stop-Process -Id $p.Id -Force
        Write-Output ($s + ' TIMEOUT_600S')
        $badSuites += $s
        continue
    }
    $pass = 0; $fail = 0
    foreach ($line in [System.IO.File]::ReadLines($out)) {
        if ($line -match 'TEST_RESULT .*status=PASS') { $pass++ }
        elseif ($line -match 'TEST_RESULT .*status=FAIL') { $fail++ }
    }
    $totalPass += $pass; $totalFail += $fail
    if ($fail -gt 0) { $badSuites += $s }
    Write-Output ($s + ' pass=' + $pass + ' fail=' + $fail + ' exit=' + $p.ExitCode)
}
Write-Output ('TOTAL pass=' + $totalPass + ' fail=' + $totalFail)
if ($badSuites.Count -gt 0) { Write-Output ('BAD=' + ($badSuites -join ',')); exit 1 }
Write-Output 'REGRESSION_ALL_GREEN'
