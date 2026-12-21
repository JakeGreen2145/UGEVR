param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\depth-mv-classifier-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    & $tools.Compiler @options /FeNativeDepthMotionClassifierContract.exe `
        "$repo\src\NativeDepthMotionClassifier.cpp" `
        "$repo\tests\native\NativeDepthMotionClassifierContract.cpp"
    if ($LASTEXITCODE) { throw 'NativeDepthMotionClassifierContract compilation failed.' }
    & .\NativeDepthMotionClassifierContract.exe
    if ($LASTEXITCODE) { throw 'NativeDepthMotionClassifierContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
