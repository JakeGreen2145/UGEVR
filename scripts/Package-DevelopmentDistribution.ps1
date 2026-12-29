#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$GameManaged=$env:UGEVR_GAME_MANAGED,
    [string]$ReferenceBuild='unspecified',
    [string]$Version,
    [string]$BepInExArchive,
    [switch]$DisableBepInExDiskLog,
    [switch]$IncludeOpenXRHost,
    [switch]$IncludeOpenXRActions,
    [switch]$IncludeSymbols,
    [string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion
)
$ErrorActionPreference='Stop'
if ($IncludeOpenXRActions -and !$IncludeOpenXRHost) { throw 'Actions require IncludeOpenXRHost.' }
$repo=Split-Path $PSScriptRoot -Parent
& "$PSScriptRoot/Restore-VrSdk.ps1"
$package=[IO.Path]::GetFullPath($Destination).TrimEnd([IO.Path]::DirectorySeparatorChar)
$archive=$package+'.zip'
if(Test-Path -LiteralPath $package) { throw 'Destination exists. Choose a fresh directory; packaging never overwrites or deletes a distribution.' }
if(Test-Path -LiteralPath $archive) { throw 'Archive exists. Choose a fresh destination.' }
if($package -eq ([IO.Path]::GetPathRoot($package)).TrimEnd([IO.Path]::DirectorySeparatorChar)) { throw 'Destination cannot be a drive root.' }
if(-not $GameManaged -or -not (Test-Path -LiteralPath (Join-Path $GameManaged 'UnityEngine.CoreModule.dll'))) { throw 'Pass the chosen Mono game Managed directory.' }
if($ReferenceBuild -match '[\\/]' -or $ReferenceBuild -match '[A-Za-z]:') { throw 'ReferenceBuild must be a public build label, not a path.' }
$controllerProject=Join-Path $repo 'controller\UGEVR.Controller\UGEVR.Controller.csproj'
if(-not (Test-Path -LiteralPath $controllerProject)) { throw 'The session controller must be integrated before packaging.' }
if(-not $BepInExArchive) { $BepInExArchive=Join-Path $repo 'downloads\BepInEx_win_x64_5.4.23.5.zip' }
$loaderHash='82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4'
if(-not (Test-Path -LiteralPath $BepInExArchive) -or (Get-FileHash -LiteralPath $BepInExArchive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $loaderHash) { throw 'Supply the official pinned BepInEx 5.4.23.5 x64 archive; missing or mismatched archive.' }
$revision=(& git -C $repo rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0) { throw 'Cannot record source revision.' }
if(-not $Version) { $Version='0.1.0-dev.'+$revision.Substring(0,12) }
if($Version -notmatch '^[A-Za-z0-9][A-Za-z0-9._+-]{0,79}$') { throw 'Version must be a simple package version.' }
$dirty=[bool](& git -C $repo status --porcelain --untracked-files=normal)
$sourceFiles=@('sdk/roomscale/HorizontalRoomscale.cs','sdk/roomscale/CharacterControllerRoomscale.cs','sdk/roomscale/HeadContact.cs','sdk/host/PosePublisher.cpp','sdk/host/PosePublisher.h','sdk/host/FrameSubscription.h','sdk/include/ugevr/pose.h','src/*.cs','src/*.cpp','src/*.h','src/*.csproj','controller/UGEVR.Controller/*.cs','controller/UGEVR.Controller/*.csproj','frontend/UGEVR.Frontend/*.cs','frontend/UGEVR.Frontend/*.csproj','scripts/templates/BepInEx-5.4.23.5.cfg','scripts/Build-Prototype.ps1','scripts/Il2CppModules.ps1','scripts/Restore-VrSdk.ps1','vendor/vr-sdk.json','scripts/Resolve-BuildTools.ps1','scripts/Deploy-Session.ps1','scripts/Deployment-Receipt.ps1','scripts/Manage-Installation.ps1','scripts/UGEVR.ps1','scripts/Package-DevelopmentDistribution.ps1','vendor/openvr.h','vendor/openvr_api.cs','vendor/openvr_api.lib','vendor/openvr_api.dll','vendor/win32/openvr_api.lib','vendor/win32/openvr_api.dll')
$sourceFiles += @('vendor/openxr/*.h','vendor/openxr/LICENSE')
if ($IncludeOpenXRHost) { $sourceFiles += @('scripts/Build-OpenXRD3D11Host.ps1','scripts/Get-OpenXRInputSources.ps1') }
$sourceFiles += @('NuGet.Config','src/hiddenarea.bundle','adapters/Il2Cpp/Il2CppModules.cs')
function OrderedPaths([string]$root, $files) {
    $ordered = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($file in $files) {
        $null = $ordered.Add([IO.Path]::GetRelativePath($root, $file.FullName).Replace('\','/'))
    }
    $ordered
}
function FileHashes([string]$root, [string[]]$paths) {
    foreach ($path in $paths) {
        [pscustomobject]@{ Path=$path; Hash=(Get-FileHash -LiteralPath (Join-Path $root $path) -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
}
$GameManaged = [IO.Path]::GetFullPath($GameManaged)
$sourceEntries = @(FileHashes $repo (OrderedPaths $repo ($sourceFiles | ForEach-Object { Get-ChildItem -Path (Join-Path $repo $_) -File })))
$referencePaths = @('UnityEngine.AssetBundleModule.dll','UnityEngine.CoreModule.dll','UnityEngine.ImageConversionModule.dll',
    'UnityEngine.PhysicsModule.dll','UnityEngine.UIModule.dll','UnityEngine.dll' | Where-Object {
        Test-Path -LiteralPath (Join-Path $GameManaged $_) -PathType Leaf
    })
$references = @(FileHashes $GameManaged $referencePaths)
$stage=Join-Path $repo ('build\distribution-'+[guid]::NewGuid().ToString('N'))
$loader=Join-Path $stage 'loader'
$published=Join-Path $stage 'controller'
$null=New-Item -ItemType Directory -Path $stage
Expand-Archive -LiteralPath $BepInExArchive -DestinationPath $loader
foreach($dependency in @('BepInEx/core/BepInEx.dll','BepInEx/core/0Harmony.dll')) {
    $prepared=Join-Path (Join-Path $repo 'vendor/BepInEx') $dependency
    if(-not (Test-Path -LiteralPath $prepared) -or (Get-FileHash -LiteralPath $prepared).Hash -ne (Get-FileHash -LiteralPath (Join-Path $loader $dependency)).Hash) { throw 'Prepare the pinned BepInEx dependency before building.' }
}
$tools=& (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
& (Join-Path $PSScriptRoot 'Build-Prototype.ps1') -GameManaged $GameManaged -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion -DistributionBuild -IncludeSymbols:$IncludeSymbols
if(-not (Test-Path -LiteralPath (Join-Path $repo 'src/bin/Release/net35/UnityVRInjector.dll'))) { throw 'Managed build output missing.' }
$debugType = if ($IncludeSymbols) { 'portable' } else { 'none' }
$managedArtifacts = Join-Path $stage 'managed'
# Use clean compiler outputs and map generated sources independently of the random staging path.
$managedFlags = @('--artifacts-path',$managedArtifacts,"-p:DebugType=$debugType","-p:DebugSymbols=$([bool]$IncludeSymbols)",
    '-p:EnableSourceLink=false',"-p:PathMap=$managedArtifacts=/_/ugevr/.build%2C$repo=/_/ugevr")
& dotnet publish $controllerProject -c Release -r win-x64 --self-contained false -o $published @managedFlags
if($LASTEXITCODE -ne 0) { throw 'Controller publish failed.' }
$frontend = Join-Path $stage 'frontend'
& dotnet publish (Join-Path $repo 'frontend/UGEVR.Frontend/UGEVR.Frontend.csproj') -c Release -r win-x64 --self-contained false -o $frontend -p:UgevrDesktop=true -p:DisableWinExeOutputInference=true @managedFlags
if($LASTEXITCODE -ne 0) { throw 'Frontend publish failed.' }
if((& git -C $repo rev-parse HEAD).Trim() -ne $revision) { throw 'Source revision changed during the build. Retry from a stable checkout.' }
foreach($source in $sourceEntries) {
    if((Get-FileHash -LiteralPath (Join-Path $repo $source.Path) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $source.Hash) { throw 'A build input changed during compilation. Retry from a stable checkout.' }
}
foreach ($reference in $references) {
    if ((Get-FileHash -LiteralPath (Join-Path $GameManaged $reference.Path) -Algorithm SHA256).Hash -ne $reference.Hash) {
        throw 'A Unity reference changed during compilation. Retry with a stable reference set.'
    }
}
$dirty=$dirty -or [bool](& git -C $repo status --porcelain --untracked-files=normal)
$null=New-Item -ItemType Directory -Path $package
if ($IncludeOpenXRHost) {
    $hostBuild = Join-Path $stage 'openxr'
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -Tools $tools -OutputDirectory $hostBuild -IncludePoseSdk -IncludeActions:$IncludeOpenXRActions
}
$nativePayload = Join-Path $package 'payload-il2cpp'
$nativePlayer = Join-Path $nativePayload 'UGEVR'
$null = New-Item -ItemType Directory -Path $nativePlayer -Force
Copy-Item -LiteralPath (Join-Path $repo 'build/UgevrIl2CppProxy.dll') -Destination (Join-Path $nativePayload 'version.dll')
Copy-Item -LiteralPath (Join-Path $repo 'build/UgevrIl2CppPlayer.dll'),
    (Join-Path $repo 'build/UgevrIl2CppStereoRuntime.dll'),(Join-Path $repo 'vendor/openvr_api.dll') -Destination $nativePlayer
if ($IncludeOpenXRHost) {
    Copy-Item -LiteralPath (Join-Path $hostBuild 'UGEVR.OpenXR.dll') -Destination $nativePlayer
}
$unityPlugin = Join-Path $repo 'build/UgevrUnityD3D12.dll'
if (Test-Path -LiteralPath $unityPlugin -PathType Leaf) {
    Copy-Item -LiteralPath $unityPlugin -Destination $nativePayload
}
$payload=Join-Path $package 'payload'
$null=New-Item -ItemType Directory -Path $payload,(Join-Path $package 'controller'),(Join-Path $package 'scripts'),(Join-Path $package 'docs'),(Join-Path $package 'vendor')
# Copy the official release, never arbitrary local loader plugins/configuration.
foreach($item in Get-ChildItem -LiteralPath $loader -Force) { Copy-Item -LiteralPath $item.FullName -Destination $payload -Recurse }
$plugins=Join-Path $payload 'BepInEx/plugins/UnityVRInjector'
$config=Join-Path $payload 'BepInEx/config'
$null=New-Item -ItemType Directory -Path $plugins,$config
Copy-Item -LiteralPath (Join-Path $repo 'src/bin/Release/net35/UnityVRInjector.dll') -Destination $plugins
Copy-Item -LiteralPath (Join-Path $repo 'build/UnityVRRenderBridge.dll'),(Join-Path $repo 'build/UgevrD3D11NvapiVrs.dll'),(Join-Path $repo 'build/UgevrD3D11ShadowReuse.dll'),(Join-Path $repo 'vendor/openvr_api.dll') -Destination $payload
# The loader rewrites partial configs, which would invalidate the deployment receipt.
$template=Join-Path $PSScriptRoot 'templates/BepInEx-5.4.23.5.cfg'
if((Get-FileHash -LiteralPath $template).Hash -ne '3242f51c5393320a62629921512da863e47bfd837528b635c253f390c9a01c96') {
    throw 'Pinned loader configuration changed. Preserve its original bytes.'
}
$loaderConfig=[IO.File]::ReadAllText($template)
if($DisableBepInExDiskLog) { $loaderConfig=$loaderConfig.Replace('Enabled = true','Enabled = false') }
[IO.File]::WriteAllText((Join-Path $config 'BepInEx.cfg'),$loaderConfig,[Text.UTF8Encoding]::new($false))
foreach($item in Get-ChildItem -LiteralPath $published -File) {
    if($item.Extension -in '.exe','.dll','.json') { Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $package 'controller') }
}
foreach($name in 'UGEVR.Frontend.exe','UGEVR.Frontend.Cli.exe','UGEVR.Frontend.dll','UGEVR.Frontend.deps.json','UGEVR.Frontend.runtimeconfig.json') {
    Copy-Item -LiteralPath (Join-Path $frontend $name) -Destination (Join-Path $package 'controller')
}
if ($IncludeSymbols) {
    $symbols = Join-Path $package 'symbols'
    $null = New-Item -ItemType Directory -Path $symbols
    Copy-Item -LiteralPath (Join-Path $repo 'src/bin/Release/net35/UnityVRInjector.pdb'),
        (Join-Path $published 'UGEVR.Controller.pdb'),(Join-Path $frontend 'UGEVR.Frontend.pdb') -Destination $symbols
}
Copy-Item -LiteralPath (Join-Path $repo 'scripts/Deploy-Session.ps1'),(Join-Path $repo 'scripts/Deployment-Receipt.ps1'),(Join-Path $repo 'scripts/Manage-Installation.ps1'),(Join-Path $repo 'scripts/UGEVR.ps1') -Destination (Join-Path $package 'scripts')
Copy-Item -LiteralPath (Join-Path $repo 'docs/examples') -Destination (Join-Path $package 'docs') -Recurse
foreach($name in @('development-distribution.md','injector-session-protocol.md','native-frame-contract.md','session-deployment.md','persistent-installation.md','console-frontend.md','session-controller.md','gameplay-input.md','profiles.md','profile-packages.md','installed-player-inspection.md')) {
    $source=Join-Path $repo ('docs/'+$name)
    if(Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $package 'docs') }
}
Copy-Item -LiteralPath (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination $package
Copy-Item -LiteralPath (Join-Path $repo 'vendor/BepInEx-LICENSE'),(Join-Path $repo 'vendor/Valve-OpenVR-LICENSE'),(Join-Path $repo 'vendor/OpenVR-commit.txt') -Destination (Join-Path $package 'vendor')
$dotnetRoot=Split-Path (Get-Command dotnet -CommandType Application).Source -Parent
Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt') -Destination (Join-Path $package 'vendor/DotNetHost-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination (Join-Path $package 'vendor/DotNetHost-ThirdPartyNotices.txt')
if ($IncludeOpenXRHost) {
    Copy-Item -LiteralPath (Join-Path $hostBuild 'UGEVR.OpenXR.dll') -Destination $payload
    Copy-Item -LiteralPath (Join-Path $repo 'vendor/openxr') -Recurse -Destination (Join-Path $package 'vendor/openxr')
    Copy-Item -Path (Join-Path $repo 'docs/openxr-d3d11-*.md') -Destination (Join-Path $package 'docs')
}
$instructions=@(
    'UGEVR development distribution','',
    'Status: experimental S1. Physical gameplay is unvalidated.',
    'Requirements: Windows x64, .NET 10 Desktop Runtime, PowerShell 7 on PATH, compatible',
    'Mono or IL2CPP Unity game, Visual C++ runtime, D3D11 and a configured OpenVR runtime.','',
    'Open controller/UGEVR.Frontend.exe for the game library and per-launch setup.',
    'Use controller/UGEVR.Frontend.Cli.exe for console commands.',
    'Optional installation is described in docs/persistent-installation.md.',
    'Use controller/UGEVR.Controller.exe. Pass payload/ as --distribution-root and',
    'scripts/Deploy-Session.ps1 as --deployment-script for Mono. For IL2CPP use',
    'payload-il2cpp/ as --distribution-root. The controller, docs and',
    'metadata are not deployed to the game. See docs/development-distribution.md.','',
    'The injector includes the native render bridge and optional D3D11 NVAPI VRS support.',
    'Game assemblies, local evidence and Frame Testbench are excluded.',
    'Do not treat this development package as a passed physical compatibility gate.'
) -join "`n"
if ($IncludeSymbols) {
    $instructions+="`n`nManaged portable PDBs are in symbols/ and stay outside game deployment."
}
if ($IncludeOpenXRHost) {
    $instructions+="`n`nThe experimental OpenXR D3D11 host requires -ugevrOpenXR and an absolute trusted loader path. No loader is included. See docs/openxr-d3d11-host.md."
}
if($DisableBepInExDiskLog) {
    $instructions+="`n`nBepInEx disk logging is disabled in this package. Collect the Unity player log for diagnostics."
}
[IO.File]::WriteAllText((Join-Path $package 'README.txt'),$instructions+"`n",[Text.UTF8Encoding]::new($false))
function Scalar($value) {
    if($value -is [bool]) { return $value.ToString().ToLowerInvariant() }
    if($value -is [int] -or $value -is [long]) { return [string]$value }
    return ConvertTo-Json -InputObject ([string]$value) -Compress
}
$lines=[Collections.Generic.List[string]]::new()
$headers=[ordered]@{
    schema_version=1; package_version=$Version; source_repository='https://github.com/JakeGreen2145/UGEVR';
    source_revision=$revision; source_dirty=$dirty; hash_algorithm='sha256';
    stage='S1'; support_state='experimental'; physical_gameplay='unvalidated'; game_payload='payload';
    support_controller_deployment='controlled_fixture';
    support_mono_d3d11_openvr='named_build_simulated';
    support_desktop_spectator='offline_contract_only';
    support_retail_il2cpp='experimental_native_d3d11_openvr'; il2cpp_payload='payload-il2cpp';
    support_physical_headset='unverified';
    symbols= $(if ($IncludeSymbols) { 'managed_portable_pdb' } else { 'omitted' });
    injector_version=([regex]::Match([IO.File]::ReadAllText((Join-Path $repo 'src/Injector.cs')),'BepInPlugin\s*\(\s*\x22[^\x22]+\x22\s*,\s*\x22[^\x22]+\x22\s*,\s*\x22([^\x22]+)\x22').Groups[1].Value); native_contract_version=1; controller_schema_version=1;
    managed_target='net35'; reference_build=$ReferenceBuild; controller_target='net10.0-win-x64-framework-dependent';
    dotnet_sdk=(& dotnet --version).Trim(); msvc_compiler_version=(Get-Item -LiteralPath $tools.Compiler).VersionInfo.FileVersion;
    windows_sdk_version=($tools.Include -split ';' | Where-Object { $_ -match '\\Include\\([^\\]+)\\ucrt$' } | ForEach-Object { $Matches[1] });
    bepinex_version='5.4.23.5'; bepinex_archive_sha256=$loaderHash;
    bepinex_disk_log_disabled=[bool]$DisableBepInExDiskLog;
    bepinex_archive_url='https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip';
    openvr_revision=(Get-Content -LiteralPath (Join-Path $repo 'vendor/OpenVR-commit.txt')).Trim();
    ugevr_license='MIT'; manifest_self_hash='excluded'
}
if ($IncludeOpenXRActions) { $headers.openxr_scripted_actions='paired-v1' }
if ($IncludeOpenXRHost) { $headers.openxr_d3d11_host='payload/UGEVR.OpenXR.dll' }
$headers.support_standalone_mono_d3d11_openxr = if ($IncludeOpenXRHost) { 'experimental_opt_in' } else { 'not_packaged' }
foreach($entry in $headers.GetEnumerator()) { $lines.Add($entry.Key+': '+(Scalar $entry.Value)) }
$packagePaths = @(OrderedPaths $package (Get-ChildItem -LiteralPath $package -Recurse -File -Force))
foreach ($section in ([ordered]@{source_files=$sourceEntries; reference_files=$references; files=@(FileHashes $package $packagePaths)}).GetEnumerator()) {
    $lines.Add($section.Key+':')
    foreach ($file in $section.Value) {
        $lines.Add('  - path: '+(Scalar $file.Path)); $lines.Add('    sha256: '+(Scalar $file.Hash))
    }
}
[IO.File]::WriteAllText((Join-Path $package 'distribution.yaml'),($lines -join "`n")+"`n",[Text.UTF8Encoding]::new($false))
$zipStream = [IO.File]::Open($archive, [IO.FileMode]::CreateNew)
try {
    $zip = [IO.Compression.ZipArchive]::new($zipStream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $zipTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        foreach ($path in (OrderedPaths $package (Get-ChildItem -LiteralPath $package -Recurse -File -Force))) {
            $entry = $zip.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $zipTime
            $inputFile = [IO.File]::OpenRead((Join-Path $package $path))
            try {
                $member = $entry.Open()
                try { $inputFile.CopyTo($member) } finally { $member.Dispose() }
            } finally { $inputFile.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $zipStream.Dispose() }
[pscustomobject]@{ Version=$Version; SourceRevision=$revision; SourceDirty=$dirty; Directory=$package; Archive=$archive; ArchiveSha256=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() }
