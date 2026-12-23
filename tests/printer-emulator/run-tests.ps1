<#
.SYNOPSIS
    Runs PrintMelody's printer integration test against the local SSH emulator. No printer is contacted.

.DESCRIPTION
    Creates a Python environment with paramiko under artifacts/printer-emulator (once), starts
    printer_emulator.py on 127.0.0.1, runs the PrinterEmulatorTests with PRINTMELODY_EMULATOR set,
    then stops the emulator. Needs Python 3.9 or later and the sh.exe of Git for Windows or MSYS2.

.PARAMETER Shell
    sh.exe of Git for Windows or MSYS2. Found automatically when omitted.

.PARAMETER Configuration
    Build configuration of the test project.

.PARAMETER NoBuild
    Passes --no-build to dotnet test.

.PARAMETER Filter
    Runs only the emulator tests whose name contains this text.
#>
[CmdletBinding()]
param(
    [string]$Shell = "",
    [string]$Configuration = "Debug",
    [switch]$NoBuild,
    [string]$Filter = ""
)

$ErrorActionPreference = "Stop"
$repository = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$state = Join-Path $repository "artifacts\printer-emulator"
$venv = Join-Path $state "venv"
$python = Join-Path $venv "Scripts\python.exe"
$pythonw = Join-Path $venv "Scripts\pythonw.exe"
$info = Join-Path $state "emulator.json"
$log = Join-Path $state "emulator.log"

New-Item -ItemType Directory -Force -Path $state | Out-Null
if (-not (Test-Path $python)) {
    Write-Host "Creating the emulator's Python environment in $venv"
    if (Get-Command py -ErrorAction SilentlyContinue) {
        & py -3 -m venv $venv
    }
    else {
        & python -m venv $venv
    }
    if ($LASTEXITCODE -ne 0) { throw "Could not create a Python virtual environment." }
    & $python -m pip install --disable-pip-version-check --quiet "paramiko>=3.4,<6"
    if ($LASTEXITCODE -ne 0) { throw "Could not install paramiko." }
}

# --parent-pid: the emulator also stops by itself if this script is ended before it can clean up.
$arguments = @("`"$(Join-Path $PSScriptRoot 'printer_emulator.py')`"", "--state", "`"$state`"", "--parent-pid", $PID)
if ($Shell) { $arguments += @("--sh", "`"$Shell`"") }
Remove-Item $info -ErrorAction SilentlyContinue
$emulator = Start-Process -FilePath $pythonw -ArgumentList ($arguments -join " ") -PassThru
$exitCode = 1
try {
    $deadline = (Get-Date).AddSeconds(60)
    while (-not (Test-Path $info)) {
        if ($emulator.HasExited) { throw "The emulator stopped. See $log" }
        if ((Get-Date) -gt $deadline) { throw "The emulator did not start within 60 s. See $log" }
        Start-Sleep -Milliseconds 200
    }
    $env:PRINTMELODY_EMULATOR = $info
    $test = @(
        "test", (Join-Path $repository "tests\PrinterMelody.Tests\PrinterMelody.Tests.csproj"),
        "-c", $Configuration,
        "--filter", "FullyQualifiedName~PrinterEmulatorTests$(if ($Filter) { "&FullyQualifiedName~$Filter" })",
        "--logger", "console;verbosity=normal",
        "--blame-hang-timeout", "3m"
    )
    if ($NoBuild) { $test += "--no-build" }
    & dotnet @test
    $exitCode = $LASTEXITCODE
}
finally {
    Remove-Item Env:PRINTMELODY_EMULATOR -ErrorAction SilentlyContinue
    if (-not $emulator.HasExited) { Stop-Process -Id $emulator.Id -Force }
    Remove-Item $info -ErrorAction SilentlyContinue
}
Write-Host "Emulator log: $log"
exit $exitCode
