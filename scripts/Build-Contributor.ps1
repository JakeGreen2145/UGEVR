#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$EditorPath,
    [Parameter(Mandatory)][string]$BepInExArchive,
    [string]$PackageCache = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME\.nuget\packages" }),
    [string]$CompilerRoot, [string]$SdkRoot,
    [string]$LuaSourceArchive,
    [switch]$IncludeFrontend
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $root) { throw 'Destination exists. Choose a new private directory.' }
function Assert-InputHash($Path, $Expected) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-FileHash -LiteralPath $Path).Hash -ne $Expected) {
        throw "Missing or mismatched pinned input: $Path"
    }
}

$lua = $null
if ($PSBoundParameters.ContainsKey('LuaSourceArchive')) {
    $luaHash = '4F18DDAE154E793E46EEAB727C59EF1C0C0C2B744E7B94219710D76F530629AE'
    Assert-InputHash $LuaSourceArchive $luaHash
    $luaArchive = (Get-Item -LiteralPath $LuaSourceArchive).FullName
    $tar = Join-Path ([Environment]::SystemDirectory) 'tar.exe'
    $tarHash = (Get-FileHash -LiteralPath $tar).Hash
    $tarVersion = & $tar --version
    if ($LASTEXITCODE -or !$tarVersion) { throw 'Windows tar version lookup failed.' }
    $lua = [ordered]@{
        version = '5.4.8'
        sourceArchiveSha256 = $luaHash
        tarVersion = $tarVersion
        tarSha256 = $tarHash
    }
}

$editor = Get-Item -LiteralPath $EditorPath
$unity = '2019.4.31f1_bd5abf232a62'
if ($editor.Name -ne 'Unity.exe' -or $editor.VersionInfo.ProductVersion -ne $unity) {
    throw "Expected Unity.exe from $unity"
}
$managed = Join-Path $editor.DirectoryName 'Data\Managed\UnityEngine'
$references = [ordered]@{
    'UnityEngine.dll' = 'A9467DF5A95009E585027A12995D9ECD825B53741192977265DC3127E8C72397'
    'UnityEngine.CoreModule.dll' = '2C1083488E5B9D4B3B1BE65E2123FA67842DBAE134B6D47121E4894F10E48D9B'
    'UnityEngine.ImageConversionModule.dll' = '4D1879B7C2B09BD259F62480D73A76659995C8EF64B3BA0F56AF6EAC865B18A0'
    'UnityEngine.PhysicsModule.dll' = '0C1B678CA171ACCAA7F0C9D2219F4BA073BABA2C09F0E4114AAF81C4FDD4DF6F'
    'UnityEngine.UIModule.dll' = 'AA7048768202D7ED401E73EE56CFF194A1AFD3AB5F0CC71253E407DFFC73DEB7'
}
foreach ($name in $references.Keys) { Assert-InputHash "$managed\$name" $references[$name] }
$loaderHash = '82F9878551030F54657792C0740D9D51A09500EEAE1FBA21106B0C441E6732C4'
$loader = (Get-Item -LiteralPath $BepInExArchive).FullName
Assert-InputHash $loader $loaderHash
$packages = [ordered]@{
    'microsoft.netframework.referenceassemblies' = '141A093F90C7645D101CCD312E6F727781C965540EB92A52280F95411A698441'
    'microsoft.netframework.referenceassemblies.net35' = 'B16156111A88670D91A757FBD465FCB4856E034B1A4D523AE2C41A470F3578F9'
}
foreach ($id in $packages.Keys) { Assert-InputHash "$PackageCache\$id\1.0.3\$id.1.0.3.nupkg" $packages[$id] }
$sdk = '10.0.16299.0'
if ($CompilerRoot) { $CompilerRoot = (Get-Item -LiteralPath $CompilerRoot).FullName }
if ($SdkRoot) { $SdkRoot = (Get-Item -LiteralPath $SdkRoot).FullName }
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $sdk
$compiler = Get-Item -LiteralPath $tools.Compiler
if ($compiler.Directory.Parent.Parent.Parent.Name -ne '14.29.30133') { throw 'Select MSVC 14.29.30133 with -CompilerRoot.' }
$revision = git -C $repo rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot identify source commit.' }

