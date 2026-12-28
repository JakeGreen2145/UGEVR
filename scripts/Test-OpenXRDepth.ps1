param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\depth-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & "$PSScriptRoot\Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory "$output\production"
    Copy-Item -LiteralPath "$output\production\UGEVR.OpenXR.dll" -Destination $output.FullName
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD','/LD'
    & $tools.Compiler @options /FeUgevrTestFixture.dll d3d11.lib d3dcompiler.lib "$repo\tests\native\OpenXRDepthContract.cpp"
    if ($LASTEXITCODE) { throw 'WARP fixture compilation failed.' }
    & $tools.Compiler @options /Feopenxr_loader.dll UgevrTestFixture.lib "$repo\tests\native\OpenXRTestLoader.cpp"
    if ($LASTEXITCODE) { throw 'Scripted loader compilation failed.' }
    $sources = 'UnityValue','OpenXRStartup','OpenXRBuiltInEyes','OpenXRD3D11Scheduler','OpenXRD3D11Host','OpenXRD3D11Depth',
        'OpenXRD3D11Handoff','OpenXRStereo','CameraOffset','TrackingMath','EyeProjection','EngineCallbacks',
        'CameraLifetime','RenderActivity','EyeClipLimit','EyeNearClipScope' | ForEach-Object { Join-Path $repo "src\$_.cs" }
    $sources += "$repo\tests\OpenXRBuiltInSurface.cs","$repo\tests\OpenXRDepthContract.cs"
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /platform:x64 /define:UGEVR_OPENXR_DEPTH /out:Depth.exe @sources
    if ($LASTEXITCODE) { throw 'Managed depth contract compilation failed.' }
    & .\Depth.exe
    if ($LASTEXITCODE) { throw 'Default color-only contract failed.' }
    $matched = & .\Depth.exe -ugevrDepth
    $matchedExit = $LASTEXITCODE
    $matched
    if ($matchedExit -or $matched -cnotcontains 'Near cutoff and failure restoration passed, reversed=False' -or
        $matched -cnotcontains 'Near cutoff and failure restoration passed, reversed=True') {
        throw 'Matched depth or near cutoff contract failed.'
    }
    foreach ($mapping in 'reversed','forward') {
        & .\Depth.exe -ugevrDepth "-ugevrDepthCheck=0.25,12,$mapping"
        if ($LASTEXITCODE) { throw "Metric depth contract failed for $mapping." }
        $scale = if ($mapping -eq 'forward') { '0.5' } else { '2' }
        & .\Depth.exe -ugevrDepth "-ugevrDepthCheck=0.25,12,$mapping" "-ugevrDepthScale=$scale"
        if ($LASTEXITCODE) { throw "Depth scale contract failed for $mapping." }
        $recovery = & .\Depth.exe -ugevrDepth "-ugevrDepthCheck=0.25,12,$mapping" "-ugevrDepthScale=1.25"
        $exitCode = $LASTEXITCODE
        $recovery
        if ($exitCode -or $recovery -cnotcontains "1.25 depth recovered after metric calibration change, $mapping") {
            throw "Depth calibration recovery failed for $mapping."
        }
    }
    foreach ($fault in 'cascade','color-fault','session-fault') {
        & .\Depth.exe -ugevrDepth $fault
        if ($LASTEXITCODE) { throw "Depth cleanup contract failed for $fault." }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    $production = Join-Path $output.FullName 'production'
    if (Test-Path -LiteralPath $production) {
        foreach ($file in (Get-Item -LiteralPath $production).GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $production
    }
    Remove-Item -LiteralPath $output.FullName
}
