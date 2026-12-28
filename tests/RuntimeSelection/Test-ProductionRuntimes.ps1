# Exercise the actual production binaries using the existing test consumers.
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '..\..\build\runtimes'))
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$runtime = (Resolve-Path -LiteralPath $OutputDirectory).Path
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
$work = New-Item -ItemType Directory -Path (Join-Path $repo ('build\runtime-check-' + [guid]::NewGuid()))
Push-Location $work.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    Copy-Item -LiteralPath "$repo\vendor\openvr_api.dll" -Destination .
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeInput.exe "$repo\tests\native\UniversalNativeInputAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Input ABI consumer build failed.' }
    foreach ($bridge in 'UnityVRRenderBridge.dll', 'UGEVR.OpenXR.dll') {
        Copy-Item -LiteralPath "$runtime\$bridge" -Destination UniversalNativeInputAbiTest.dll -Force
        & .\Input.exe
        if ($LASTEXITCODE) { throw "Production input ABI failed for $bridge." }
    }

    & dotnet build "$repo\tests\LuaBridge" -c Release -p:Platform=x64
    if ($LASTEXITCODE) { throw 'Lua consumer build failed.' }
    foreach ($target in 'net35','net10.0') {
        $bin = New-Item -ItemType Directory -Path $target
        Copy-Item -Path "$repo\tests\LuaBridge\bin\x64\Release\$target\*" -Destination $bin.FullName -Recurse
        # The example declares the original adapter basename in DllImport.
        Copy-Item -LiteralPath "$runtime\UgevrLuaBridge.dll" -Destination "$target\UGEVRLuaPose.dll" -Force
        Copy-Item -LiteralPath "$runtime\UnityVRRenderBridge.dll","$repo\vendor\openvr_api.dll" -Destination $bin.FullName -Force
        & ".\$target\LuaBridge.exe" "$repo\sdk\lua\height.lua" "$repo\sdk\lua\adjusted-height.lua"
        if ($LASTEXITCODE) { throw "$target production Lua bridge failed." }
    }
} finally {
    Pop-Location
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
