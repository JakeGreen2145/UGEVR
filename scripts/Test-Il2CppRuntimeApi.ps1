param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-runtime-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    & $tools.Compiler @options /LD /FeMockIl2CppRuntimeFull.dll `
        "$repo\tests\native\MockIl2CppRuntimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRuntimeFull.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_STRIPPED_EXPORTS /FeMockIl2CppRuntimeStripped.dll `
        "$repo\tests\native\MockIl2CppRuntimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRuntimeStripped.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_RUNTIME_EXPORTS /FeUgevrIl2CppRuntime.dll `
        "$repo\src\Il2CppRuntimeApi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppRuntime.dll compilation failed.' }

    & $tools.Compiler @options /FeIl2CppRuntimeApiContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\tests\native\Il2CppRuntimeApiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppRuntimeApiContract compilation failed.' }

    & .\Il2CppRuntimeApiContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppRuntimeApiContract execution failed.' }

    & dotnet run --project "$repo\tests\Il2CppRuntime\Il2CppRuntime.csproj" -p:UseSharedCompilation=false -p:NuGetAudit=false -- --native-dir $output.FullName
    if ($LASTEXITCODE) { throw 'Managed + native P/Invoke Il2CppRuntime tests failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
