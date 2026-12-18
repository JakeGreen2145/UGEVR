param([Parameter(Mandatory)]$Tools, [Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh native host build directory.' }
$output = New-Item -ItemType Directory -Path $OutputDirectory
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $output.FullName
try {
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $sources = 'OpenXRD3D11Transfer', 'OpenXRFrame', 'OpenXRD3D11Frame', 'OpenXRD3D11Session',
        'OpenXRD3D11Instance', 'OpenXRD3D11Handoff', 'OpenXRD3D11Host' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUGEVR.OpenXR.dll d3d11.lib @sources /link /Brepro
    if ($LASTEXITCODE -ne 0) { throw 'Production host compilation failed.' }
    # Verify the production ABI without loading code or contacting a runtime.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    $exports = & $dumpbin /nologo /exports UGEVR.OpenXR.dll
    if ($LASTEXITCODE) { throw 'Cannot inspect native host exports.' }
    foreach ($name in 'Event','Create','Tick','Take','Queue','Stop','Read','Release') {
        if (!($exports -match ("\sUgevrXr11" + $name + "\s*$"))) { throw "Missing host export UgevrXr11$name" }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
}
