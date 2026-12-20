param([Parameter(Mandatory)][string]$Injector,
    [Parameter(Mandatory)][string]$Core,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$UnityManaged, [switch]$Jitter)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Observer destination already exists' }
$file = if ($Jitter) { 'WestConfirmObserver.cs' } else { 'LocalActionObserver.cs' }
$refs = @($Injector,$Core,"$UnityManaged\UnityEngine.dll","$UnityManaged\UnityEngine.CoreModule.dll") |
    ForEach-Object { "/reference:$_" }
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library `
    "/out:$Output" @refs "$PSScriptRoot\$file"
if ($LASTEXITCODE) { throw 'Independent local player observer build failed' }
