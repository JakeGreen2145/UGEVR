$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
& "$root\sdk\lua\build.ps1" -Tests
& "$root\scripts\Test-NativeFrameBridge.ps1"
dotnet build "$PSScriptRoot\LuaBridge.csproj" -c Release -p:Platform=x64
if ($LASTEXITCODE) { throw 'Lua bridge test build failed' }
foreach ($target in 'net35','net10.0') {
    $bin = "$PSScriptRoot\bin\x64\Release\$target"
    foreach ($file in 'native-contract\UnityVRRenderBridge.dll','native-contract\openvr_api.dll','LuaPose\UGEVRLuaPose.dll') {
        Copy-Item -LiteralPath "$root\build\$file" -Destination $bin -Force
    }
    & "$bin\LuaBridge.exe" "$root\sdk\lua\height.lua" "$root\sdk\lua\adjusted-height.lua"
    if ($LASTEXITCODE) { throw "$target Lua bridge tests failed" }
}
