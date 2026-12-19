# Source staging only. Use the two private outputs of the reviewed example.
param([Parameter(Mandatory=$true)][string]$Destination,
      [Parameter(Mandatory=$true)][string]$PoseDirectory)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$example = "$repo\sdk\examples\UnityTrackedRig"
$project = (New-Item -ItemType Directory -Path $Destination).FullName
$assets = "$project\Assets"
New-Item -ItemType Directory -Path "$assets\Editor","$assets\Plugins\x86_64","$project\Packages","$project\ProjectSettings" | Out-Null
Copy-Item -LiteralPath "$repo\src\OpenVrPoseHost.cs","$repo\src\CameraOffset.cs","$repo\src\TrackingMath.cs",
    "$repo\sdk\tracking\AuthoredRig.cs","$example\CooperativeRigHost.cs","$example\RigChecks.cs",
    "$example\RigProbe.cs","$PSScriptRoot\RigPlayer.cs" -Destination $assets
Copy-Item -LiteralPath "$PSScriptRoot\BuildRig.cs" -Destination "$assets\Editor"
Copy-Item -LiteralPath "$PoseDirectory\UGEVR.Pose.dll" -Destination "$assets\Plugins"
Copy-Item -LiteralPath "$PoseDirectory\UGEVR.OpenXR.dll" -Destination "$assets\Plugins\x86_64"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
'UGEVR-private-rig-v1' | Set-Content -Encoding ASCII "$project\RigFixture.txt"
