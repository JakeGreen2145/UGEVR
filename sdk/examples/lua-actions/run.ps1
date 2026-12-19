param([switch]$ManagedOnly)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..").Path
if (!$ManagedOnly) {
    & "$root\sdk\lua\build.ps1" -Tests -Actions
    & "$root\sdk\examples\local-actions\run.cmd"
    if ($LASTEXITCODE) { throw 'Local action host tests failed' }
}
& dotnet restore $PSScriptRoot --source $root -p:Platform=AnyCPU -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Lua action consumer restore failed' }
& dotnet build $PSScriptRoot -c Release --no-restore -p:Platform=AnyCPU
if ($LASTEXITCODE) { throw 'Lua action consumer build failed' }
foreach ($target in 'net35','net10.0') {
    $bin = "$PSScriptRoot\bin\Release\$target"
    $mode = '--managed-only'
    if (!$ManagedOnly) {
        Copy-Item -LiteralPath "$root\build\LuaPose\UGEVRLuaActions.dll","$root\build\LocalActionSdk\LocalActions.dll" -Destination $bin -Force
        $mode = '--approved-example'
    }
    & "$bin\LuaActionsExample.exe" $mode "$root\sdk\lua\trigger.lua"
    if ($LASTEXITCODE) { throw "$target Lua action checks failed" }
}
