# Source staging only. IL2CPP needs the callback annotation compiled into the player.
param([Parameter(Mandatory=$true)][string]$Destination,
      [Parameter(Mandatory=$true)][string]$PoseDirectory,
      [switch]$Il2Cpp)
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
if ($Il2Cpp) {
    Copy-Item -LiteralPath "$repo\sdk\managed\PoseClient.cs" -Destination $assets
    $marker = 'UGEVR-private-rig-il2cpp-v1'
} else {
    Copy-Item -LiteralPath "$PoseDirectory\UGEVR.Pose.dll" -Destination "$assets\Plugins"
    $marker = 'UGEVR-private-rig-v1'
}
Copy-Item -LiteralPath "$PoseDirectory\UGEVR.OpenXR.dll" -Destination "$assets\Plugins\x86_64"
'{"dependencies":{}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
$marker | Set-Content -Encoding ASCII "$project\RigFixture.txt"
