# Stage source and the standalone overlay only. No loader, runtime or Unity invocation.
param([Parameter(Mandatory)][string]$Root,
      [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe')
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dir = (New-Item -ItemType Directory -Path $Root).FullName
$project = "$dir\Project"
$null = New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings"
Copy-Item "$PSScriptRoot\ExternalProbe.cs","$PSScriptRoot\FrameGrid.shader" "$project\Assets"
Copy-Item "$PSScriptRoot\BuildExternal.cs" "$project\Assets\Editor"
'{"dependencies":{}}' | Set-Content -Encoding ascii "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ascii "$project\ProjectSettings\ProjectVersion.txt"
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /warnaserror "/out:$dir\References.dll" `
    "/r:$managed\UnityEditor.dll" "/r:$managed\UnityEngine\UnityEngine.CoreModule.dll" "/r:$managed\UnityEngine\UnityEngine.dll" `
    "$project\Assets\ExternalProbe.cs" "$project\Assets\Editor\BuildExternal.cs"
if ($LASTEXITCODE) { throw 'Managed references failed' }
& "$repo\scripts\Package-V5Mono.ps1" -Editor $Editor -DataFolder V5Mono_Data -Destination "$dir\Overlay"
if (Get-ChildItem $dir -Filter openxr_loader.dll -Recurse) { throw 'Unexpected loader' }
