# Verifies the whole repository with one command: the staged-tree build, the .NET suite, and both PHP suites.
#
#   powershell -ExecutionPolicy Bypass -File verify.ps1 [-SkipStage] [-SkipPhp]
#
# The staged-tree check is the important one and the reason this exists: it copies exactly what git would commit into a
# temporary folder and builds and tests *that*, so a file that was never added - or a stale build output - cannot make a
# local green run lie. TUNEFORGE_TESTDATA is used when the reference data is installed, which is what makes the tests that
# read real ROMs and description files actually run instead of skipping.
param(
    [switch]$SkipStage,
    [switch]$SkipPhp
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$results = [ordered]@{}
$failed = 0
function Step([string]$name, [scriptblock]$body) {
    Write-Host "== $name" -ForegroundColor Cyan
    try {
        $value = & $body
        $results[$name] = $value
        Write-Host "   $value" -ForegroundColor DarkGray
    } catch {
        $results[$name] = "FAILED: $($_.Exception.Message)"
        $script:failed++
        Write-Host "   FAILED: $($_.Exception.Message)" -ForegroundColor Red
    }
}

# Test data lives beside the repository, not in it; set the variable the tests look for.
$testData = Join-Path (Split-Path $PSScriptRoot -Parent) "testdata/external"
if (-not $env:TUNEFORGE_TESTDATA -and (Test-Path $testData)) { $env:TUNEFORGE_TESTDATA = (Resolve-Path $testData).Path }

Step "build" {
    $out = dotnet build --nologo 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed" }
    if ($out -match '(\d+) Warning\(s\)' -and [int]$Matches[1] -gt 0) { throw "$($Matches[1]) build warning(s)" }
    "0 warnings, 0 errors"
}

Step "tests" {
    $out = dotnet test --nologo -v q 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed" }
    $line = ($out -split "`n" | Where-Object { $_ -match 'Passed!|Failed!' } | Select-Object -First 1)
    if (-not $line) { throw "no test summary" }
    $line.Trim()
}

if (-not $SkipPhp) {
    if (-not (Get-Command php -ErrorAction SilentlyContinue)) {
        $results["php"] = "skipped: php is not on PATH"
        Write-Host "== php" -ForegroundColor Cyan; Write-Host "   skipped: php is not on PATH" -ForegroundColor DarkYellow
    } else {
        Step "php units" {
            $out = php licensing/tests/run.php 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "php licensing/tests/run.php failed" }
            (($out -split "`n" | Where-Object { $_ -match 'passed,' }) | Select-Object -Last 1).Trim()
        }
        Step "php http" {
            $out = php licensing/tests/http.php 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "php licensing/tests/http.php failed" }
            (($out -split "`n" | Where-Object { $_ -match 'passed,' }) | Select-Object -Last 1).Trim()
        }
    }
}

if (-not $SkipStage) {
    Step "staged tree" {
        # exactly what git would commit, built and tested somewhere else
        $stage = Join-Path ([System.IO.Path]::GetTempPath()) "tfverify"
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        New-Item -ItemType Directory -Path $stage | Out-Null
        git add -A -- . 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git add failed" }
        git checkout-index -a --prefix="$stage/" 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "git checkout-index failed" }
        Push-Location $stage
        try {
            $out = dotnet build --nologo 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "staged build failed" }
            if ($out -match '(\d+) Warning\(s\)' -and [int]$Matches[1] -gt 0) { throw "$($Matches[1]) warning(s) in the staged tree" }
            $out = dotnet test --nologo -v q 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) { throw "staged tests failed" }
            (($out -split "`n" | Where-Object { $_ -match 'Passed!|Failed!' }) | Select-Object -First 1).Trim() + " (staged tree)"
        } finally { Pop-Location }
    }
}

Write-Host ""
Write-Host "Summary" -ForegroundColor Cyan
foreach ($key in $results.Keys) { Write-Host ("  {0,-12} {1}" -f $key, $results[$key]) }
if ($failed -gt 0) {
    Write-Host "`n$failed step(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host "`nAll green." -ForegroundColor Green
exit 0
