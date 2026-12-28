$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$tools = & "$root\scripts\Resolve-BuildTools.ps1"
$oldPath, $oldInclude, $oldLib = $env:Path, $env:INCLUDE, $env:LIB
try {
    $env:Path = (Split-Path $tools.Compiler -Parent) + ';' + $oldPath
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & "$root\sdk\lua\build.ps1"
    # Build only the shipping DLL. The handoff uses no graphics device or runtime.
    $out = New-Item -ItemType Directory -Force "$root\build\native-contract"
    Push-Location $root
    try {
        & $tools.Compiler /nologo /LD /EHs /std:c++17 /MD /O2 /Isdk\include /Isdk\host src\RenderBridge.cpp src\D3D11HiddenAreaDepth.cpp src\OpenVrPoseHost.cpp sdk\host\PosePublisher.cpp vendor\openvr_api.lib "/Fe$out\UnityVRRenderBridge.dll" "/Fo$out/" /link /MACHINE:X64
        if ($LASTEXITCODE) { throw 'Shipping bridge build failed' }
        Copy-Item -LiteralPath vendor\openvr_api.dll -Destination $out -Force
    } finally { Pop-Location }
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