# Only committed inputs, with fresh intermediates even when the checkout has stale bin/obj.
New-Item -ItemType Directory -Path $root,"$root\feed","$root\out" | Out-Null
foreach ($id in $packages.Keys) { Copy-Item -LiteralPath "$PackageCache\$id\1.0.3\$id.1.0.3.nupkg" -Destination "$root\feed" }
$sourcePaths = @("src","sdk","controller/UGEVR.Controller","vendor","scripts/Restore-VrSdk.ps1","tests/PoseSdk","tests/ContributorBuild")
if ($IncludeFrontend) { $sourcePaths += "frontend/UGEVR.Frontend" }
git -C $repo archive --format=zip "--output=$root\source.zip" $revision @sourcePaths
if ($LASTEXITCODE) { throw 'Source export failed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("$root\source.zip", "$root\work")
& "$root\work\scripts\Restore-VrSdk.ps1" -FromVendor "$repo\vendor"
[IO.Compression.ZipFile]::ExtractToDirectory($loader, "$root\work\vendor\BepInEx")
'{"sdk":{"version":"10.0.300","rollForward":"disable"}}' | Set-Content "$root\global.json" -Encoding ASCII

'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content "$root\NuGet.Config" -Encoding ASCII

function Build-Managed($Project) {
    & dotnet build $Project @args -c Release -m:1 -nr:false --configfile "$root\NuGet.Config" --source "$root\feed" --packages "$root\packages" -p:NuGetAudit=false -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false -p:ImportDirectoryPackagesProps=false `
        "-p:GameManaged=$managed" "-p:PathMap=$root=/_/ugevr" -p:UseSharedCompilation=false -p:ConcurrentBuild=false
    if ($LASTEXITCODE) { throw "Managed build failed: $Project" }
}
$saved = @{}
foreach ($key in 'UGEVR_GAME_MANAGED','GameManaged','INCLUDE','LIB','CL','_CL_','LINK','_LINK_','DOTNET_PROCESSOR_COUNT','MSBUILDDISABLENODEREUSE') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
    [Environment]::SetEnvironmentVariable($key, $null)
}
Push-Location -LiteralPath "$root\work"
try {
    $env:DOTNET_PROCESSOR_COUNT = '1'
    Build-Managed src\UnityVRInjector.csproj
    Build-Managed controller\UGEVR.Controller\UGEVR.Controller.csproj
    if ($IncludeFrontend) {
        Build-Managed frontend\UGEVR.Frontend\UGEVR.Frontend.csproj '-p:BuildProjectReferences=false' '-p:UseAppHost=false'
    }
    Build-Managed sdk\managed\UGEVR.Pose.csproj '-p:TargetFrameworks=net35'
    Build-Managed tests\ContributorBuild\PoseRegistration.csproj
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $compiler.FullName /nologo /LD /EHs /std:c++17 /MD /O2 /Z7 /experimental:deterministic "/pathmap:$root=/_/ugevr" /Isdk\include /Isdk\host `
        src\RenderBridge.cpp src\D3D11HiddenAreaDepth.cpp src\D3D11SpatialUpscaler.cpp src\OpenVrPoseHost.cpp sdk\host\PosePublisher.cpp vendor\openvr_api.lib `
        /FeUnityVRRenderBridge.dll /link /MACHINE:X64 /Brepro /DEBUG:FULL /OPT:REF /OPT:ICF /PDBALTPATH:UnityVRRenderBridge.pdb
    if ($LASTEXITCODE) { throw 'Native bridge build failed.' }
    & $compiler.FullName /nologo /O2 /W4 /WX /experimental:deterministic "/pathmap:$root=/_/ugevr" /Isdk\include /TC /c tests\PoseSdk\client.c /Fopose-client.obj
    if ($LASTEXITCODE) { throw 'Standalone C pose client build failed.' }

    $out = "$root\out"
    Copy-Item -LiteralPath UnityVRRenderBridge.dll,UnityVRRenderBridge.pdb,pose-client.obj -Destination $out
    foreach ($base in 'src\bin\Release\net35\UnityVRInjector',
                       'sdk\managed\bin\Release\net35\UGEVR.Pose',
                       'tests\ContributorBuild\bin\Release\net35\PoseRegistration') {
        Copy-Item -LiteralPath "$base.dll","$base.pdb" -Destination $out
    }
    foreach ($suffix in 'dll','pdb','exe','deps.json','runtimeconfig.json') {
        Copy-Item -LiteralPath "controller\UGEVR.Controller\bin\Release\net10.0\UGEVR.Controller.$suffix" -Destination $out
    }
    if ($IncludeFrontend) {
        $frontend = "frontend\UGEVR.Frontend\bin\Release\net10.0"
        if ((Get-FileHash -LiteralPath "$frontend\UGEVR.Controller.dll").Hash -ne
            (Get-FileHash -LiteralPath "$out\UGEVR.Controller.dll").Hash) {
            throw "Frontend did not resolve the exact contributor controller."
        }
        foreach ($suffix in "dll","pdb","deps.json","runtimeconfig.json") {
            Copy-Item -LiteralPath "$frontend\UGEVR.Frontend.$suffix" -Destination $out
        }
    }
    if ($lua) {
        & .\sdk\lua\build.ps1 -ContributorArchive $luaArchive -ContributorOutput $out -Compiler $compiler.FullName -PathMapRoot $root -Tar $tar
    }
    $hashes = [ordered]@{}
    foreach ($file in Get-ChildItem -LiteralPath $out -File | Sort-Object Name) {
        $hashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $provenance = [ordered]@{
        revision = $revision
        dotnet = (dotnet --version)
        compiler = $compiler.VersionInfo.FileVersion
        windowsSdk = $sdk
        unity = $unity
        unityReferenceSet = "unity-2019.4.31f1-full"
        unitySha256 = $references
        bepInExSha256 = $loaderHash
        nuget103Sha256 = $packages
        outputSha256 = $hashes
    }
    if ($lua) { $provenance.luaOfflineExample = $lua }
    if ($IncludeFrontend) { $provenance.consoleFrontend = $true }
    $provenance | ConvertTo-Json -Depth 4 | Set-Content "$root\provenance.json" -Encoding UTF8
} finally {
    Pop-Location
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
}
