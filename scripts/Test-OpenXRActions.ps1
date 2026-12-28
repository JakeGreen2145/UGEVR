# Scripted OpenXR dispatch, CPU WARP, recording gamepad. No runtime loader.
param([string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$tools=& "$PSScriptRoot/Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude=$env:INCLUDE
$oldLib=$env:LIB
$output=New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $um=$tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE=$tools.Include+';'+(Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB=$tools.Lib
    $native='OpenXRFrame','OpenXRD3D11Transfer','OpenXRD3D11SpaceWarp','OpenXrDepthSpaceWarpHandoff','OpenXRD3D11Frame','OpenXRD3D11Session' |
        ForEach-Object { "$repo\src\$_.cpp" }
    $native += & "$PSScriptRoot\Get-OpenXRInputSources.ps1"
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeActionFixture.dll d3d11.lib @native "$repo\tests\native\OpenXRActionsContract.cpp"
    if ($LASTEXITCODE) { throw 'Native action fixture compilation failed' }
    & dotnet run --project "$repo\tests\OpenXRBindings" -c Release -p:NuGetAudit=false -- "$output\ActionFixture.dll"
    if ($LASTEXITCODE) { throw 'OpenXR binding resolution failed' }
    $managed='OpenXRActionPair','OwnedGamepad','MotionSticks','GamePreset','RenderPreset','OpenVrLegacyPairReader','OpenVrGamepadDiagnostic','OpenVrDualGamepadDiagnostic','OpenXRGameplay' |
        ForEach-Object { "$repo\src\$_.cs" }
    # Compile the shared C# 6 consumer with SDK Roslyn against the desktop framework.
    $framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $sdk = Join-Path (Split-Path (Get-Command dotnet).Source -Parent) "sdk\$(dotnet --version)"
    & dotnet "$sdk\Roslyn\bincore\csc.dll" /nologo /warnaserror /unsafe /platform:x64 /out:Actions.exe /nostdlib `
        "/r:$framework\mscorlib.dll" "/r:$framework\System.dll" "/r:$framework\System.Core.dll" `
        @managed "$repo\vendor\openvr_api.cs" "$repo\tests\OpenXRGameplayContract.cs"
    if ($LASTEXITCODE) { throw 'Managed action consumer compilation failed' }
    & .\Actions.exe
    if ($LASTEXITCODE) { throw 'Action contract failed' }
} finally {
    $env:INCLUDE=$oldInclude
    $env:LIB=$oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
