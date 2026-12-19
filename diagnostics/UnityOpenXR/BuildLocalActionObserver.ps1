param([Parameter(Mandatory)][string]$Injector,
    [Parameter(Mandatory)][string]$Core,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$UnityManaged)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Output) { throw 'Observer destination already exists' }
$refs = @($Injector,$Core,"$UnityManaged\UnityEngine.dll","$UnityManaged\UnityEngine.CoreModule.dll") |
    ForEach-Object { "/reference:$_" }
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /target:library `
    "/out:$Output" @refs "$PSScriptRoot\LocalActionObserver.cs"
if ($LASTEXITCODE) { throw 'Independent local player observer build failed' }
