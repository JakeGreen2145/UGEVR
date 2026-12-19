$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$tools = & "$root\scripts\Resolve-BuildTools.ps1"
$oldPath, $oldInclude, $oldLib = $env:Path, $env:INCLUDE, $env:LIB
try {
    $env:Path = (Split-Path $tools.Compiler -Parent) + ';' + $oldPath
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    & "$root\sdk\lua\build.ps1"
    & "$root\scripts\Test-NativeFrameBridge.ps1"
    dotnet build "$PSScriptRoot\LuaHandoff.csproj" -c Release -p:Platform=AnyCPU
    if ($LASTEXITCODE) { throw 'Controlled handoff build failed' }
    $bin = "$PSScriptRoot\bin\Release\net10.0"
    foreach ($file in 'native-contract\UnityVRRenderBridge.dll','native-contract\openvr_api.dll','LuaPose\UGEVRLuaPose.dll') {
        Copy-Item -LiteralPath "$root\build\$file" -Destination $bin -Force
    }
    python -B "$PSScriptRoot\check.py" -v
    if ($LASTEXITCODE) { throw 'Lua handoff checks failed' }
} finally {
    $env:Path, $env:INCLUDE, $env:LIB = $oldPath, $oldInclude, $oldLib
}
