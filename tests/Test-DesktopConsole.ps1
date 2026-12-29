#requires -Version 5.1
param([Parameter(Mandatory)][string]$ControllerDirectory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Get-LauncherSubsystem([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path).Path)
    $pe = [BitConverter]::ToInt32($bytes, 0x3c)
    # Subsystem is 68 bytes into the optional header for both PE32 and PE32+.
    return [BitConverter]::ToUInt16($bytes, $pe + 24 + 68)
}

$desktop = Join-Path $ControllerDirectory 'UGEVR.Frontend.exe'
$cli = Join-Path $ControllerDirectory 'UGEVR.Frontend.Cli.exe'
if ((Get-LauncherSubsystem $desktop) -ne 2) { throw 'Desktop launcher should open without a console.' }
if ((Get-LauncherSubsystem $cli) -ne 3) { throw 'Command launcher must be a console application.' }
$previousHome = $env:UGEVR_FRONTEND_HOME
try {
    $env:UGEVR_FRONTEND_HOME = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
    # Capturing or piping output makes PowerShell wait even for GUI executables.
    $global:LASTEXITCODE = 73
    & $cli preferences invalid
    if ($LASTEXITCODE -ne 2) { throw "Expected usage error 2, got $LASTEXITCODE" }
    & $cli preferences show
    if ($LASTEXITCODE -ne 0) { throw "Expected success, got $LASTEXITCODE" }
} finally {
    $env:UGEVR_FRONTEND_HOME = $previousHome
}
