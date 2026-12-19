# Create a new source tree only. No Unity processes or installed project changes.
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$project = (New-Item -ItemType Directory -Path $Destination).FullName
& "$repo\sdk\examples\component-lookup\Stage.ps1" -Destination "$project\Assets"
Copy-Item -LiteralPath "$PSScriptRoot\DialPlayer.cs","$PSScriptRoot\DialRetention.cs" -Destination "$project\Assets"
New-Item -ItemType Directory -Path "$project\Assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\BuildDial.cs" -Destination "$project\Assets\Editor"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
'UGEVR-private-dial-v1' | Set-Content -Encoding ASCII "$project\DialFixture.txt"
