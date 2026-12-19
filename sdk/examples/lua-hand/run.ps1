# Exercise only the bundled script and controlled DLLs. Never start Unity.
param([Parameter(Mandatory=$true)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ApprovedSha256)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
$example = "$PSScriptRoot\follow.lua"
if ((Get-FileHash -LiteralPath $example).Hash -ne $ApprovedSha256) { throw 'Unapproved hand example' }
$tools = & "$root\scripts\Resolve-BuildTools.ps1"
$oldPath = $env:PATH
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
try {
    $env:PATH = (Split-Path -Parent $tools.Compiler) + ';' + $oldPath
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    & "$root\sdk\lua\build.ps1" -HandExample
    & "$root\sdk\examples\UnityTrackedRig\Test.ps1"
} finally {
    $env:PATH = $oldPath
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
}
& dotnet restore $PSScriptRoot --source $root -p:Platform=AnyCPU -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Hand example restore failed' }
& dotnet build $PSScriptRoot -c Release --no-restore -p:Platform=AnyCPU
if ($LASTEXITCODE) { throw 'Hand example build failed' }
foreach ($target in 'net35','net10.0') {
    $bin = "$PSScriptRoot\bin\Release\$target"
    Copy-Item -LiteralPath "$root\build\LuaPose\UGEVRLuaHand.dll","$root\build\CooperativeRig\UGEVR.OpenXR.dll" -Destination $bin -Force
    & "$bin\LuaHandExample.exe" --approved-example $example $ApprovedSha256
    if ($LASTEXITCODE) { throw "Lua hand checks failed for $target" }
}
