param([Parameter(Mandatory)][string]$Headers,
      [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$headersPath = (Resolve-Path -LiteralPath $Headers).ProviderPath
if (Test-Path -LiteralPath $Output) { throw 'Choose a fresh fixture output directory.' }
$outputPath = (New-Item -ItemType Directory -Path $Output).FullName
$tools = & "$PSScriptRoot/Resolve-BuildTools.ps1"
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location -LiteralPath $outputPath
try {
    $winrt = Join-Path (Split-Path $tools.Include.Split(';')[-1] -Parent) 'winrt'
    $env:INCLUDE = "$($tools.Include);$winrt"
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /std:c++17 /EHsc /W4 /WX /MD /DUGEVR_FIXTURE_SCENE "/I$headersPath" /LD /FeUgevrUnityD3D12.dll `
        "$repo\tests\native/UnityD3D12OpenVROwnerFixture.cpp"
    if ($LASTEXITCODE) { throw 'OpenVR owner native fixture compilation failed.' }
    & $tools.Compiler /nologo /std:c++17 /EHsc /W4 /WX /MD "/I$headersPath" /FeProducerContract.exe `
        "$repo\tests\native\UnityD3D12ProducerContract.cpp"
    if ($LASTEXITCODE) { throw 'V7 producer contract compilation failed.' }
    & ./ProducerContract.exe
    if ($LASTEXITCODE) { throw 'V7 producer inert contract refused.' }
    & "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /warnaserror /define:UGEVR_FIXTURE_SCENE /out:Scheduler.exe `
        "$repo\src\UnityD3D12Scheduler.cs" "$repo\src\UnityD3D12OpenXR.cs" "$repo\src\UnityD3D12OpenVROwner.cs" `
        "$repo\tests\UnityD3D12SchedulerContract.cs" "$repo\tests\UnityD3D12OpenXRContract.cs" `
        "$repo\tests\UnityD3D12OpenVROwnerContract.cs" "$repo\src\UnityD3D12OpenVRFixtureHost.cs" "$repo\src\UnityD3D12FixtureTextures.cs"
    if ($LASTEXITCODE) { throw 'OpenVR owner managed fixture compilation failed.' }
    & ./Scheduler.exe owner
    if ($LASTEXITCODE) { throw 'OpenVR owner inert fixture refused.' }
} finally {
    Pop-Location
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
}
