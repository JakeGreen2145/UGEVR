# Offline source staging and native compilation. No Unity or player invocation.
param(
    [Parameter(Mandatory)][string]$Root,
    [switch]$Geometry,
    [switch]$Scene,
    [switch]$OfflineHandoff,
    [switch]$Il2Cpp,
    [string]$UrpPackageRoot,
    [string]$HdrpPackageRoot,
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.0.64f1\Editor\Unity.exe'
)
$ErrorActionPreference = 'Stop'
if ($Scene -and !$Geometry) { throw 'Scene requires the geometry producer' }
if ($OfflineHandoff -and !$Scene) { throw 'Offline handoff requires the Scene fixture' }
if ($Il2Cpp -and !$OfflineHandoff) { throw 'IL2CPP requires the independent observer build' }
if ($UrpPackageRoot -and $HdrpPackageRoot) { throw 'Choose one render pipeline' }
if (($UrpPackageRoot -or $HdrpPackageRoot) -and !$OfflineHandoff) { throw 'SRP requires the independent observer build' }
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$rootPath = [IO.Path]::GetFullPath($Root)
if ($rootPath -notmatch '^X:\\' -or (Test-Path -LiteralPath $rootPath)) { throw 'Choose a fresh X: project root' }
if ((Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB) { throw 'Insufficient disk space' }
if ([IO.Path]::GetFullPath([IO.Path]::GetTempPath()) -notmatch '^X:\\') { throw 'Set TEMP and TMP on X:' }
$editorFile = Get-Item -LiteralPath $Editor
$editorHash = (Get-FileHash -LiteralPath $editorFile.FullName).Hash
if ($editorFile.VersionInfo.ProductVersion -cne '6000.0.64f1_5360b7cd7953' -or
    $editorHash -ne '3B1D93EEFA2BBCA789D99C83886266F13A58D5CBE5CFE8F2392A41CB45E11B05') {
    throw 'Unexpected Unity editor'
}
$api = Join-Path $editorFile.DirectoryName 'Data\PluginAPI'
if ($Il2Cpp) {
    $data = Split-Path $api -Parent
    foreach ($required in 'il2cpp\build\deploy\il2cpp.exe',
        'PlaybackEngines\WindowsStandaloneSupport\Variations\win64_player_nondevelopment_il2cpp\WindowsPlayer.exe') {
        if (!(Test-Path -LiteralPath (Join-Path $data $required) -PathType Leaf)) {
            throw "Missing Win64 IL2CPP toolchain file: $required"
        }
    }
}
$headers = [ordered]@{
    'IUnityGraphics.h' = '691412A70DC31CDB7D866CB76BAAABBEEABF2DE7D6815A9D6925F20ECFBF5ED5'
    'IUnityGraphicsD3D12.h' = '57063498F92A453AC030721C11411CE72874BE1581D694659A4A01B52F3046AA'
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
}
foreach ($name in $headers.Keys) {
    if ((Get-FileHash -LiteralPath "$api\$name").Hash -ne $headers[$name]) { throw "Unexpected Unity header $name" }
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$dependencies = [ordered]@{}
$packageRoot = if ($HdrpPackageRoot) { $HdrpPackageRoot } else { $UrpPackageRoot }
if ($packageRoot) {
    $packages = (Get-Item -LiteralPath $packageRoot).FullName
    if ($packages -notmatch '^X:\\') { throw 'Use the local X: SRP package directories' }
    $builtin = Join-Path $editorFile.DirectoryName 'Data/Resources/PackageManager/BuiltInPackages'
    $versions = [ordered]@{
        'com.unity.render-pipelines.core' = '17.0.4'
        'com.unity.shadergraph' = '17.0.4'
        'com.unity.ugui' = '2.0.0'
        'com.unity.rendering.light-transport' = '1.0.1'
        'com.unity.test-framework' = '1.6.0'
        'com.unity.ext.nunit' = '2.0.5'
    }
    if ($HdrpPackageRoot) {
        $versions['com.unity.render-pipelines.high-definition'] = '17.0.4'
        $versions['com.unity.render-pipelines.high-definition-config'] = '17.0.4'
        $versions['com.unity.visualeffectgraph'] = '17.0.4'
    } else {
        $versions['com.unity.render-pipelines.universal'] = '17.0.4'
        $versions['com.unity.render-pipelines.universal-config'] = '17.0.3'
    }
    $local = [ordered]@{
        'com.unity.burst' = '1.8.20'
        'com.unity.collections' = '2.4.3'
        'com.unity.mathematics' = '1.3.2'
        'com.unity.nuget.mono-cecil' = '1.11.4'
        'com.unity.searcher' = '4.9.3'
        'com.unity.test-framework.performance' = '3.0.3'
    }
    foreach ($name in @($versions.Keys) + @($local.Keys)) {
        $dir = if ($local.Contains($name)) { Join-Path $packages "$name/package" } else { Join-Path $builtin $name }
        $meta = Get-Content -LiteralPath (Join-Path $dir 'package.json') -Raw | ConvertFrom-Json
        $version = if ($local.Contains($name)) { $local[$name] } else { $versions[$name] }
        if ($meta.name -cne $name -or $meta.version -cne $version) { throw "Unexpected SRP package: $name" }
        $dependencies[$name] = if ($local.Contains($name)) { 'file:' + $dir.Replace('\','/') } else { $version }
    }
}
$project = New-Item -ItemType Directory -Path $rootPath
$native = "$rootPath\native-build"
$null = New-Item -ItemType Directory -Path "$rootPath\Assets\Plugins\x86_64","$rootPath\Assets\Editor",
    "$rootPath\Packages","$rootPath\ProjectSettings",$native
if ($packageRoot) {
    @{dependencies=$dependencies} | ConvertTo-Json -Depth 3 | Set-Content -Encoding ASCII "$rootPath\Packages\manifest.json"
} else {
    '{"dependencies":{}}' | Set-Content -Encoding ASCII "$rootPath\Packages\manifest.json"
}
'm_EditorVersion: 6000.0.64f1' | Set-Content -Encoding ASCII "$rootPath\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath "$PSScriptRoot\FixtureEntry.cs" -Destination "$rootPath\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\FixtureBackend.cs" -Destination "$rootPath\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\SrpCameraObservation.cs" -Destination "$rootPath\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildFixture.cs" -Destination "$rootPath\Assets\Editor"
foreach ($name in 'UnityD3D12Scheduler','UnityD3D12OpenXR','UnityD3D12OpenVROwner','UnityD3D12OpenVRFixtureHost','UnityD3D12FixtureTextures') {
    Copy-Item -LiteralPath "$repo\src\$name.cs" -Destination "$rootPath\Assets"
}
if ($Scene) {
    Copy-Item -LiteralPath "$PSScriptRoot\SceneEntry.cs" -Destination "$rootPath\Assets"
    '-define:UGEVR_FIXTURE_SCENE' | Set-Content -Encoding ASCII "$rootPath\Assets\csc.rsp"
}
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
$winrt = Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) 'winrt'
$sources = 'UnityD3D12Plugin','UnityD3D12Adapter','D3D12Transfer','OpenVRD3D12Submission','UnityD3D12Producer',
    'UnityD3D12OpenXR','OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Instance','OpenXRD3D12Session','OpenXRActions' |
    ForEach-Object { "$repo\src\$_.cpp" }
$sceneLibraries = @()
if ($Scene) {
    $sources += @("$PSScriptRoot\SceneClient.cpp", "$repo\src\OpenVRD3D12Mirror.cpp")
    $sceneLibraries = @('d3d11.lib','dxgi.lib')
}
Push-Location -LiteralPath $native
try {
    $env:INCLUDE = "$($tools.Include);$winrt"
    $env:LIB = $tools.Lib
    [string[]]$defines = if ($Geometry) { @('/DUGEVR_FIXTURE_GEOMETRY') } else { @() }
    if ($Scene) { $defines += '/DUGEVR_FIXTURE_SCENE' }
    & $tools.Compiler @defines /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT "/I$api" /LD /FeUgevrUnityD3D12.dll @sources /link /Brepro @sceneLibraries
    if ($LASTEXITCODE) { throw 'Native fixture build failed' }
    Copy-Item -LiteralPath 'UgevrUnityD3D12.dll' -Destination "$rootPath\Assets\Plugins\x86_64"
    if ($OfflineHandoff) {
        $observerSources = @("$PSScriptRoot\ObserverHandoff.cpp", "$PSScriptRoot\BackgroundObserverHost.cpp",
            "$PSScriptRoot\IndependentObserver.cpp", "$repo\src\OpenVRD3D12Mirror.cpp")
        & $tools.Compiler /DUGEVR_BACKGROUND_HANDOFF /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT "/I$api" /FeObserverHandoff.exe @observerSources /link /Brepro d3d11.lib dxgi.lib bcrypt.lib
        if ($LASTEXITCODE) { throw 'Offline observer build failed' }
    }
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}

$inputs = [ordered]@{}
foreach ($folder in 'Assets','Packages','ProjectSettings') {
    foreach ($file in (Get-ChildItem -LiteralPath "$rootPath\$folder" -File -Recurse | Sort-Object FullName)) {
        $inputs[$file.FullName.Substring($rootPath.Length + 1)] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
}
$modes = @('allocation-only', $(if ($Geometry) { 'geometry-readback-only' } else { 'pattern-readback-only' }))
if ($Scene) { $modes += 'single-scene-geometry' }
$manifest = [ordered]@{
    editor = $editorFile.FullName; editorSha256 = $editorHash; headers = $headers
    project = $project.FullName; inputs = $inputs; compiler = $tools.Compiler
    compilerSha256 = (Get-FileHash -LiteralPath $tools.Compiler).Hash
    executeMethod = 'BuildFixture.Build' + $(if ($Il2Cpp) { 'Il2Cpp' }) + $(if ($HdrpPackageRoot) { 'Hdrp' } elseif ($UrpPackageRoot) { 'Urp' })
    scriptingBackend = $(if ($Il2Cpp) { 'IL2CPP' } else { 'Mono' })
    pipeline = $(if ($HdrpPackageRoot) { 'HDRP' } elseif ($UrpPackageRoot) { 'URP' } else { 'Built-in' })
    runtimeAuthorized = $false; modes = $modes
}
if ($OfflineHandoff) {
    $manifest.offlineObserver = [ordered]@{
        path = "$native\ObserverHandoff.exe"
        sha256 = (Get-FileHash -LiteralPath "$native\ObserverHandoff.exe").Hash.ToLowerInvariant()
    }
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 "$rootPath\build-inputs.json"
