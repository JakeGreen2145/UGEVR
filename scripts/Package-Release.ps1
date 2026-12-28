#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Version,
    [switch]$FrameworkDependent,
    [switch]$BuildNative,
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

function FindRuntime([string]$Name, [switch]$PreferBuild) {
    $directories = if ($PreferBuild) { 'build', 'build/runtimes' } else { 'build/runtimes', 'build' }
    foreach ($directory in $directories) {
        $candidate = Join-Path $repo "$directory/$Name"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    if ($Name -eq 'openvr_api.dll') { return (Join-Path $repo 'vendor/openvr_api.dll') }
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

    $requiredRuntimes = 'UnityVRRenderBridge.dll', 'UgevrD3D11NvapiVrs.dll', 'openvr_api.dll'
    $nativeBuild = $BuildNative -or @($requiredRuntimes | Where-Object { !(FindRuntime $_) }).Count -gt 0
    if ($nativeBuild) {
        # Build-Prototype also checks a Managed directory. Supply the stubs
        # just built so its existing native build can run on a clean machine.
        $referenceDirectory = Join-Path $stage 'unity-references'
        $null = New-Item -ItemType Directory -Path $referenceDirectory
        foreach ($module in Get-ChildItem -LiteralPath (Join-Path $artifacts 'bin') -Directory -Filter 'UnityEngine*') {
            Copy-Item -LiteralPath (Join-Path $module.FullName "release/$($module.Name).dll") -Destination $referenceDirectory
        }
        $toolArguments = @{ CompilerRoot = $CompilerRoot; SdkRoot = $SdkRoot; SdkVersion = $SdkVersion }
        & "$PSScriptRoot/Build-Prototype.ps1" @toolArguments -GameManaged $referenceDirectory -DistributionBuild
    }
    if ($BuildNative) {
        $openxr = Join-Path $stage 'openxr'
        $tools = & "$PSScriptRoot/Resolve-BuildTools.ps1" @toolArguments
        & "$PSScriptRoot/Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory $openxr -IncludePoseSdk
    }

    $publishedController = Join-Path $stage 'controller'
    $publishedFrontend = Join-Path $stage 'frontend'
    $dotnetRoot = Split-Path (Get-Command dotnet -CommandType Application).Source -Parent
    $selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
    $publishFlags = @('-c', 'Release', '-r', 'win-x64', '--self-contained', $selfContained, '-warnaserror') + $managedFlags
    Invoke-DotNet (@('publish', (Join-Path $repo 'controller/UGEVR.Controller/UGEVR.Controller.csproj'), '-o', $publishedController) + $publishFlags)
    Invoke-DotNet (@('publish', (Join-Path $repo 'frontend/UGEVR.Frontend/UGEVR.Frontend.csproj'), '-o', $publishedFrontend,
        '-p:UgevrDesktop=true', '-p:DisableWinExeOutputInference=true') + $publishFlags)

    $null = New-Item -ItemType Directory -Path $package
    $payload = Join-Path $package 'payload'
    $app = Join-Path $package 'controller'
    $scripts = Join-Path $package 'scripts'
    $notices = Join-Path $package 'vendor'
    $null = New-Item -ItemType Directory -Path $payload, $app, $scripts, $notices
    Copy-Item -LiteralPath (Join-Path $loader 'BepInEx') -Destination $payload -Recurse
    foreach ($name in '.doorstop_version', 'doorstop_config.ini', 'winhttp.dll') {
        Copy-Item -LiteralPath (Join-Path $loader $name) -Destination $payload
    }
    $plugins = Join-Path $payload 'BepInEx/plugins/UnityVRInjector'
    $config = Join-Path $payload 'BepInEx/config'
    $null = New-Item -ItemType Directory -Path $plugins, $config
    Copy-Item -LiteralPath $injector -Destination $plugins
    Copy-Item -LiteralPath $template -Destination (Join-Path $config 'BepInEx.cfg')

    . "$PSScriptRoot/Il2CppModules.ps1"
    $optionalRuntimes = @('UGEVR.OpenXR.dll', 'UgevrUnityD3D12.dll', 'UgevrLuaBridge.dll', 'UniversalNativeInput.dll',
        'UgevrOpenXrDepthMotion.dll', 'UgevrD3D12FoveatedVrs.dll')
    $optionalRuntimes += (Get-Il2CppModules).Values | ForEach-Object { $_.File }
    $runtimes = foreach ($name in $requiredRuntimes + $optionalRuntimes) {
        $source = if ($BuildNative -and $name -eq 'UGEVR.OpenXR.dll') { Join-Path $openxr $name }
            else { FindRuntime $name -PreferBuild:$nativeBuild }
        if ($source) {
            Copy-Item -LiteralPath $source -Destination $payload
            $name
        } elseif ($name -in $requiredRuntimes) {
            throw "Required runtime output is missing: $name"
        }
    }
    # The desktop publish supplies the complete runtime, including desktop
    # variants of some assemblies from the core-only controller publish.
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

    # The desktop verifies these paths and passes Deploy-Session.ps1 to the
    # controller. This header selects its native backend in this release.
    $script = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Deploy-Session.ps1'))
    [IO.File]::WriteAllText((Join-Path $scripts 'Deploy-Session.ps1'), "# UGEVR release: native session deployment`n$script", $utf8)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Deployment-Receipt.ps1') -Destination $scripts
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD_PARTY_NOTICES.md') -Destination $package
    foreach ($name in 'BepInEx-LICENSE', 'Valve-OpenVR-LICENSE', 'OpenVR-commit.txt') {
        Copy-Item -LiteralPath (Join-Path $repo "vendor/$name") -Destination $notices
    }
    Copy-Item -LiteralPath (Join-Path $repo 'vendor/openxr/LICENSE') -Destination (Join-Path $notices 'OpenXR-LICENSE')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt') -Destination (Join-Path $notices 'DotNet-LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination (Join-Path $notices 'DotNet-ThirdPartyNotices.txt')

    $runtimeInstructions = if ($FrameworkDependent) { 'Install the .NET 10 Desktop Runtime (x64).' }
        else { 'The .NET 10 Desktop Runtime is included. No PowerShell installation is required.' }
    $readme = @(
        "UGEVR $Version", '',
        '1. Extract the whole ZIP to a folder outside your game directory.',
        '2. Start controller\UGEVR.Frontend.exe and select your Mono Unity game.',
        '3. Review the launch and keep this folder in place until the game exits.', '',
        'Windows x64, the Visual C++ runtime, and a configured OpenVR runtime are required.',
        $runtimeInstructions, '',
        'The controller deploys the payload for each session and restores owned files after the game exits.',
        'Leave game files alone during the session so the controller can verify and restore them.',
        'For command-line use, run controller\UGEVR.Controller.exe help and pass payload as --distribution-root.'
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
