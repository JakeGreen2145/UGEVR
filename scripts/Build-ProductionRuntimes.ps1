# Build in isolation. Publish only verified DLLs and never clear a caller's directory.
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$IncludeMonoX86,
    [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
# Windows PowerShell can bind default parameters before setting PSScriptRoot.
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo 'build\runtimes' }
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
& "$PSScriptRoot\Restore-VrSdk.ps1"
$architecture = 'x64'
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
$inputAbi = 'UgevrInput_SetRoutingProfile','UgevrInput_SetSixDofOwnership','UgevrInput_UpdateVrControllers',
    'UgevrInput_BeginUnityFrame','UgevrInput_ReadDiagnostics','UgevrInput_ReadGamepad','UgevrInput_SetVibration','UgevrInput_Reset'
$poseAbi = 'CreatePosePublisher','PublishTrackingHead','DestroyPosePublisher'
$abi = [ordered]@{
    'UnityVRRenderBridge.dll' = $inputAbi + $poseAbi + @('GetRenderEventFunc','SetEyeTextures','SetFrameState',
        'ClaimNextPose','WaitForPoseCompletion','GetNativeFrameDiagnostics','GetFencedDrainGeneration','UgevrDetachOpenVrRuntime',
        'UgevrReadHiddenAreaMesh','UgevrPrepareHiddenAreaD3D11','UgevrGetHiddenAreaRenderEventFunc')
    'UgevrD3D11NvapiVrs.dll' = 'UgevrNv_GetAbiVersion','UgevrNv_Initialize','UgevrNv_QueueEye','UgevrNv_Shutdown','UgevrNv_IsCleanupPending'
    'UgevrD3D11ShadowReuse.dll' = 'UgevrShadow_GetAbiVersion','UgevrShadow_GetRenderEventFunc','UgevrShadow_GetSimpleRenderEventFunc','UgevrShadow_QueueCapture','UgevrShadow_ReadReceipt','UgevrShadow_Reset'
    # Build-OpenXRD3D11Host also verifies the complete host, gaze, actions and depth exports.
    'UGEVR.OpenXR.dll' = $inputAbi + $poseAbi + @('UgevrXr11Create','UgevrXr11EnableActions','UgevrXr11ReadActions')
    'UgevrUnityD3D12.dll' = 'UnityPluginLoad','UnityPluginUnload','XRSDKPreInit','UgevrD3D12Status','UgevrD3D12Copy',
        'UgevrD3D12Poll','UgevrD3D12Cancel','UgevrD3D12Drain','UgevrD3D12OpenVR','UgevrD3D12Outcome',
        'UgevrD3D12OpenVRBinding','UgevrD3D12XR','UgevrD3D12XRStatus','UgevrD3D12XRFinishWarp','UgevrD3D12StartXRWithGaze',
        'UgevrD3D12SyncXRHam','UgevrD3D12ReadXRHam',
        'UgevrD3D12StartMotion','UgevrD3D12ReadActions','UgevrD3D12Haptic',
        'UgevrD3D12HamUpload','UgevrD3D12HamQueue','UgevrD3D12HamClear','UgevrD3D12CasIsAvailable',
        'UgevrD3D12CasFailed','UgevrD3D12CasQueuePair','UgevrD3D12CancelPass',
        'UgevrD3D12VrsAvailable','UgevrD3D12VrsQueue','UgevrD3D12VrsQueueGaze','UgevrD3D12VrsStatus',
        'UgevrOpenXrGazeAvailable','UgevrReadOpenXrGaze'
    'UgevrOpenXrDepthMotion.dll' = 'UgevrDepth_InitializeD3D11','UgevrDepth_InitializeD3D12','UgevrDepth_Shutdown'
    'UgevrD3D12FoveatedVrs.dll' = 'UgevrVrs_GetAbiVersion','UgevrVrs_Initialize','UgevrVrs_Shutdown'
    'UgevrLuaBridge.dll' = 'LuaCreate','LuaLoad','LuaReport','LuaSettings','LuaEyeResize','LuaRelease',
        'CreateActionsLua','ConfigureActionsLua','LoadActionsLua','InvokeActionsLua','ActionsLuaError','ReleaseActionsLua'
}
. "$PSScriptRoot/Il2CppModules.ps1"
$modules = Get-Il2CppModules
$outputFiles = @($abi.Keys) + @($modules.Values | ForEach-Object { $_.File }) +
    @('UgevrIl2CppProxy.dll', 'UgevrIl2CppPlayer.dll')
