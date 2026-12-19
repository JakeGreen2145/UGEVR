# Offline x64 DLL and CPU WARP contract only.
param([string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if ((Get-Item -LiteralPath $Editor).VersionInfo.ProductVersion -cne '2019.4.31f1_bd5abf232a62') {
    throw 'Unexpected Unity version'
}
$api = Join-Path (Split-Path $Editor -Parent) Data\PluginAPI
$pins = @{
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    'IUnityGraphics.h' = 'D5DDC8DA1DE0BDE01348B8DBD59D0BAC3D4FEE0902D248AD8186917F21416618'
    'IUnityGraphicsD3D12.h' = '585E123386A0F1C238911CC7013D8091059DDC1D1E0C3D0683D1BB9F20B888D4'
}
foreach ($name in $pins.Keys) {
    if ((Get-FileHash -LiteralPath "$api\$name").Hash -ne $pins[$name]) { throw "Unexpected $name" }
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$temp = Join-Path ([IO.Path]::GetTempPath()) ("V5OpenXR-" + [guid]::NewGuid())
$build = (New-Item -ItemType Directory -Path $temp).FullName
Push-Location $build
try {
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) winrt)
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MD','/O2',"/I$api")
    & $tools.Compiler @flags /LD "$PSScriptRoot\..\UnityV5Copy\Copy.cpp" /FeV5Copy.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'DLL build failed' }
    $sources = 'D3D12Transfer','OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Session' |
        ForEach-Object { "$repo\src\$_.cpp" }
    & $tools.Compiler @flags @sources "$PSScriptRoot\StagedD3D12OpenXR.cpp" `
        "$PSScriptRoot\Checks.cpp" d3d12.lib dxgi.lib d3dcompiler.lib /FeChecks.exe
    if ($LASTEXITCODE) { throw 'Contract build failed' }
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $build 'Checks.exe'))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($mode in 'views-rgba','views-bgra','srgb-rgba','srgb-bgra','copy-bgra','resolve-bgra','resolve','zero','max','removed') {
        $start.Arguments = $mode
        $process = [Diagnostics.Process]::Start($start)
        try {
            if (-not $process.WaitForExit(30000)) {
                $process.Kill()
                [void]$process.WaitForExit(2000)
                throw 'WARP contract timed out'
            }
            if ($process.ExitCode) { throw "WARP contract failed $($process.StandardError.ReadToEnd())" }
            $result = $process.StandardOutput.ReadToEnd().Trim()
            if ($mode -like 'views-*' -and $result -cne "Verified $mode linear-sRGB-linear rebind, stale callback and retirement") {
                throw "Missing typeless view evidence for $mode"
            }
            if ($mode -like 'srgb-*' -and $result -cne "Verified $mode midtones, alpha, exact format and retirement") {
                throw "Missing sRGB evidence for $mode"
            }
            if ($mode -in 'copy-bgra','resolve-bgra' -and $result -cne "Verified BGRA8 $mode stereo bytes, guards, retirement and reset") {
                throw "Missing BGRA8 evidence for $mode"
            }
            $result
        } finally {
            $process.Dispose()
        }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if ((Resolve-Path -LiteralPath $build).Path -eq $temp) {
        Get-ChildItem -LiteralPath $build -File | Remove-Item -Force
        Remove-Item -LiteralPath $build
    }
}
