# Build the opt-in legacy plugin separately from every deployable runtime.
[CmdletBinding()]
param(
    [ValidateSet('x64','x86')][string[]]$Architecture = @('x64','x86'),
    [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
. "$PSScriptRoot\RenderBridgeSources.ps1"
& "$PSScriptRoot\Restore-VrSdk.ps1"
$legacyExports = 'UnitySetGraphicsDevice','UnityRenderEvent','UgevrLegacyBegin',
    'UgevrLegacyStage','UgevrLegacyEnd','UgevrLegacyEndAfterDrain'

function Test-BridgeExports([string]$File, [bool]$Legacy) {
    $exports = & $dumpbin /nologo /exports $File
    if ($LASTEXITCODE) { throw "Cannot inspect $File" }
    foreach ($name in $legacyExports) {
        $found = [bool]($exports -cmatch "\s$name(\s+=.*)?\s*$")
        if ($found -ne $Legacy) { throw "Unexpected export state for $name in $File" }
    }
    foreach ($name in 'GetRenderEventFunc','SetFrameState','SetEyeTextures','GetNativeFrameDiagnostics') {
        if (!($exports -cmatch "\s$name\s*$")) { throw "Missing $name in $File" }
    }
}

$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
try {
    foreach ($arch in $Architecture) {
        $tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" -Architecture $arch -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
        $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
        $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
        $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
        $env:LIB = $tools.Lib
        $inputs = Get-RenderBridgeCoreInputs -Architecture $arch -NativeInput | ForEach-Object { Join-Path $repo $_ }
        $out = New-Item -ItemType Directory -Force -Path "$repo\build\legacy-render-contract\$arch"
        Push-Location -LiteralPath $out.FullName
        try {
            $flags = '/nologo','/std:c++17','/MD','/O2','/WX',"/I$repo\sdk\include","/I$repo\sdk\host"
            foreach ($variant in 'Control','UnityVRRenderBridge','LegacyFaults') {
                $defines = @()
                if ($variant -ne 'Control') { $defines += '/DUGEVR_LEGACY_RENDER_EVENTS' }
                if ($variant -eq 'LegacyFaults') { $defines += '/DUGEVR_NATIVE_CONTRACT_TEST' }
                & $tools.Compiler @flags /LD /EHs @defines @inputs "/Fe$variant.dll" /link "/MACHINE:$arch" /Brepro
                if ($LASTEXITCODE) { throw "Failed to build $arch $variant" }
                Test-BridgeExports "$variant.dll" ($variant -ne 'Control')
            }
            & $tools.Compiler @flags /EHsc "$repo\tests\native\LegacyRenderEvents.cpp" d3d11.lib /FeLegacyRenderEvents.exe /link "/MACHINE:$arch"
            if ($LASTEXITCODE) { throw "Failed to build $arch callback tests" }
            Copy-Item -LiteralPath (Join-Path (Split-Path $inputs[-1] -Parent) 'openvr_api.dll') -Destination . -Force
            & .\LegacyRenderEvents.exe (Join-Path $out.FullName 'LegacyFaults.dll')
            if ($LASTEXITCODE) { throw "$arch callback tests failed" }
            # Exercise the production DLL with the managed issuer and the actual calling conventions.
            & dotnet build "$repo\tests\LegacyBridgeInterop" -c Release "-p:PlatformTarget=$arch" --artifacts-path "$($out.FullName)\managed" -o $out.FullName
            if ($LASTEXITCODE) { throw "Failed to build $arch interop tests" }
            & .\LegacyBridgeInterop.exe
            if ($LASTEXITCODE) { throw "$arch managed/native callback tests failed" }
            Get-FileHash -LiteralPath .\UnityVRRenderBridge.dll -Algorithm SHA256
        } finally { Pop-Location }
    }
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
}
