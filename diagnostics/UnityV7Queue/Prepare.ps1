# Offline only. No editor, player or runtime invocation.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$editor = 'C:\Program Files\Unity\Hub\Editor\6000.0.64f1\Editor\Unity.exe'
$data = Join-Path (Split-Path $editor -Parent) Data
$api = Join-Path $data PluginAPI
$hashes = [ordered]@{
    'IUnityInterface.h' = 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239'
    'IUnityGraphics.h' = '691412A70DC31CDB7D866CB76BAAABBEEABF2DE7D6815A9D6925F20ECFBF5ED5'
    'IUnityGraphicsD3D12.h' = '57063498F92A453AC030721C11411CE72874BE1581D694659A4A01B52F3046AA'
}
foreach ($name in $hashes.Keys) {
    if ((Get-FileHash -LiteralPath "$api\$name").Hash -ne $hashes[$name]) { throw "Wrong header $name" }
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$stage = (New-Item -ItemType Directory -Path $Root).FullName
$build = (New-Item -ItemType Directory -Path "$stage\Offline").FullName
$project = "$stage\Project"
$plugin = "$project\Assets\Plugins\x86_64"
$null = New-Item -ItemType Directory -Path $plugin,"$project\Assets\Editor","$project\Packages","$project\ProjectSettings"
'{"dependencies":{}}' | Set-Content -Encoding ascii "$project\Packages\manifest.json"
'm_EditorVersion: 6000.0.64f1' | Set-Content -Encoding ascii "$project\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath "$PSScriptRoot\QueueProbe.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildQueue.cs" -Destination "$project\Assets\Editor"
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
Push-Location $build
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$api","$repo\src\D3D12Transfer.cpp")
    & $tools.Compiler @flags /LD "$PSScriptRoot\Probe.cpp" /FeUgevrV7Queue.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'Plugin compilation failed' }
    & $tools.Compiler @flags "$PSScriptRoot\Checks.cpp" d3d12.lib dxgi.lib /FeChecks.exe
    if ($LASTEXITCODE) { throw 'Fixture compilation failed' }
    foreach ($mode in 'pass','old','missing','type','swap','stale','reset','foreign','register','configure','unregister') {
        & .\Checks.exe $mode
        if ($LASTEXITCODE) { throw "WARP refusal $mode" }
    }
    $managed = "$data\Managed"
    $refs = @("$managed\UnityEngine\UnityEngine.CoreModule.dll", "$managed\UnityEditor.dll",
              "$managed\UnityEngine\UnityEditor.CoreModule.dll", "$managed\UnityEngine\UnityEditor.BuildProfileModule.dll",
              "$data\NetStandard\ref\2.1.0\netstandard.dll") |
        Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { "/r:$_" }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /out:References.dll @refs "$project\Assets\QueueProbe.cs" "$project\Assets\Editor\BuildQueue.cs"
    if ($LASTEXITCODE) { throw 'Reference compilation failed' }
    Copy-Item -LiteralPath .\UgevrV7Queue.dll -Destination $plugin
    $inputs = [ordered]@{}
    foreach ($file in (Get-ChildItem $project -File -Recurse)) {
        $inputs[$file.FullName.Substring($project.Length+1).Replace('\','/')] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    [ordered]@{ editor=$editor; editorHash=(Get-FileHash $editor).Hash; headers=$hashes; inputs=$inputs } |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$stage\preflight.json"
    "Prepared V7Queue offline $((Get-FileHash "$stage\preflight.json").Hash)"
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
