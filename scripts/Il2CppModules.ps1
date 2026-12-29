# Shared by the prototype and standalone contract builds. Preserve the session
# argument order. The public ABI headers define the exported entry points.
$il2cppRoot = Split-Path $PSScriptRoot -Parent

function Get-Il2CppModules {
    $modules = [ordered]@{
        StereoRuntime  = @{ Mock='Stereo'; Sources='RenderTextureBridge','EyeTexturePool','CameraDiscovery','TransformHierarchy','IcallBridge','SrpDiscovery','StereoCoordinator','StereoRuntimeHost' }
        CanvasInput    = @{ Mock='CanvasInput'; Sources='CanvasDiscovery','InputBridge' }
        CameraRig      = @{ Mock='Rig'; Sources='CameraRigBridge' }
        SceneDiscovery = @{ Mock='Scene'; Sources='SceneObjectDiscovery' }
        DepthTexture   = @{ Mock='Depth'; Sources='DepthTextureDiscovery' }
        AudioListener  = @{ Mock='Audio'; Sources='AudioListenerBridge'; MockSource='AudioListener' }
        TimeAndPhysics = @{ Mock='Time'; Sources='TimeAndPhysicsBridge'; Runtime='TimePhysics' }
    }
    foreach ($key in $modules.Keys) {
        $module = $modules[$key]
        if (!$module.Runtime) { $module.Runtime = $key }
        if (!$module.MockSource) { $module.MockSource = $module.Mock }
        $module.File = "UgevrIl2Cpp$($module.Runtime).dll"
        $module.Sources = @(@('RuntimeApi') + $module.Sources + "$($key)Abi" | ForEach-Object { "$il2cppRoot\src\Il2Cpp$_.cpp" })
        $header = Get-Content -Raw -LiteralPath "$il2cppRoot\src\Il2Cpp$($key)Abi.h"
        if ($header -cnotmatch '(?m)^#ifdef (UGEVR_IL2CPP_\w+_ABI_EXPORTS)\b') { throw "Missing export definition for $key." }
        $module.Defines = @("/D$($Matches[1])")
        if ($key -eq 'StereoRuntime') {
            $module.Defines += '/DUGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS','/DUGEVR_IL2CPP_SPATIAL_UPSCALER'
            $module.Sources += "$il2cppRoot\src\D3D11HiddenAreaDepth.cpp", "$il2cppRoot\src\D3D11SpatialUpscaler.cpp"
        }
        $module.Exports = @([regex]::Matches($header, '(?m)^UGEVR_IL2CPP_\w+_API\s+\w+\s+__cdecl\s+(UgevrIl2Cpp\w+)\(') |
            ForEach-Object { $_.Groups[1].Value })
        if (!$module.Exports.Count) { throw "Missing export declarations for $key." }
    }
    return $modules
}

function Build-Il2CppModule($Module, $Compiler, $Directory, [string[]]$LinkFlags = @(), [switch]$RequireDumpbin) {
    $file = Join-Path $Directory $Module.File
    $sources = $Module.Sources
    $defines = $Module.Defines
    & $Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 @defines @sources "/Fe$file" "/Fo$Directory/" /link @LinkFlags
    if ($LASTEXITCODE) { throw "$file compilation failed." }

    $dumpbin = Join-Path (Split-Path $Compiler -Parent) 'dumpbin.exe'
    if (!$RequireDumpbin -and !(Test-Path -LiteralPath $dumpbin)) { return }
    $report = & $dumpbin /NOLOGO /EXPORTS $file | Out-String
    if ($LASTEXITCODE) { throw "dumpbin failed for $file." }
    foreach ($symbol in $Module.Exports) {
        if ($report -cnotmatch "(?m)\b$([regex]::Escape($symbol))\b") { throw "Missing $symbol in $file." }
    }
    if ($report -notmatch "(?m)^\s*$($Module.Exports.Count) number of functions\b") {
        throw "Unexpected export count in $file."
    }
}

# Keep the standalone ABI usable without OpenVR. Only the in-player driver
# imports the stereo DLL and the OpenVR SDK. The proxy uses the static CRT.
function Build-Il2CppPlayer($Compiler, $Directory, [string[]]$LinkFlags, [string]$OpenVrLib = "$il2cppRoot\vendor\openvr_api.lib") {
    $flags = '/nologo','/LD','/EHsc','/std:c++17','/W4','/WX','/O2',"/Fo$Directory/"
    & $Compiler @flags /MT "$il2cppRoot\src\Il2CppProxy.cpp" "/Fe$Directory\UgevrIl2CppProxy.dll" /link @LinkFlags
    if ($LASTEXITCODE) { throw 'Native IL2CPP loader compilation failed.' }
    $sources = "$il2cppRoot\src\Il2CppPlayer.cpp","$il2cppRoot\src\Il2CppRuntimeApi.cpp","$il2cppRoot\src\Il2CppCameraDiscovery.cpp"
    $sources += Get-Il2CppParitySources
    & $Compiler @flags /MD @sources advapi32.lib "$Directory\UgevrIl2CppStereoRuntime.lib" $OpenVrLib version.lib "/Fe$Directory\UgevrIl2CppPlayer.dll" /link @LinkFlags
    if ($LASTEXITCODE) { throw 'Native IL2CPP player compilation failed.' }
}

function Get-Il2CppParitySources {
    'Il2CppTransport','Il2CppMotionInput','Il2CppScreenUi','UniversalNativeInputCoordinator',
        'NativeXInputFallback','NativeRawInputFallback','NativeUnityInputFallback' |
        ForEach-Object { "$il2cppRoot\src\$_.cpp" }
}
