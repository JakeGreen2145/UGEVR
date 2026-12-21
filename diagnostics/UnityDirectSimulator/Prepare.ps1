param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$path = [IO.Path]::GetFullPath($Root)
if ($path -notmatch '^X:\\' -or (Test-Path -LiteralPath $path)) { throw 'Choose a fresh X: project' }
if ([IO.Path]::GetTempPath() -notmatch '^X:\\' -or (Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB) {
    throw 'X: temp and disk floors required'
}
$tools = & "$repo/scripts/Resolve-BuildTools.ps1"
$null = New-Item -ItemType Directory -Path "$path/Assets/Editor","$path/Assets/Plugins/x86_64",
    "$path/Packages","$path/ProjectSettings","$path/native-build"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$path/Packages/manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$path/ProjectSettings/ProjectVersion.txt"
Copy-Item -LiteralPath "$PSScriptRoot/DirectSimulatorEntry.cs" -Destination "$path/Assets"
Copy-Item -LiteralPath "$PSScriptRoot/BuildDirectSimulator.cs" -Destination "$path/Assets/Editor"
$sources = 'OpenXRD3D11Transfer','OpenXRFrame','OpenXRD3D11Frame','OpenXRD3D11Session','OpenXRD3D11Instance' |
    ForEach-Object { "$repo/src/$_.cpp" }
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location -LiteralPath "$path/native-build"
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT /LD /FeUgevrDirectSimulator.dll "$PSScriptRoot/DirectHost.cpp" @sources /link /Brepro d3d11.lib
    if ($LASTEXITCODE) { throw 'Direct host native compile refused' }
    Copy-Item -LiteralPath 'UgevrDirectSimulator.dll' -Destination "$path/Assets/Plugins/x86_64"
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
$inputs = [ordered]@{}
foreach ($folder in 'Assets','Packages','ProjectSettings') {
    foreach ($file in (Get-ChildItem -LiteralPath "$path/$folder" -File -Recurse | Sort-Object FullName)) {
        $inputs[$file.FullName.Substring($path.Length + 1)] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
}
[ordered]@{
    project = $path; inputs = $inputs; compiler = $tools.Compiler
    compilerSha256 = (Get-FileHash -LiteralPath $tools.Compiler).Hash
    executeMethod = 'BuildDirectSimulator.Build'; runtimeAuthorized = $false
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 "$path/build-inputs.json"
