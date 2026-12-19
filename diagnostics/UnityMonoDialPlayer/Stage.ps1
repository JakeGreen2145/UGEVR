param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$project = (New-Item -ItemType Directory -Path $Destination).FullName
& "$PSScriptRoot\..\UnityMonoDial\Stage.ps1" -Destination "$project\Assets"
New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\MonoDialPlayer.cs" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\BuildMonoDial.cs" -Destination "$project\Assets\Editor"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
'UGEVR-private-mono-dial-v1' | Set-Content -Encoding ASCII "$project\MonoDialFixture.txt"
