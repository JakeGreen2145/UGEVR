# Standalone, opt-in overlay. Never install or execute the player here.
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9 _.-]*_Data$')][string]$DataFolder,
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [string]$BepInExArchive
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
& "$PSScriptRoot/Restore-VrSdk.ps1"
if (!$BepInExArchive) { $BepInExArchive = "$repo\downloads\BepInEx_win_x64_5.4.23.5.zip" }
if ((Get-FileHash -LiteralPath $BepInExArchive).Hash -ne '82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4') {
    throw 'Expected pinned BepInEx 5.4.23.5 x64 archive'
}
$package = [IO.Path]::GetFullPath($Destination)
if ((Test-Path -LiteralPath $package) -or (Test-Path -LiteralPath "$package.zip")) { throw 'Choose a fresh destination' }
if ((Get-Item -LiteralPath $Editor).VersionInfo.ProductVersion -cne '2019.4.31f1_bd5abf232a62') { throw 'Wrong Unity version' }
$data = Join-Path (Split-Path $Editor -Parent) Data
$api = Join-Path $data PluginAPI
$pins = @{
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    'IUnityGraphics.h' = 'D5DDC8DA1DE0BDE01348B8DBD59D0BAC3D4FEE0902D248AD8186917F21416618'
    'IUnityGraphicsD3D12.h' = '585E123386A0F1C238911CC7013D8091059DDC1D1E0C3D0683D1BB9F20B888D4'
}
foreach ($name in $pins.Keys) {
    if ((Get-FileHash "$api\$name").Hash -ne $pins[$name]) { throw "Unexpected $name" }
}
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1"
$stage = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('V5Mono-' + [guid]::NewGuid()))).FullName
Expand-Archive -LiteralPath $BepInExArchive -DestinationPath "$stage\overlay"
foreach ($file in 'BepInEx.dll','0Harmony.dll') {
    if ((Get-FileHash "$stage\overlay\BepInEx\core\$file").Hash -ne
        (Get-FileHash "$repo\vendor\BepInEx\BepInEx\core\$file").Hash) { throw 'Prepare pinned BepInEx first' }
}
$before = $env:INCLUDE, $env:LIB
Push-Location $stage
try {
    & dotnet build "$repo\src\UnityVRInjector.csproj" -c Release "-p:GameManaged=$data\Managed\UnityEngine" `
        -p:DefineConstants=UGEVR_V5_MONO -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$repo=/_/ugevr" `
        "-p:IntermediateOutputPath=$stage\obj\" -o "$stage\managed"
    if ($LASTEXITCODE) { throw 'V5 managed build failed' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) winrt)
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /std:c++17 /EHsc /W4 /WX /MT /O2 "/I$api" /LD /DUGEVR_V5_PLAYER /DUGEVR_V5_MONO `
        "$repo\src\OpenXRActions.cpp" "$repo\src\UniversalNativeInputCoordinator.cpp" "$repo\src\UniversalNativeInputAbi.cpp" `
        "$repo\src\NativeXInputFallback.cpp" "$repo\src\NativeRawInputFallback.cpp" "$repo\src\NativeUnityInputFallback.cpp" `
        "$repo\src\V5Copy.cpp" "$repo\src\V5RenderTransport.cpp" `
        "$repo\src\StagedD3D12OpenXR.cpp" "$repo\src\D3D12Transfer.cpp" `
        "$repo\src\OpenXRFrame.cpp" "$repo\src\OpenXRD3D12Frame.cpp" "$repo\src\OpenXRD3D12Session.cpp" `
        /FeUgevrV5Transport.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'V5 native build failed' }
    $surface = & (Join-Path (Split-Path $tools.Compiler) 'dumpbin.exe') /exports /imports UgevrV5Transport.dll
    if ($LASTEXITCODE -or ($surface -match 'Fixture|ProbePredict|openxr_loader|openvr_api')) { throw 'Unexpected DLL surface' }
    foreach ($export in 'UnityPluginLoad','V5Open','V5Connect','V5Predict','V5Close','V5EnableActions','V5ReadActions','UgevrInput_UpdateVrControllers') {
        if (!($surface -match "\b$export\b")) { throw "Missing $export" }
    }
    $plugin = New-Item -ItemType Directory -Path "overlay\$DataFolder\Plugins\x86_64"
    $managed = New-Item -ItemType Directory -Path 'overlay\BepInEx\plugins\UnityVRInjector'
    & $tools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MT /O2 "$repo\src\FoveatedShadingRateImage.cpp" `
        "$repo\src\D3D12ShadingRateImageUploader.cpp" "$repo\src\D3D12FoveatedVrsBridge.cpp" "$repo\src\D3D12FoveatedVrsAbi.cpp" `
        d3d12.lib dxgi.lib /FeUgevrD3D12FoveatedVrs.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'V5 D3D12 VRS build failed' }
    Copy-Item -LiteralPath UgevrV5Transport.dll,UgevrD3D12FoveatedVrs.dll -Destination $plugin
    Copy-Item -LiteralPath managed\UnityVRInjector.dll -Destination $managed
    Copy-Item -LiteralPath "$repo\vendor\BepInEx-LICENSE","$repo\vendor\Valve-OpenVR-LICENSE","$repo\THIRD_PARTY_NOTICES.md","$repo\docs\v5-mono.md" -Destination overlay
    $null = New-Item -ItemType Directory -Force -Path (Split-Path $package -Parent)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory("$stage\overlay", "$package.zip")
    Copy-Item -LiteralPath "$stage\overlay" -Destination $package -Recurse
    Write-Output "Standalone V5 overlay $package.zip"
} finally {
    Pop-Location
    $env:INCLUDE, $env:LIB = $before
}
