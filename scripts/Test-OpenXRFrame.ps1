param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeOpenXRFrameContract.exe (Join-Path $repo 'src\OpenXRFrame.cpp') (Join-Path $repo 'tests\native\OpenXRFrameContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR frame contract compilation failed.' }
    & .\OpenXRFrameContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR frame contract checks failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
