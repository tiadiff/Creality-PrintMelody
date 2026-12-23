<#
.SYNOPSIS
    Fails the build when line coverage drops below a minimum.
.DESCRIPTION
    Reads the newest Cobertura report written by coverlet ("dotnet test --collect:'XPlat Code Coverage'")
    and compares its line rate with -Minimum. On GitHub Actions the result is also added to the job summary.
#>
param(
    [string]$Results = 'artifacts/test-results',
    [ValidateRange(0, 100)]
    [double]$Minimum = 60
)

$ErrorActionPreference = 'Stop'

$report = Get-ChildItem -Path $Results -Recurse -Filter 'coverage.cobertura.xml' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $report) {
    Write-Error "No coverage.cobertura.xml found under '$Results'. Run dotnet test with --collect:'XPlat Code Coverage'."
    exit 2
}

[xml]$xml = Get-Content -LiteralPath $report.FullName -Raw
$lines = [double]::Parse($xml.coverage.'line-rate', [Globalization.CultureInfo]::InvariantCulture) * 100
$branches = [double]::Parse($xml.coverage.'branch-rate', [Globalization.CultureInfo]::InvariantCulture) * 100
$summary = 'Line coverage {0:N1} % (minimum {1:N1} %), branch coverage {2:N1} %.' -f $lines, $Minimum, $branches
Write-Host $summary

if ($env:GITHUB_STEP_SUMMARY) {
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value "### Coverage`n$summary"
}

if ($lines -lt $Minimum) {
    Write-Error ('Line coverage {0:N1} % is below the {1:N1} % minimum.' -f $lines, $Minimum)
    exit 1
}
