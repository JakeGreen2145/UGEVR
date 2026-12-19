# Offline only. Stage a fresh controlled project and run the native and CLR
# compilation checks. Never call Unity, a graphics device or a runtime.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [Parameter(Mandatory)][string]$Root
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$version = (Get-Item -LiteralPath $Editor).VersionInfo.ProductVersion
if ($version -cne '2019.4.31f1_bd5abf232a62') { throw "Unknown editor $version" }
$data = Join-Path (Split-Path $Editor -Parent) Data
$api = Join-Path $data PluginAPI
$hashes = [ordered]@{}
foreach ($name in 'IUnityInterface.h','IUnityGraphics.h','IUnityGraphicsD3D12.h') {
    $hashes[$name] = (Get-FileHash -LiteralPath "$api\$name").Hash
}
if ($hashes['IUnityInterface.h'] -ne 'E23E267B57C049B438307542D62C30FBCD3FA77B6DAC3B08842EAE0DF10B8239' -or
    $hashes['IUnityGraphics.h'] -ne 'D5DDC8DA1DE0BDE01348B8DBD59D0BAC3D4FEE0902D248AD8186917F21416618' -or
    $hashes['IUnityGraphicsD3D12.h'] -ne '585E123386A0F1C238911CC7013D8091059DDC1D1E0C3D0683D1BB9F20B888D4') {
    throw 'Unexpected editor PluginAPI header set'
}
$tools = & "$repo\scripts\Resolve-BuildTools.ps1"
$project = (New-Item -ItemType Directory -Path $Root).FullName
$plugin = "$project\Assets\Plugins\x86_64"
$null = New-Item -ItemType Directory -Path $plugin,"$project\Assets\Editor","$project\Packages","$project\ProjectSettings"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath "$PSScriptRoot\RegistryProbe.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildRegistry.cs" -Destination "$project\Assets\Editor"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $project
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $flags = @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','/O2',"/I$api")
    & $tools.Compiler @flags /LD "$PSScriptRoot\Registry.cpp" /FeUgevrRegistry.dll /link /Brepro
    if ($LASTEXITCODE) { throw 'Plugin compilation failed' }
    & $tools.Compiler @flags "$PSScriptRoot\RegistryChecks.cpp" UgevrRegistry.lib /FeRegistryChecks.exe
    if ($LASTEXITCODE) { throw 'Fixture compilation failed' }
    & .\RegistryChecks.exe
    if ($LASTEXITCODE) { throw "Registry contract failed $LASTEXITCODE" }
    $managed = "$data\Managed"
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror /out:References.dll `
        "/r:$managed\UnityEditor.dll" "/r:$managed\UnityEngine\UnityEngine.CoreModule.dll" "/r:$managed\UnityEngine\UnityEngine.dll" `
        Assets\RegistryProbe.cs Assets\Editor\BuildRegistry.cs
    if ($LASTEXITCODE) { throw 'Managed references failed' }
    Copy-Item -LiteralPath .\UgevrRegistry.dll -Destination $plugin
    $inputs = [ordered]@{}
    foreach ($file in (Get-ChildItem Assets,Packages,ProjectSettings -File -Recurse)) {
        $inputs[$file.FullName.Substring($project.Length+1)] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $receipt = [ordered]@{
        editor=$version; headers=$hashes; inputs=$inputs; highestDeclared=5
        v7Registered=$null; queueObserved=$false; eyeStatesObserved=$false; submitted=$false
    }
    $receipt | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 "$project\preflight.json"
    "Prepared $project. Editor header v5, registry unobserved."
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
}
