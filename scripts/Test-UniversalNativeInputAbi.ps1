param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\universal-input-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    & $tools.Compiler @options /LD /FeUniversalNativeInputAbiTest.dll `
        "$repo\src\NativeXInputFallback.cpp" `
        "$repo\src\NativeRawInputFallback.cpp" `
        "$repo\src\NativeUnityInputFallback.cpp" `
        "$repo\src\UniversalNativeInputCoordinator.cpp" `
        "$repo\src\UniversalNativeInputAbi.cpp"
    if ($LASTEXITCODE) { throw 'UniversalNativeInputAbiTest.dll compilation failed.' }
    & $tools.Compiler @options /FeUniversalNativeInputAbiContract.exe `
        "$repo\tests\native\UniversalNativeInputAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'UniversalNativeInputAbiContract compilation failed.' }
    & .\UniversalNativeInputAbiContract.exe
    if ($LASTEXITCODE) { throw 'UniversalNativeInputAbiContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
