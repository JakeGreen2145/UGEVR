# The session test expects DLLs in this order, then 2021 mocks, then 6000 mocks.
param(
    [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion,
    [Parameter(Mandatory)] [string]$Name,
    [ValidateSet('Bridge','Abi','Client','Session')] [string]$Mode = 'Bridge',
    [string]$Mock, [string[]]$Sources, [switch]$PassMockPaths
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$abi = [ordered]@{
    StereoRuntime = @{
        Runtime = 'StereoRuntime'; Mock = 'StereoAbi'; MockSource = 'StereoAbi'
        Defines = '/DUGEVR_IL2CPP_STEREO_ABI_EXPORTS','/DUGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS'
        Sources = 'RuntimeApi','RenderTextureBridge','EyeTexturePool','CameraDiscovery','TransformHierarchy','IcallBridge','SrpDiscovery','StereoCoordinator','StereoRuntimeHost','StereoRuntimeAbi'
        Prefix = 'UgevrIl2Cpp_'
        Exports = 'GetAbiVersion','Initialize','PollSrp','RenderStereoFrame','RetireFrameLease','Shutdown','ReadDiagnostics'
    }
    CanvasInput = @{
        Runtime = 'CanvasInput'; Mock = 'CanvasInput'; MockSource = 'CanvasInput'
        Defines = '/DUGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS'
        Sources = 'RuntimeApi','CanvasDiscovery','InputBridge','CanvasInputAbi'
        Prefix = 'UgevrIl2CppCI_'
        Exports = 'GetAbiVersion','Initialize','Shutdown','ReadDiagnostics','InspectCanvas','ConvertOverlayToCamera','RestoreCanvas','RestoreAllCanvases','GetAxisRaw','GetKeyInt','GetMouseButton','GetMousePosition','ResetInputAxes','ProbeJoystickCount'
    }
    CameraRig = @{
        Runtime = 'CameraRig'; Mock = 'Rig'; MockSource = 'Rig'
        Defines = '/DUGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS'
        Sources = 'RuntimeApi','CameraRigBridge','CameraRigAbi'
        Prefix = 'UgevrIl2CppRig_'
        Exports = 'GetAbiVersion','Initialize','Shutdown','ReadDiagnostics','ReadWorldPose','ReadLocalPose','WriteWorldPose','WriteLocalPose','RestoreMount','RestoreAll'
    }
    SceneDiscovery = @{
        Runtime = 'SceneDiscovery'; Mock = 'Scene'; MockSource = 'Scene'
        Defines = '/DUGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS'
        Sources = 'RuntimeApi','SceneObjectDiscovery','SceneDiscoveryAbi'
        Prefix = 'UgevrIl2CppScene_'
        Exports = 'GetAbiVersion','Initialize','PollScene','ReadDiagnostics','Shutdown'
    }
    DepthTexture = @{
        Runtime = 'DepthTexture'; Mock = 'Depth'; MockSource = 'Depth'
        Defines = '/DUGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS'
        Sources = 'RuntimeApi','DepthTextureDiscovery','DepthTextureAbi'
        Prefix = 'UgevrIl2CppDepth_'
        Exports = 'GetAbiVersion','Initialize','Shutdown','ReadDiagnostics','ReadDepthTextureMode','ConfigureDepthTextureMode','RestoreCamera','RestoreAll','QueryGlobalTextures'
    }
    AudioListener = @{
        Runtime = 'AudioListener'; Mock = 'Audio'; MockSource = 'AudioListener'
        Defines = '/DUGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS'
        Sources = 'RuntimeApi','AudioListenerBridge','AudioListenerAbi'
        Prefix = 'UgevrIl2CppAudio_'
        Exports = 'GetAbiVersion','Initialize','Shutdown','ReadDiagnostics','DiscoverActiveListener','ReadListenerPose','SyncActiveListenerPose','SyncListenerPose','RestoreListener','RestoreAll'
    }
    TimeAndPhysics = @{
        Runtime = 'TimePhysics'; Mock = 'Time'; MockSource = 'Time'
        Defines = '/DUGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS'
        Sources = 'RuntimeApi','TimeAndPhysicsBridge','TimeAndPhysicsAbi'
        Prefix = 'UgevrIl2CppTime_'
        Exports = 'GetAbiVersion','Initialize','Shutdown','ReadDiagnostics','ReadTelemetry','ApplyFixedDeltaTime','ApplyRefreshRateHz','RestoreFixedDeltaTime'
    }
}

function Build-ContractBinary([string]$File, [string[]]$Inputs, [string[]]$Flags = @()) {
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    if ($File.EndsWith('.dll')) { $options += '/LD' }
    & $tools.Compiler @options @Flags "/Fe$File" @Inputs
    if ($LASTEXITCODE) { throw "$File compilation failed." }
}

function Assert-ContractExports($File, $Definition) {
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    $report = & $dumpbin /NOLOGO /EXPORTS $File | Out-String
    if ($LASTEXITCODE) { throw "dumpbin failed for $File." }
    foreach ($suffix in $Definition.Exports) {
        $symbol = $Definition.Prefix + $suffix
        if ($report -cnotmatch "(?m)\b$([regex]::Escape($symbol))\b") { throw "Missing $symbol in $File." }
    }
    if ($report -notmatch "(?m)^\s*$($Definition.Exports.Count) number of functions\b") {
        throw "Unexpected export count in $File."
    }
}

function Build-MockPair([string]$Stem, [string]$Source) {
    $inputFile = "$repo\tests\native\MockIl2Cpp$($Source)Dll.cpp"
    Build-ContractBinary "MockIl2Cpp$($Stem)2021.dll" $inputFile
    Build-ContractBinary "MockIl2Cpp$($Stem)6000.dll" $inputFile '/DMOCK_UNITY_6000'
    if ($Stem -eq 'CameraStack') {
        Build-ContractBinary 'MockIl2CppCameraStackStripped.dll' $inputFile '/DMOCK_STRIPPED_ENUM'
    }
}

function Invoke-ManagedContract([string]$Project, [string[]]$Libraries) {
    $managed = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\$Project\$Project.csproj" -c Release -o $managed --nologo -nr:false -p:UseSharedCompilation=false -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw "$Project build failed." }
    & "$managed\$Project.exe" @Libraries
    if ($LASTEXITCODE) { throw "$Project managed contract failed." }
}

$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldReuse = $env:MSBUILDDISABLENODEREUSE
$build = [IO.Path]::GetFullPath((Join-Path $repo 'build'))
$output = New-Item -ItemType Directory -Path (Join-Path $build ("il2cpp-" + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $env:MSBUILDDISABLENODEREUSE = '1'
    if ($Mode -eq 'Bridge') {
        Build-MockPair $Mock $Mock
        $inputs = @($Sources | ForEach-Object { "$repo\src\Il2Cpp$_.cpp" })
        $inputs += "$repo\tests\native\Il2Cpp$($Name)Contract.cpp"
        Build-ContractBinary "Il2Cpp$($Name)Contract.exe" $inputs
        $mockPaths = @()
        if ($PassMockPaths) {
            $mockPaths = '2021','6000' | ForEach-Object { Join-Path $output.FullName "MockIl2Cpp$Mock$_.dll" }
        }
        & ".\Il2Cpp$($Name)Contract.exe" @mockPaths
        if ($LASTEXITCODE) { throw "$Name contract failed." }
        return
    }

    $runtimes = @()
    $direct = @()
    $injected = @()
    $targets = if ($Mode -eq 'Session') { $abi.Keys } else { $Name }
    foreach ($target in $targets) {
        $definition = $abi[$target]
        if (!$definition) { throw "Unknown IL2CPP contract $target." }
        $inputs = @($definition.Sources | ForEach-Object { "$repo\src\Il2Cpp$_.cpp" })
        $dll = "UgevrIl2Cpp$($definition.Runtime).dll"
        Build-ContractBinary $dll $inputs $definition.Defines
        Assert-ContractExports $dll $definition
        Build-MockPair $definition.Mock $definition.MockSource
        $runtimes += Join-Path $output.FullName $dll
        $direct += Join-Path $output.FullName "MockIl2Cpp$($definition.Mock)2021.dll"
        $injected += Join-Path $output.FullName "MockIl2Cpp$($definition.Mock)6000.dll"
    }
    if ($Mode -eq 'Session') {
        Invoke-ManagedContract 'Il2CppVrSession' ($runtimes + $direct + $injected)
    } elseif ($Mode -eq 'Client') {
        Invoke-ManagedContract "Il2Cpp$($definition.Runtime)" ($runtimes + $direct + $injected)
    } else {
        $test = "$repo\tests\native\Il2Cpp$($Name)AbiContract.cpp"
        $dynamicArgs = @()
        $staticArgs = @()
        $staticFlags = @('/DUGEVR_STATIC_ZERO_ALLOC_PROBE')
        if ($Name -in 'AudioListener','DepthTexture','TimeAndPhysics') {
            $dynamicArgs = $runtimes + $direct + $injected
            $staticArgs = $direct + $injected
            $staticFlags += $definition.Defines
        }
        Build-ContractBinary "Il2Cpp$($Name)AbiContract.exe" $test
        & ".\Il2Cpp$($Name)AbiContract.exe" @dynamicArgs
        if ($LASTEXITCODE) { throw "$Name dynamic contract failed." }
        if ($Name -ne 'StereoRuntime') {
            Build-ContractBinary "Il2Cpp$($Name)AbiZeroAlloc.exe" ($inputs + $test) $staticFlags
            & ".\Il2Cpp$($Name)AbiZeroAlloc.exe" @staticArgs
            if ($LASTEXITCODE) { throw "$Name zero allocation probe failed." }
        }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:MSBUILDDISABLENODEREUSE = $oldReuse
    Pop-Location
    if ($output.Parent.FullName -ne $build) { throw 'Unexpected test output path.' }
    Remove-Item -LiteralPath $output.FullName -Recurse -Force
}
