param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$FrameworkReferences,
    [Parameter(Mandatory)][string]$Csc,
    [string]$SdkVersion = '10.0.26100.0'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$root = [IO.Path]::GetFullPath($OutputDirectory)
if ((Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB -or
    $root -notlike 'X:\*' -or $env:TEMP -notlike 'X:\*' -or $env:TMP -notlike 'X:\*' -or
    $env:CL -or $env:_CL_ -or $env:LINK -or $env:_LINK_ -or (Test-Path -LiteralPath $root)) {
    throw 'Require a fresh X: build, X: temp, storage floors and default compiler flags.'
}
$gameRoot = [IO.Path]::GetFullPath($Game)
if ($gameRoot -notlike 'X:\*' -or !(Test-Path -LiteralPath "$gameRoot/PowerWashSimulator.exe" -PathType Leaf) -or
    $root.StartsWith($gameRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use the staged X: PowerWash copy only as a reference input.'
}
$tools = & "$repo/scripts/Resolve-BuildTools.ps1" -SdkVersion $SdkVersion
$plugins = "$root/overlay/BepInEx/plugins/Ugevr.PowerWashStereo"
$null = New-Item -ItemType Directory -Path "$root/native", $plugins
$bridge = "$plugins/UnityVRRenderBridge.dll"
$api = "$plugins/openvr_api.dll"
$managed = "$plugins/Ugevr.PowerWashStereo.dll"
$oldPath, $oldInclude, $oldLib = $env:PATH, $env:INCLUDE, $env:LIB
Push-Location "$root/native"
try {
    $env:PATH = "$(Split-Path $tools.Compiler -Parent);$oldPath"
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /O2 /MD /LD /DUGEVR_IL2CPP_OPENVR_FIXTURE /DUGEVR_POWERWASH_PLAYER `
        "/I$repo/vendor" "$repo/src/RenderBridge.cpp" "$repo/diagnostics/UnityIl2CppOpenVr/SceneClient.cpp" `
        "$repo/vendor/openvr_api.lib" "/Fe$bridge" /link /MACHINE:X64 /Brepro /IMPLIB:bridge.lib
    if ($LASTEXITCODE) { throw 'PowerWash bridge build failed.' }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX `
        "$repo/diagnostics/UnityIl2CppOpenVr/FixtureMirrorMatchTests.cpp" /Fefixture-controls.exe
    if ($LASTEXITCODE) { throw 'Native control build failed.' }
    & ./fixture-controls.exe
    if ($LASTEXITCODE) { throw 'Native controls failed.' }
} finally {
    Pop-Location
    $env:PATH, $env:INCLUDE, $env:LIB = $oldPath, $oldInclude, $oldLib
}
Copy-Item -LiteralPath "$repo/vendor/openvr_api.dll" -Destination $api
$pinFields = foreach ($pair in @(@('Api', $api), @('Bridge', $bridge))) {
    $item = Get-Item -LiteralPath $pair[1]
    $hash = (Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant()
    "internal const long $($pair[0])Bytes = $($item.Length); internal const string $($pair[0])Sha256 = `"$hash`";"
}
"namespace Ugevr.PowerWash { internal static class NativePins { $($pinFields -join ' ') } }" |
    Set-Content -Encoding ascii -LiteralPath "$root/NativePins.cs"
$refs = @(
    'mscorlib', 'netstandard', 'System', 'System.Core' | ForEach-Object { "$FrameworkReferences/$_.dll" }
    'BepInEx.Core', 'BepInEx.IL2CPP', 'UnhollowerBaseLib', 'UnhollowerRuntimeLib' |
        ForEach-Object { "$gameRoot/BepInEx/core/$_.dll" }
    'Il2Cppmscorlib', 'UnityEngine.CoreModule', 'Unity.XR.Management',
        'Unity.RenderPipelines.Core.Runtime', 'Unity.RenderPipelines.Universal.Runtime' |
        ForEach-Object { "$gameRoot/BepInEx/unhollowed/$_.dll" }
)
$sources = @(
    "$repo/adapters/PowerWashLoaderProbe/PowerWashIdentity.cs"
    "$repo/adapters/PowerWashLoaderProbe/PowerWashStereo.cs"
    "$repo/src/CameraOffset.cs"
    "$repo/src/EyeProjection.cs"
    "$repo/src/TrackingMath.cs"
    "$root/NativePins.cs"
)
$inputs = @(Get-FileHash -LiteralPath ($refs + $sources) -Algorithm SHA256)
$referenceOptions = $refs | ForEach-Object { "/r:$_" }
& dotnet $Csc /nologo /noconfig /nostdlib+ /warnaserror+ /deterministic+ /langversion:7.3 /target:library `
    /platform:x64 "/out:$managed" @referenceOptions @sources
if ($LASTEXITCODE) { throw 'Generated-wrapper reference compile failed.' }
foreach ($input in $inputs) {
    if ((Get-FileHash -LiteralPath $input.Path).Hash -ne $input.Hash) { throw "Build input changed: $($input.Path)" }
}
$payload = @(Get-FileHash -LiteralPath @($managed, $bridge, $api) -Algorithm SHA256)
[ordered]@{
    schema = 1
    source = (& git -C $repo rev-parse HEAD)
    dirty = [bool](& git -C $repo status --porcelain)
    sdk = $SdkVersion
    inputs = $inputs
    overlay = $payload
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath "$root/package.json"
$payload
