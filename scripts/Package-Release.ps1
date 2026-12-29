#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Version,
    [switch]$FrameworkDependent,
    [switch]$BuildNative,
    [switch]$IncludeMonoX86,
    [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$package = [IO.Path]::TrimEndingDirectorySeparator($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
$archive = "$package.zip"
if ($package -eq [IO.Path]::GetPathRoot($package) -or (Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath $archive)) {
    throw 'Choose a fresh destination directory with no sibling ZIP.'
}

function Invoke-DotNet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}

function FileSha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function PackagePaths([string]$Root) {
    $paths = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -Force -File) {
        $null = $paths.Add([IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/'))
    }
    $paths
}

$revision = (& git -C $repo rev-parse HEAD).Trim()
if ($LASTEXITCODE) { throw 'Cannot determine the source revision.' }
if (!$Version) { $Version = '0.1.0-dev.' + $revision.Substring(0, 12) }
if ($Version -notmatch '^[A-Za-z0-9][A-Za-z0-9._+-]{0,79}$') { throw 'Version must be a simple package version.' }
$dirty = [bool](& git -C $repo status --porcelain --untracked-files=normal)
if ($LASTEXITCODE) { throw 'Cannot determine source status.' }

$loaderName = 'BepInEx_win_x64_5.4.23.5.zip'
$loaderArchive = Join-Path $repo "downloads/$loaderName"
if (!(Test-Path -LiteralPath $loaderArchive -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $repo 'vendor/BepInEx/BepInEx/core/BepInEx.dll') -PathType Leaf)) {
    & "$PSScriptRoot/Fetch-Dependencies.ps1"
}
& "$PSScriptRoot/Restore-VrSdk.ps1" -Fetch
$loaderHash = '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4'
if ((FileSha256 $loaderArchive) -ne $loaderHash) { throw 'Unexpected BepInEx archive digest.' }

if ($IncludeMonoX86) {
    $loaderX86Name = 'BepInEx_win_x86_5.4.23.5.zip'
    $loaderX86Archive = Join-Path $repo "downloads/$loaderX86Name"
    if (!(Test-Path -LiteralPath $loaderX86Archive -PathType Leaf)) {
        Invoke-WebRequest "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/$loaderX86Name" -OutFile $loaderX86Archive
    }
    $loaderX86Hash = '37651c79e40d6f909572a4f461ac25350bb3ef8fe7fbd29f1aa8791a33b84c82'
    if ((FileSha256 $loaderX86Archive) -ne $loaderX86Hash) { throw 'Unexpected x86 BepInEx archive digest.' }
}

$stage = Join-Path $repo ('build/release-stage-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
$temporaryZip = "$archive.$([guid]::NewGuid().ToString('N')).tmp"
$template = Join-Path $PSScriptRoot 'templates/BepInEx-5.4.23.5.cfg'
$utf8 = [Text.UTF8Encoding]::new($false)
try {
    $loader = Join-Path $stage 'loader'
    Expand-Archive -LiteralPath $loaderArchive -DestinationPath $loader
    foreach ($path in 'BepInEx/core/BepInEx.dll', 'BepInEx/core/0Harmony.dll') {
        if ((FileSha256 (Join-Path $loader $path)) -ne (FileSha256 (Join-Path $repo "vendor/BepInEx/$path"))) {
            throw "Prepared dependency differs from the pinned loader: $path"
        }
    }
    if ((FileSha256 $template) -ne '3242f51c5393320a62629921512da863e47bfd837528b635c253f390c9a01c96') {
        throw 'Pinned loader configuration changed. Preserve its original bytes.'
    }

    $artifacts = Join-Path $stage 'artifacts'
    $managedFlags = @('--artifacts-path', $artifacts, '-p:DebugType=none', '-p:DebugSymbols=false',
        '-p:EnableSourceLink=false', "-p:PathMap=$stage=/_/ugevr/.build%2C$repo=/_/ugevr")
    Invoke-DotNet (@('build', (Join-Path $repo 'src/UnityVRInjector.csproj'), '-c', 'Release', '-warnaserror',
        '-p:GameManaged=') + $managedFlags)
    $injector = Join-Path $artifacts 'bin/UnityVRInjector/release/UnityVRInjector.dll'

    $requiredRuntimes = 'UnityVRRenderBridge.dll', 'UGEVR.OpenXR.dll', 'UgevrD3D11NvapiVrs.dll',
        'UgevrD3D11ShadowReuse.dll', 'UgevrUnityD3D12.dll', 'UgevrLuaBridge.dll',
        'UgevrOpenXrDepthMotion.dll', 'UgevrD3D12FoveatedVrs.dll'
    . "$PSScriptRoot/Il2CppModules.ps1"
    $requiredRuntimes += (Get-Il2CppModules).Values | ForEach-Object { $_.File }
    $il2cppFiles = 'UgevrIl2CppProxy.dll', 'UgevrIl2CppPlayer.dll'
    $nativeDirectory = Join-Path $repo 'build/runtimes'
    $playerFiles = $il2cppFiles + 'UgevrIl2CppStereoRuntime.dll','UgevrUnityD3D12.dll','UGEVR.OpenXR.dll'
    $nativeFiles = $requiredRuntimes + $il2cppFiles + @($playerFiles | ForEach-Object { "x86/$_" })
    if ($IncludeMonoX86) { $nativeFiles += 'x86/UnityVRRenderBridge.dll' }
    if ($BuildNative -or @($nativeFiles | Where-Object {
        !(Test-Path -LiteralPath (Join-Path $nativeDirectory $_) -PathType Leaf)
    }).Count -gt 0) {
        $nativeDirectory = Join-Path $stage 'runtimes'
        $toolArguments = @{ CompilerRoot = $CompilerRoot; SdkRoot = $SdkRoot; SdkVersion = $SdkVersion }
        & "$PSScriptRoot/Build-ProductionRuntimes.ps1" @toolArguments -OutputDirectory $nativeDirectory -IncludeMonoX86:$IncludeMonoX86
    }

    $publishedController = Join-Path $stage 'controller'
    $publishedFrontend = Join-Path $stage 'frontend'
    $dotnetRoot = Split-Path (Get-Command dotnet -CommandType Application).Source -Parent
    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    $publishFlags = @('-c', 'Release', '-r', 'win-x64', '--self-contained', $selfContained, '-warnaserror') + $managedFlags
    Invoke-DotNet (@('publish', (Join-Path $repo 'controller/UGEVR.Controller/UGEVR.Controller.csproj'), '-o', $publishedController) + $publishFlags)
    Invoke-DotNet (@('publish', (Join-Path $repo 'frontend/UGEVR.Frontend/UGEVR.Frontend.csproj'), '-o', $publishedFrontend) + $publishFlags)

    $null = New-Item -ItemType Directory -Path $package
    $payload = Join-Path $package 'payload'
    $app = Join-Path $package 'controller'
    $notices = Join-Path $package 'vendor'
    $null = New-Item -ItemType Directory -Path $payload, $app, $notices
    Copy-Item -LiteralPath (Join-Path $loader 'BepInEx') -Destination $payload -Recurse
    foreach ($name in '.doorstop_version', 'doorstop_config.ini', 'winhttp.dll') {
        Copy-Item -LiteralPath (Join-Path $loader $name) -Destination $payload
    }
    $plugins = Join-Path $payload 'BepInEx/plugins/UnityVRInjector'
    $config = Join-Path $payload 'BepInEx/config'
    $null = New-Item -ItemType Directory -Path $plugins, $config
    Copy-Item -LiteralPath $injector -Destination $plugins
    Copy-Item -LiteralPath $template -Destination (Join-Path $config 'BepInEx.cfg')

    $openvr = Join-Path $repo 'vendor/openvr_api.dll'
    $runtimes = $requiredRuntimes + 'openvr_api.dll'
    Copy-Item -LiteralPath $openvr -Destination $payload
    foreach ($name in $requiredRuntimes) {
        Copy-Item -LiteralPath (Join-Path $nativeDirectory $name) -Destination $payload
    }

    if ($IncludeMonoX86) {
        # The injector is AnyCPU. Only the x86 OpenVR/D3D11 bridge is supported here.
        $mono32 = Join-Path $package 'payload-x86'
        Expand-Archive -LiteralPath $loaderX86Archive -DestinationPath $mono32
        Remove-Item -LiteralPath (Join-Path $mono32 'changelog.txt')
        Copy-Item -LiteralPath (Join-Path $payload 'BepInEx/plugins') -Destination (Join-Path $mono32 'BepInEx') -Recurse
        Copy-Item -LiteralPath $config -Destination (Join-Path $mono32 'BepInEx/config') -Recurse
        Copy-Item -LiteralPath (Join-Path $nativeDirectory 'x86/UnityVRRenderBridge.dll'),
            (Join-Path $repo 'vendor/win32/openvr_api.dll') -Destination $mono32
    }

    foreach ($arch in 'x64','x86') {
        $win32 = $arch -eq 'x86'
        $folder = if ($win32) { 'payload-il2cpp-x86' } else { 'payload-il2cpp' }
        $source = if ($win32) { Join-Path $nativeDirectory 'x86' } else { $nativeDirectory }
        $api = if ($win32) { Join-Path $repo 'vendor/win32/openvr_api.dll' } else { $openvr }
        $il2cpp = Join-Path $package $folder
        $privateDir = Join-Path $il2cpp 'UGEVR'
        $null = New-Item -ItemType Directory -Path $privateDir -Force
        Copy-Item -LiteralPath (Join-Path $source 'UgevrIl2CppProxy.dll') -Destination (Join-Path $il2cpp 'version.dll')
        Copy-Item -LiteralPath (Join-Path $source 'UgevrUnityD3D12.dll') -Destination $il2cpp
        Copy-Item -LiteralPath (Join-Path $source 'UgevrIl2CppPlayer.dll'),
            (Join-Path $source 'UgevrIl2CppStereoRuntime.dll'), (Join-Path $source 'UGEVR.OpenXR.dll'), $api -Destination $privateDir
    }

    # The desktop publish supplies the shared .NET runtime for both executables.
    foreach ($item in Get-ChildItem -LiteralPath $publishedFrontend -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $app -Recurse
    }
    $controllerLibrary = 'UGEVR.Controller.dll'
    if ((FileSha256 (Join-Path $publishedController $controllerLibrary)) -ne (FileSha256 (Join-Path $app $controllerLibrary))) {
        throw 'Controller library differs between publish outputs.'
    }
    foreach ($name in 'UGEVR.Controller.exe', 'UGEVR.Controller.deps.json', 'UGEVR.Controller.runtimeconfig.json') {
        Copy-Item -LiteralPath (Join-Path $publishedController $name) -Destination $app -Force
    }
    if (!$FrameworkDependent) {
        # The frontend's controller queries invoke dotnet with the controller DLL.
        # Windows resolves this private host from the frontend executable directory.
        $runtimeConfig = Get-Content -Raw -LiteralPath (Join-Path $app 'UGEVR.Controller.runtimeconfig.json') | ConvertFrom-Json
        $coreFramework = $runtimeConfig.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }
        $hostFxr = Join-Path $app "host/fxr/$($coreFramework.version)"
        $null = New-Item -ItemType Directory -Path $hostFxr
        Copy-Item -LiteralPath (Join-Path $dotnetRoot 'dotnet.exe') -Destination $app
        Copy-Item -LiteralPath (Join-Path $app 'hostfxr.dll') -Destination $hostFxr
    }

    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination $package
    foreach ($name in 'BepInEx-LICENSE', 'Valve-OpenVR-LICENSE', 'OpenVR-commit.txt') {
        Copy-Item -LiteralPath (Join-Path $repo "vendor/$name") -Destination $notices
    }
    Copy-Item -LiteralPath (Join-Path $repo 'vendor/openxr/LICENSE') -Destination (Join-Path $notices 'OpenXR-LICENSE')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt') -Destination (Join-Path $notices 'DotNet-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination (Join-Path $notices 'DotNet-ThirdPartyNotices.txt')

    $runtimeInstructions = if ($FrameworkDependent) { 'Install the .NET 10 Runtime (x64).' }
        else { 'The .NET 10 Runtime is included. No PowerShell installation is required.' }
    $readme = @(
        "UGEVR $Version", '',
        '1. Extract the whole ZIP to a folder outside your game directory.',
        '2. Start controller\UGEVR.Frontend.exe and select your Unity game.',
        '   For console commands, run controller\UGEVR.Frontend.Cli.exe.',
        '3. Review the launch and keep this folder in place until the game exits.', '',
        'Windows x64, the Visual C++ runtime, and a compatible VR runtime are required.',
        $runtimeInstructions, '',
        'The controller deploys the payload for each session and restores owned files after the game exits.',
        'Leave game files alone during the session so the controller can verify and restore them.'
        if ($IncludeMonoX86) { 'For x86 Mono, use payload-x86 with OpenVR and D3D11.' }
        'For command-line use, run controller\UGEVR.Controller.exe help and pass payload (x64 Mono), payload-il2cpp (x64 IL2CPP) or payload-il2cpp-x86 (x86 IL2CPP) as --distribution-root.'
    ) -join "`n"
    [IO.File]::WriteAllText((Join-Path $package 'README.txt'), "$readme`n", $utf8)

    $manifest = @(
        'schema_version: 1'
        ('version: ' + (ConvertTo-Json -InputObject $Version -Compress))
        "source_revision: `"$revision`""
        "source_dirty: $($dirty.ToString().ToLowerInvariant())"
        'runtime_identifier: "win-x64"'
        "self_contained: $selfContained"
        'unity_references: "public-stubs"'
        'loader_version: "5.4.23.5"'
        "loader_sha256: `"$loaderHash`""
        if ($IncludeMonoX86) { "loader_x86_sha256: `"$loaderX86Hash`"" }
        'native_runtimes:'
        foreach ($name in $runtimes) { "  - `"$name`"" }
        'files:'
        foreach ($relative in PackagePaths $package) {
            '  - path: ' + (ConvertTo-Json -InputObject $relative -Compress)
            '    sha256: "' + (FileSha256 (Join-Path $package $relative)) + '"'
        }
    )
    [IO.File]::WriteAllText((Join-Path $package 'distribution.yaml'), (($manifest -join "`n") + "`n"), $utf8)

    $zip = [IO.Compression.ZipFile]::Open($temporaryZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $timestamp = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        foreach ($relative in PackagePaths $package) {
            $entry = $zip.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $timestamp
            $entry.ExternalAttributes = 0
            $inputFile = [IO.File]::OpenRead((Join-Path $package $relative))
            try {
                $outputFile = $entry.Open()
                try { $inputFile.CopyTo($outputFile) } finally { $outputFile.Dispose() }
            } finally { $inputFile.Dispose() }
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($temporaryZip, $archive)
    Write-Output "archive: $archive"
    Write-Output "sha256: $(FileSha256 $archive)"
} finally {
    if (Test-Path -LiteralPath $temporaryZip) { Remove-Item -LiteralPath $temporaryZip }
    $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
    $buildDirectory = (Resolve-Path -LiteralPath (Join-Path $repo 'build')).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $buildDirectory -and
        [IO.Path]::GetFileName($resolvedStage) -match '^release-stage-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
