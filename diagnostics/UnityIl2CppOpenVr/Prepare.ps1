param([Parameter(Mandatory)][string]$OutputDirectory,
      [Parameter(Mandatory)][string]$EditorPath,
      [Parameter(Mandatory)][string]$SdkVersion)
$ErrorActionPreference = 'Stop'
if ((Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB) { throw 'Storage gate' }
if ($env:CL -or $env:_CL_ -or $env:LINK -or $env:_LINK_) { throw 'Unexpected compiler or linker overrides.' }
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (!$root.StartsWith('X:\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $root)) {
    throw 'Use a fresh X: workspace.'
}
if (!(Test-Path -LiteralPath $env:TEMP -PathType Container) -or
    !([IO.Path]::GetFullPath($env:TEMP).StartsWith('X:\', [StringComparison]::OrdinalIgnoreCase))) {
    throw 'TEMP must be private on X:.'
}
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$toolchain = & "$repo/scripts/Test-WindowsAotToolchain.ps1" -EditorPath $EditorPath
$tools = & "$repo/scripts/Resolve-BuildTools.ps1" -SdkVersion $SdkVersion
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldPath = $env:PATH
$native = New-Item -ItemType Directory -Path "$root/native"
$plugins = New-Item -ItemType Directory -Path "$root/Assets/Plugins/x86_64"
$editor = New-Item -ItemType Directory -Path "$root/Assets/Editor"
$null = New-Item -ItemType Directory -Path "$root/Packages","$root/ProjectSettings"
Copy-Item -LiteralPath "$PSScriptRoot/OpenVrScene.cs","$PSScriptRoot/SrpEyePass.cs" -Destination "$root/Assets"
foreach ($name in 'TrackingMath.cs', 'CameraOffset.cs', 'EyeProjection.cs') {
    Copy-Item -LiteralPath "$repo/src/$name" -Destination "$root/Assets"
}
Copy-Item -LiteralPath "$PSScriptRoot/BuildOpenVrIl2Cpp.cs" -Destination $editor.FullName
Copy-Item -LiteralPath "$repo/vendor/openvr_api.dll" -Destination $plugins.FullName
[IO.File]::WriteAllText("$root/Packages/manifest.json", '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}')
[IO.File]::WriteAllLines("$root/ProjectSettings/ProjectVersion.txt",
    @('m_EditorVersion: 2019.4.31f1','m_EditorVersionWithRevision: 2019.4.31f1 (bd5abf232a62)'))
Push-Location $native.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $compilerDir = Split-Path $tools.Compiler -Parent
    $env:PATH = "$compilerDir;$oldPath"
    $nativeArgs = @('/nologo','/EHsc','/std:c++17','/O2','/MD','/LD','/DUGEVR_IL2CPP_OPENVR_FIXTURE',
        "/I$repo/vendor","$repo/src/RenderBridge.cpp","$PSScriptRoot/SceneClient.cpp",
        "$repo/vendor/openvr_api.lib","/Fe$($plugins.FullName)/UnityVRRenderBridge.dll",'/link','/MACHINE:X64','/Brepro','/IMPLIB:bridge.lib')
    & $tools.Compiler @nativeArgs
    if ($LASTEXITCODE) { throw 'Native bridge build failed.' }
    $control = Join-Path $native.FullName 'fixture-mirror-control.exe'
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX "/Fe$control" "$PSScriptRoot/FixtureMirrorMatchTests.cpp"
    if ($LASTEXITCODE) { throw 'Fixture mirror decoder compile failed.' }
    & $control
    if ($LASTEXITCODE) { throw 'Fixture mirror decoder refused its synthetic controls.' }
    $dumpbin = Join-Path $compilerDir 'dumpbin.exe'
    $exports = & $dumpbin /nologo /exports "$($plugins.FullName)/UnityVRRenderBridge.dll"
    if ($LASTEXITCODE) { throw 'Cannot inspect bridge exports.' }
    foreach ($name in 'OpenVrFixtureOpen','OpenVrFixtureEye','OpenVrFixtureClose','OpenVrFixturePresentation','ReadFixturePose','ReadFixturePoseOrigin','ReadFixtureSubmitPresent','ReadFixtureHandoff','ReadFixtureMirrorObservation','FixtureMirrorCopiesReleased',
        'GetRenderEventFunc','GetNativeFrameDiagnostics','BeginDeferredMirrorCapture','WriteDeferredMirrorCapture') {
        if (!($exports -match "\s$name\s*$")) { throw "Missing native export $name." }
    }
    $managed = Join-Path (Split-Path $EditorPath -Parent) 'Data/Managed'
    $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $refs = 'UnityEngine','UnityEngine.CoreModule','UnityEngine.PhysicsModule' |
        ForEach-Object { "/r:$managed/UnityEngine/$_.dll" }
    $sources = Get-ChildItem -LiteralPath "$root/Assets" -Filter '*.cs' | ForEach-Object FullName
    & $csc /nologo /warnaserror /platform:x64 /target:library /define:UNITY_STANDALONE_WIN,ENABLE_IL2CPP /out:player-reference.dll @refs @sources
    if ($LASTEXITCODE) { throw 'AOT source reference compile failed.' }
    & $csc /nologo /warnaserror /platform:x64 /target:library /define:UNITY_EDITOR /out:editor-reference.dll /r:player-reference.dll @refs "/r:$managed/UnityEditor.dll" "$root\Assets\Editor\BuildOpenVrIl2Cpp.cs"
    if ($LASTEXITCODE) { throw 'Editor reference compile failed.' }
    $files = @($tools.Compiler,$dumpbin,$csc,$EditorPath,"$PSScriptRoot/Prepare.ps1","$PSScriptRoot/SceneClient.cpp",
        "$repo/src/RenderBridge.cpp","$repo/src/NativeFrameContract.h","$repo/src/EyeGpuTiming.h","$repo/src/D3D11PresentHook.h","$PSScriptRoot/FixtureMirrorMatch.h","$PSScriptRoot/FixtureMirrorMatchTests.cpp",
        "$repo/vendor/openvr.h","$repo/vendor/openvr_api.lib") + @(
        Get-ChildItem -LiteralPath "$root/Assets","$root/Packages","$root/ProjectSettings" -File -Recurse | ForEach-Object FullName)
    $record = [ordered]@{
        schema = 1; sdk = $SdkVersion; source = (& git -C $repo rev-parse HEAD)
        sourceDirty = [bool](& git -C $repo status --porcelain); toolchain = ($toolchain | ConvertFrom-Json)
        files = @(Get-FileHash -Algorithm SHA256 -LiteralPath $files | ForEach-Object {
            [ordered]@{ path = $_.Path; sha256 = $_.Hash.ToLowerInvariant() }
        })
    }
    [IO.File]::WriteAllText("$root/inputs.json", ($record | ConvertTo-Json -Depth 12))
} finally {
    Pop-Location
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:PATH = $oldPath
}
