# Private build only. The D3D11 object is never linked into the stand-in.
[CmdletBinding()]
param([switch]$Warp)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$tools = & "$root/scripts/Resolve-BuildTools.ps1" -SdkRoot "${env:ProgramFiles(x86)}\Windows Kits\10"
$folder = Join-Path $root ('build/virtual-display-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$sdk = Split-Path ($tools.Include.Split(';') | Where-Object { $_ -like '*\um' }) -Parent
$includes = ($tools.Include.Split(';') + (Join-Path $sdk 'winrt')) | ForEach-Object { "/I$_" }
$libs = $tools.Lib.Split(';') | ForEach-Object { "/LIBPATH:$_" }
Push-Location -LiteralPath $folder
try {
    Write-Output "Private output $folder"
    & $tools.Compiler /nologo /std:c++17 /W4 /WX /EHsc /MD @includes /c "$PSScriptRoot/CompileOnly.cpp" /FoCompileOnly.obj
    if ($LASTEXITCODE -ne 0) { throw 'Virtual display staging compilation failed' }
    & $tools.Compiler /nologo /std:c++17 /W4 /WX /EHsc /MD @includes "$PSScriptRoot/StandIn.cpp" /FeStandIn.exe /link @libs
    if ($LASTEXITCODE -ne 0) { throw 'CPU stand-in compilation failed' }
    $dump = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    $symbols = & $dump /symbols CompileOnly.obj
    if ($LASTEXITCODE -ne 0 -or !($symbols -match 'MapCompleted@D3D11Transfer')) {
        throw 'Missing D3D11 staging object code'
    }
    $imports = & $dump /dependents StandIn.exe
    $libraries = @($imports -match '^\s*[^\s]+\.dll\s*$')
    if ($LASTEXITCODE -ne 0 -or !$libraries.Count -or
        ($libraries -notmatch '^\s*(?:kernel32|msvcp[0-9_]+|vcruntime[0-9_]+|api-ms-win-crt-[a-z0-9-]+)\.dll\s*$')) {
        throw 'Unexpected stand-in dependencies'
    }
    Write-Output 'PASS staging object code present, stand-in imports only kernel and CRT'
    & "$folder/StandIn.exe"
    if ($LASTEXITCODE -ne 0) { throw 'CPU callback contract failed' }
    & python -I -S -B "$PSScriptRoot/CheckSynthetic.py"
    if ($LASTEXITCODE -ne 0) { throw 'Synthetic stereo match failed' }
    if ($Warp) {
        & $tools.Compiler /nologo /std:c++17 /W4 /WX /EHsc /MD @includes "$PSScriptRoot/Warp.cpp" /FeWarp.exe /link @libs d3d11.lib
        if ($LASTEXITCODE -ne 0) { throw 'Private WARP fixture compilation failed' }
        & "$folder/Warp.exe"
        if ($LASTEXITCODE -ne 0) { throw 'Private WARP transfer failed' }
        & python -I -S -B "$PSScriptRoot/CheckWarp.py"
        if ($LASTEXITCODE -ne 0) { throw 'Independent v5 evidence check failed' }
    }
} finally {
    Pop-Location
}
