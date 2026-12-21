param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [switch]$SkipManaged)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldNativeDir = $env:UGEVR_TEST_NATIVE_DIR
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $flags = '/nologo', '/EHsc', '/std:c++17', '/W4', '/WX', '/O2', '/MD'

    & $tools.Compiler @flags /DUGEVR_IL2CPP_ICALL_EXPORTS /LD /FeUgevrIl2CppIcall.dll `
        (Join-Path $repo 'src\Il2CppIcallBridge.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'UgevrIl2CppIcall.dll compilation failed.' }

    & $tools.Compiler @flags /LD /FeFakeGameAssembly.dll `
        (Join-Path $repo 'tests\native\FakeGameAssembly.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'FakeGameAssembly.dll compilation failed.' }

    & $tools.Compiler @flags /FeIl2CppIcallBridgeContract.exe `
        (Join-Path $repo 'src\Il2CppIcallBridge.cpp') `
        (Join-Path $repo 'tests\native\Il2CppIcallBridgeContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'Il2CppIcallBridgeContract.exe compilation failed.' }

    & (Join-Path $output.FullName 'Il2CppIcallBridgeContract.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Il2CppIcallBridgeContract.exe failed.' }

    if (-not $SkipManaged) {
        $env:UGEVR_TEST_NATIVE_DIR = $output.FullName
        $env:MSBUILDDISABLENODEREUSE = '1'
        & dotnet run --project (Join-Path $repo 'tests\Il2CppIcall\Il2CppIcall.csproj') `
            -nr:false -p:UseSharedCompilation=false -p:NuGetAudit=false
        if ($LASTEXITCODE -ne 0) { throw 'Managed Il2CppIcall contract tests failed.' }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:UGEVR_TEST_NATIVE_DIR = $oldNativeDir
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
