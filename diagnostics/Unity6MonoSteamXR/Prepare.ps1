param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Editor)
$ErrorActionPreference='Stop'
$repo=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$rootPath=[IO.Path]::GetFullPath($Root)
if ($rootPath -notmatch '^X:\\' -or (Test-Path -LiteralPath $rootPath) -or
    [IO.Path]::GetTempPath() -notmatch '^X:\\' -or
    (Get-PSDrive C).Free -lt 10GB -or (Get-PSDrive X).Free -lt 50GB) { throw 'Fresh X stage and disk floors required' }
if ((Get-FileHash -LiteralPath $Editor).Hash -ne '3B1D93EEFA2BBCA789D99C83886266F13A58D5CBE5CFE8F2392A41CB45E11B05') {
    throw 'Unexpected Unity editor'
}
$api=Join-Path (Split-Path $Editor -Parent) 'Data/PluginAPI'
$tools=& "$repo/scripts/Resolve-BuildTools.ps1"
$null=New-Item -ItemType Directory -Path "$rootPath/Assets/Editor","$rootPath/Assets/Plugins/x86_64",
    "$rootPath/Packages","$rootPath/ProjectSettings","$rootPath/native"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$rootPath/Packages/manifest.json"
'm_EditorVersion: 6000.0.64f1' | Set-Content -Encoding ASCII "$rootPath/ProjectSettings/ProjectVersion.txt"
Copy-Item "$PSScriptRoot/SteamXRFixtureEntry.cs","$PSScriptRoot/SteamXRSrpEyes.cs","$repo/src/UnityD3D12Scheduler.cs","$repo/src/UnityD3D12OpenXR.cs" "$rootPath/Assets"
Copy-Item "$PSScriptRoot/link.xml" "$rootPath/Assets"
Copy-Item "$PSScriptRoot/BuildSteamXRFixture.cs" "$rootPath/Assets/Editor"
$sources='UnityD3D12Plugin','UnityD3D12Adapter','D3D12Transfer','OpenVRD3D12Submission','UnityD3D12Producer','UnityD3D12OpenXR',
    'OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Instance','OpenXRD3D12Session','OpenXRActions' |
    ForEach-Object { "$repo/src/$_.cpp" }
$oldInclude,$oldLib=$env:INCLUDE,$env:LIB
Push-Location "$rootPath/native"
try {
    $um=$tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE=$tools.Include+';'+(Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB=$tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT "/I$api" /LD /FeUgevrUnityD3D12.dll @sources /link /Brepro
    if ($LASTEXITCODE) {throw 'SteamXR native bridge compile failed'}
    Copy-Item UgevrUnityD3D12.dll "$rootPath/Assets/Plugins/x86_64"
} finally {
    $env:INCLUDE,$env:LIB=$oldInclude,$oldLib
    Pop-Location
}
