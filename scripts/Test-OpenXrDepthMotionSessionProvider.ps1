$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw "Visual Studio C++ build tools not found." }
$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"

$outDir = Join-Path $root "build\tests"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$exe = Join-Path $outDir "OpenXrDepthMotionSessionProviderContract.exe"

$sources = @(
    (Join-Path $root "src\D3D11DepthMotionCapture.cpp"),
    (Join-Path $root "src\D3D11DepthMotionSubmitBridge.cpp"),
    (Join-Path $root "src\D3D12DepthMotionCapture.cpp"),
    (Join-Path $root "src\D3D12DepthMotionSubmitBridge.cpp"),
    (Join-Path $root "src\OpenXrDepthSpaceWarpHandoff.cpp"),
    (Join-Path $root "src\OpenXrDepthMotionCoordinator.cpp"),
    (Join-Path $root "src\OpenXrDepthMotionSessionProvider.cpp"),
    (Join-Path $root "tests\native\OpenXrDepthMotionSessionProviderContract.cpp")
)

$incOpenXr = Join-Path $root "vendor\openxr\include"
$srcArgs = ($sources | ForEach-Object { "`"$_`"" }) -join ' '
$cmd = "`"$vcvars`" >nul && cl /nologo /std:c++17 /EHsc /W4 /WX /I`"$incOpenXr`" /I`"$root\src`" $srcArgs /Fe:`"$exe`" /Fo`"$outDir\\`" /link d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib"
cmd /c $cmd
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $exe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
