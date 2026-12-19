# Create a new source folder only. No editor or player is started.
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
& "$repo\sdk\examples\component-lookup\Stage.ps1" -Destination $Destination
Copy-Item -LiteralPath "$PSScriptRoot\..\UnityIl2CppDial\DialRetention.cs","$PSScriptRoot\MonoDialFlow.cs","$PSScriptRoot\MonoDialProbe.cs" -Destination $Destination
