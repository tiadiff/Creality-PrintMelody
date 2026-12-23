<#
.SYNOPSIS
    Builds the Windows release: one self-contained, compressed SparkXMelodyStudio.exe in a zip with its SHA-256.
.DESCRIPTION
    No .NET installation is needed on the user's PC. When SIGNING_CERT_BASE64 (a base64 .pfx) and
    SIGNING_CERT_PASSWORD are set, the executable is signed with signtool and an RFC 3161 timestamp;
    without them the build is unsigned and says so.
.EXAMPLE
    ./build/publish.ps1
    ./build/publish.ps1 -Version 1.7.0 -Output artifacts/publish
#>
param(
    [string]$Version = '',
    [string]$Runtime = 'win-x64',
    [string]$Output = 'artifacts/publish',
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/PrinterMelody.App/PrinterMelody.App.csproj'

$declared = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $Version) { $Version = $declared }
if ($Version -ne $declared) {
    Write-Error "Version $Version does not match the project version $declared. Update PrinterMelody.App.csproj first."
    exit 1
}

$name = "SparkXMelodyStudio-$Version-$Runtime"
$outputRoot = Join-Path $root $Output
$folder = Join-Path $outputRoot $name
if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }

dotnet publish $project -c Release -r $Runtime --self-contained true -o $folder `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $folder 'SparkXMelodyStudio.exe'
if (-not (Test-Path -LiteralPath $exe)) { Write-Error "Publishing did not produce $exe."; exit 1 }

if ($env:SIGNING_CERT_BASE64) {
    $signtool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1
    if (-not $signtool) { Write-Error 'signtool.exe was not found. Install the Windows SDK.'; exit 1 }
    $certificate = Join-Path ([IO.Path]::GetTempPath()) ("printmelody-{0}.pfx" -f [guid]::NewGuid())
    try {
        [IO.File]::WriteAllBytes($certificate, [Convert]::FromBase64String($env:SIGNING_CERT_BASE64))
        & $signtool.FullName sign /fd SHA256 /f $certificate /p $env:SIGNING_CERT_PASSWORD /tr $TimestampUrl /td SHA256 /d 'Creality SparkX Melody Studio' $exe
        if ($LASTEXITCODE -ne 0) { Write-Error 'Signing failed.'; exit $LASTEXITCODE }
        & $signtool.FullName verify /pa $exe
        if ($LASTEXITCODE -ne 0) { Write-Error 'The signature could not be verified.'; exit $LASTEXITCODE }
    }
    finally {
        Remove-Item -LiteralPath $certificate -Force -ErrorAction SilentlyContinue
    }
}
else {
    Write-Warning 'SIGNING_CERT_BASE64 is not set: the executable is not signed, so Windows SmartScreen may warn users.'
}

$zip = "$folder.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$zip.sha256" -Value "$hash  $(Split-Path -Leaf $zip)" -Encoding ascii

$size = (Get-Item -LiteralPath $exe).Length / 1MB
Write-Host ('{0} ({1:N1} MB) → {2}' -f (Split-Path -Leaf $exe), $size, $zip)
Write-Host "SHA-256 $hash"