$x86Files = 'UgevrIl2CppProxy.dll','UgevrIl2CppPlayer.dll',$modules.StereoRuntime.File,'UgevrUnityD3D12.dll','UGEVR.OpenXR.dll'
$allowedX86Files = $x86Files + 'UnityVRRenderBridge.dll'
$x86Destination = Join-Path $destination 'x86'
if (Test-Path -LiteralPath $destination) {
    foreach ($entry in Get-ChildItem -LiteralPath $destination -Force) {
        if ($entry.Name -eq 'x86' -and $entry.PSIsContainer -and !($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            foreach ($file in Get-ChildItem -LiteralPath $entry.FullName -Force) {
                if ($file.Name -notin $allowedX86Files -or $file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                    throw "Unexpected x86 runtime output entry: $file"
                }
            }
            continue
        }
        if ($entry.Name -notin $outputFiles -or $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Choose an empty or previous runtime output directory. Unexpected entry: $entry"
        }
    }
}

function Get-PinnedSource($Url, $Name, $Digest) {
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $Name -TimeoutSec 60
    if ((Get-FileHash -LiteralPath $Name -Algorithm SHA256).Hash -ne $Digest) { throw "Unexpected digest for $Name" }
}
function Build-Runtime($Name, $Sources, $Flags, $LinkOptions = @()) {
    & $tools.Compiler /nologo /LD /std:c++17 /MD /O2 /WX @Flags @Sources "/Fe$Name" /link "/MACHINE:$architecture" /Brepro @LinkOptions
    if ($LASTEXITCODE) { throw "Compilation failed for $Name" }
}
function Test-Runtime($Name, $Expected) {
    if (!(Test-Path -LiteralPath $Name -PathType Leaf)) { throw "Missing $Name" }
    $headers = & $dumpbin /nologo /headers $Name
    $machine = if ($architecture -eq 'x86') { '14C' } else { '8664' }
    $format = if ($architecture -eq 'x86') { '10B' } else { '20B' }
    if ($LASTEXITCODE -or !($headers -match "^\s*$machine machine \($architecture\)") -or
        !($headers -match "^\s*$format magic #") -or !($headers -match '^\s*DLL\s*$')) {
        throw "Expected an $architecture PE DLL: $Name"
    }
    $exports = & $dumpbin /nologo /exports $Name
    if ($LASTEXITCODE) { throw "Cannot inspect $Name" }
    if ($Name -eq 'UgevrIl2CppProxy.dll') {
        if (!($exports -match '^\s*18 number of names$')) { throw "Unexpected proxy exports in $Name" }
        for ($index = 0; $index -lt $Expected.Count; ++$index) {
            $ordinal = $index + 1
            $symbol = $Expected[$index]
            $target = if ($ordinal -in 12,13,18) { '[0-9A-F]+\s+' + $symbol } else {
                "$symbol \(forwarded to KERNELBASE\.$symbol\)"
            }
            if (!($exports -cmatch "^\s*$ordinal\s+[0-9A-F]+\s+$target\s*$")) {
                throw "Expected $symbol at ordinal $ordinal in $Name"
            }
        }
    } else {
        foreach ($symbol in $Expected) {
            if (!($exports -cmatch "\s$symbol\s*$")) { throw "Missing $symbol in $Name" }
        }
    }
    Write-Output "Verified $architecture DLL and exports: $Name"
}

function Build-PlayerRuntimes($Directory, $OpenVrLib) {
    $linkFlags = "/MACHINE:$architecture", '/Brepro'
    $plugin = & "$PSScriptRoot\Get-UnityD3D12Sources.ps1"
    $plugin += "$repo\src\D3D12HiddenAreaDepth.cpp", "$repo\src\D3D12SpatialUpscaler.cpp"
    $pluginLink = @('/DELAYLOAD:D3DCOMPILER_47.dll')
    if ($architecture -eq 'x86') { $pluginLink += "/DEF:$repo\src\UnityD3D12Plugin.x86.def" }
    Build-Runtime 'UgevrUnityD3D12.dll' $plugin @('/EHsc','/W4',"/I$work") $pluginLink
    & "$PSScriptRoot\Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory "$Directory\xr" -IncludePoseSdk -IncludeActions
    Copy-Item -LiteralPath 'xr\UGEVR.OpenXR.dll' -Destination .
    Build-Il2CppModule $modules.StereoRuntime $tools.Compiler $Directory $linkFlags -RequireDumpbin
    Build-Il2CppPlayer $tools.Compiler $Directory $linkFlags $OpenVrLib

    $proxy = 'GetFileVersionInfoA','GetFileVersionInfoByHandle','GetFileVersionInfoExA','GetFileVersionInfoExW',
        'GetFileVersionInfoSizeA','GetFileVersionInfoSizeExA','GetFileVersionInfoSizeExW','GetFileVersionInfoSizeW',
        'GetFileVersionInfoW','VerFindFileA','VerFindFileW','VerInstallFileA','VerInstallFileW','VerLanguageNameA',
        'VerLanguageNameW','VerQueryValueA','VerQueryValueW','UgevrIl2CppProxy'
    Test-Runtime 'UgevrIl2CppProxy.dll' $proxy
    Test-Runtime 'UgevrIl2CppPlayer.dll' 'UgevrIl2CppTick'
    Test-Runtime $modules.StereoRuntime.File $modules.StereoRuntime.Exports
    foreach ($name in 'UgevrUnityD3D12.dll','UGEVR.OpenXR.dll') { Test-Runtime $name $abi[$name] }
}

$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
$work = New-Item -ItemType Directory -Path (Join-Path $repo ('build\runtime-' + [guid]::NewGuid()))
Push-Location $work.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) winrt)
    $env:LIB = $tools.Lib
    # Same pinned v7 headers as Test-UnityD3D12Adapter.
    $revision = '522254181faf188efa8b50c3e3bf6fce720b26e4'
    $headers = @{
        'IUnityGraphics.h' = 'E95A8AC359897B5746494DB84AE594D6F59F3709C2EC20BD869D592ED4BBF4F7'
        'IUnityGraphicsD3D12.h' = '7E6322A1F280E4D7DEA9AA567E5085875F05AC373C1DC134D4DADC7985C21617'
        'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    }
    foreach ($name in $headers.Keys) {
        Get-PinnedSource "https://raw.githubusercontent.com/Unity-Technologies/NativeRenderingPlugin/$revision/PluginSource/source/Unity/$name" $name $headers[$name]
    }
    Get-PinnedSource 'https://www.lua.org/ftp/lua-5.4.8.tar.gz' 'lua.tar.gz' '4f18ddae154e793e46eeab727c59ef1c0c0c2b744e7b94219710d76f530629ae'
    & tar.exe -xf lua.tar.gz
    if ($LASTEXITCODE) { throw 'Lua extraction failed.' }
    # Only the restricted core used by sdk/lua/build.ps1. Exclude standard libraries and CLI.
    $lua = 'lua-5.4.8\src'
    $core = 'api code ctype debug do dump func gc lex mem object opcodes parser state string table tm undump vm zio auxlib'.Split(' ')
    $sources = $core | ForEach-Object { "$lua\l$_.c" }
    & $tools.Compiler /nologo /O2 /MD /TC /c @sources
    if ($LASTEXITCODE) { throw 'Lua core compilation failed.' }
    $objects = $core | ForEach-Object { "l$_.obj" }
    Build-Runtime 'UgevrLuaBridge.dll' ($objects + @("$repo\sdk\lua\Script.cpp","$repo\sdk\lua\Adapter.cpp","$repo\sdk\lua\ActionAdapter.cpp")) @('/EHs','/W4',"/I$lua","/I$repo\sdk\include")

    $nativeInput = 'NativeXInputFallback','NativeRawInputFallback','NativeUnityInputFallback','UniversalNativeInputCoordinator','UniversalNativeInputAbi' |
        ForEach-Object { "$repo\src\$_.cpp" }
    . "$PSScriptRoot/RenderBridgeSources.ps1"
    $bridge = $nativeInput + @(Get-RenderBridgeCoreInputs | ForEach-Object { Join-Path $repo $_ })
    Build-Runtime 'UnityVRRenderBridge.dll' $bridge @('/EHs',"/I$repo\sdk\include","/I$repo\sdk\host")
    $vrs = "$repo\src\FoveatedShadingRateImage.cpp","$repo\src\D3D11NvapiVrs.cpp","$repo\src\D3D11NvapiVrsAbi.cpp",'d3d11.lib','dxgi.lib'
    Build-Runtime 'UgevrD3D11NvapiVrs.dll' $vrs @('/EHsc','/W4')
    Build-Runtime 'UgevrD3D11ShadowReuse.dll' @("$repo\src\D3D11BuiltInShadowBridge.cpp", 'd3d11.lib') @('/EHsc','/W4')
    $depth = 'D3D11DepthMotionCapture','D3D11DepthMotionSubmitBridge','D3D12DepthMotionCapture','D3D12DepthMotionSubmitBridge',
        'OpenXrDepthSpaceWarpHandoff','OpenXrDepthMotionCoordinator','OpenXrDepthMotionSessionProvider','OpenXrDepthMotionAbi' |
        ForEach-Object { "$repo\src\$_.cpp" }
    Build-Runtime 'UgevrOpenXrDepthMotion.dll' ($depth + @('d3d11.lib','d3d12.lib','dxgi.lib','d3dcompiler.lib')) @('/EHsc','/W4')
    $vrs12 = 'FoveatedShadingRateImage','D3D12ShadingRateImageUploader','D3D12FoveatedVrsBridge','D3D12FoveatedVrsAbi' |
        ForEach-Object { "$repo\src\$_.cpp" }
    Build-Runtime 'UgevrD3D12FoveatedVrs.dll' ($vrs12 + @('d3d12.lib','dxgi.lib')) @('/EHsc','/W4')
    foreach ($name in $abi.Keys) {
        if ($name -notin $x86Files) { Test-Runtime $name $abi[$name] }
    }
    foreach ($module in $modules.Values) {
        if ($module.File -ne $modules.StereoRuntime.File) {
            Build-Il2CppModule $module $tools.Compiler $work.FullName @('/MACHINE:X64','/Brepro') -RequireDumpbin
            Test-Runtime $module.File $module.Exports
        }
    }
    Build-PlayerRuntimes $work.FullName "$repo\vendor\openvr_api.lib"

    $architecture = 'x86'
    $tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion -Architecture $architecture
    $env:LIB = $tools.Lib
    $win32 = New-Item -ItemType Directory -Path 'x86'
    Push-Location $win32.FullName
    try {
        if ($IncludeMonoX86) {
            $bridge32 = $bridge | ForEach-Object {
                if ((Split-Path $_ -Leaf) -eq 'openvr_api.lib') { "$repo\vendor\win32\openvr_api.lib" } else { $_ }
            }
            Build-Runtime 'UnityVRRenderBridge.dll' $bridge32 @('/EHs',"/I$repo\sdk\include","/I$repo\sdk\host")
            Test-Runtime 'UnityVRRenderBridge.dll' $abi['UnityVRRenderBridge.dll']
        }
        Build-PlayerRuntimes $win32.FullName "$repo\vendor\win32\openvr_api.lib"
    } finally { Pop-Location }
    [void][IO.Directory]::CreateDirectory($x86Destination)
    if ($IncludeMonoX86) { $x86Files = $allowedX86Files }
    foreach ($name in $x86Files) { Copy-Item -LiteralPath "x86\$name" -Destination $x86Destination -Force }
    foreach ($name in $outputFiles) { Copy-Item -LiteralPath $name -Destination $destination -Force }
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
