param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$hostDir = Join-Path $root.FullName 'host'
$loaderDir = Join-Path $root.FullName 'probe'
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
try {
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -IncludeActions -IncludePoseSdk -Tools $tools -OutputDirectory $hostDir
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -ActionClient -OutputDirectory $loaderDir @PSBoundParameters
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    Push-Location $hostDir
    try {
        Copy-Item "$loaderDir/openxr_loader.dll" .
        & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeActionDevice.dll d3d11.lib "$repo\tests\native\OpenXRActionDevice.cpp"
        if ($LASTEXITCODE) { throw 'Device fixture compilation failed' }
        $managed='OpenVrLegacyPairReader','OpenVrGamepadDiagnostic','OpenVrDualGamepadDiagnostic','OpenXRGameplay',
            'OpenXRD3D11Host','OpenXRD3D11Handoff','OpenXRActionRoute' | ForEach-Object { "$repo\src\$_.cs" }
        & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /warnaserror /unsafe /platform:x64 /main:ActionHostContract /out:Contract.exe @managed "$repo\vendor\openvr_api.cs" "$repo\tests\OpenXRGameplayContract.cs" "$repo\tests\OpenXRActionHostContract.cs"
        if ($LASTEXITCODE) { throw 'Managed contract compilation failed' }
        $oracle = "$PSScriptRoot\Read-UnityOpenXRActions.ps1"
        $lines = @(& .\Contract.exe)
        if ($LASTEXITCODE) { throw 'Scripted host failed' }
        $lines | Set-Content trace.log
        & $oracle -Log trace.log
        foreach ($mutation in 'recipient=1 move','sample=5','poses=1,2,3,4','cancel','epoch=1','spaces=4') {
            $lines.Replace($mutation,'invalid') | Set-Content trace.log
            $rejected = $false
            try { & $oracle -Log trace.log } catch { $rejected = $true }
            if (!$rejected) { throw "Accepted altered $mutation" }
        }
        & .\Contract.exe sync | Out-Null
        if ($LASTEXITCODE) { throw 'Sync failure did not drain safely' }
        & .\Contract.exe fault | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to surface action destruction failure' }
    } finally { Pop-Location }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    foreach ($dir in $root.GetDirectories()) {
        foreach ($file in $dir.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $dir.FullName
    }
    Remove-Item -LiteralPath $root.FullName
}
