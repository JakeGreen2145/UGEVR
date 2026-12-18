param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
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
    $sources = 'OpenXRD3D11Transfer', 'OpenXRFrame', 'OpenXRD3D11Frame', 'OpenXRD3D11Session',
        'OpenXRD3D11Instance', 'OpenXRD3D11Handoff', 'OpenXRD3D11Host' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /DUGEVR_XR_SCRIPTED_HOST /FeUGEVR.OpenXR.dll d3d11.lib @sources `
        (Join-Path $repo 'tests\native\OpenXRD3D11HostContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR D3D11 host compilation failed.' }
    $managed = 'src\OpenXRD3D11Handoff.cs', 'src\OpenXRD3D11Host.cs', 'src\OpenXRD3D11Scheduler.cs',
        'tests\OpenXRD3D11SchedulerContract.cs' | ForEach-Object { Join-Path $repo $_ }
    foreach ($variant in 'Supported', 'NoEventData', 'NoExecute') {
        & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror "/define:$variant" "/out:$variant.exe" @managed
        if ($LASTEXITCODE -ne 0) { throw "Scheduler compilation failed ($variant)." }
        & ".\$variant.exe"
        if ($LASTEXITCODE -ne 0) { throw "Scheduler contract failed ($variant)." }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
