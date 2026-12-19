param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [switch]$IncludeScheduler, [switch]$IncludePoseSdk)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
[void]$PSBoundParameters.Remove('IncludeScheduler')
[void]$PSBoundParameters.Remove('IncludePoseSdk')
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -Tools $tools -OutputDirectory (Join-Path $output.FullName 'production') -IncludePoseSdk:$IncludePoseSdk
    Copy-Item -LiteralPath (Join-Path $output.FullName 'production\UGEVR.OpenXR.dll') -Destination $output.FullName
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUgevrTestFixture.dll d3d11.lib `
        (Join-Path $repo 'tests\native\OpenXRD3D11HostContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'Scripted fixture compilation failed.' }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /Feopenxr_loader.dll UgevrTestFixture.lib $(Join-Path $repo 'tests\native\OpenXRTestLoader.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'Test loader compilation failed.' }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror /out:Stereo.exe `
        (Join-Path $repo 'src\OpenXRD3D11Handoff.cs') (Join-Path $repo 'src\OpenXRD3D11Host.cs') (Join-Path $repo 'tests\OpenXRD3D11HostContract.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Managed host compilation failed.' }
    & .\Stereo.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 WARP host checks failed.' }
    if ($IncludeScheduler) {
        $managed = 'src\OpenXRD3D11Handoff.cs', 'src\OpenXRD3D11Host.cs', 'src\OpenXRD3D11Scheduler.cs',
            'tests\OpenXRD3D11SchedulerContract.cs' | ForEach-Object { Join-Path $repo $_ }
        foreach ($variant in 'Supported', 'NoEventData', 'NoExecute') {
            & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror "/define:$variant" "/out:$variant.exe" @managed
            if ($LASTEXITCODE -ne 0) { throw "Scheduler compilation failed ($variant)." }
            & ".\$variant.exe"
            if ($LASTEXITCODE -ne 0) { throw "Scheduler contract failed ($variant)." }
        }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    $production = Join-Path $output.FullName 'production'
    if (Test-Path -LiteralPath $production) {
        foreach ($file in (Get-Item -LiteralPath $production).GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $production
    }
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
