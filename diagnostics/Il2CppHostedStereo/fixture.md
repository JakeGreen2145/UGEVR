# Independent desktop chart acceptance

This procedure qualifies a pristine camera-state fixture and an inactive
hosted copy. No stereo plugin is installed here. The chart guard checks
desktop state across 480 updates. It does not inspect pixels or prove any
render scheduling, stereo submission or headset result.

## Build a new project

Use a fresh, short absolute project directory on Windows x64 and the
[preflighted 2019.4.31f1 AOT editor](../../docs/windows-aot-toolchain.md).
Record the Git revision, compiler and SDK versions, editor revision
2019.4.31f1_bd5abf232a62 and SHA-256 of each input. Create only these project
inputs from this directory and the listed literal contents.

| Destination | Input |
| --- | --- |
| Assets/DesktopCheck.cs | DesktopCheck.cs |
| Assets/Editor/BuildDesktop.cs | BuildDesktop.cs |
| Assets/link.xml | link.xml |
| Packages/manifest.json | `{"dependencies":{"com.unity.modules.physics":"1.0.0"}}` |
| ProjectSettings/ProjectVersion.txt | `m_EditorVersion: 2019.4.31f1` |

The retention file preserves rendering and scene APIs for later inspection.
Keep the project free of loader and UGEVR code. Run the editor with the
project as working directory and these arguments, replacing placeholders
with absolute paths.

~~~text
-batchmode -force-d3d11 -quit -projectPath <project> -buildTarget Win64 -executeMethod BuildDesktop.Build -logFile <project>\editor.log
~~~

Require exit 0 within 30 minutes and a successful IL2CPP build. Neither
editor nor player may use -nographics. Record a sorted relative path and
SHA-256 inventory of the entire Player directory, including the backup,
GameAssembly.dll and HostedCamera_Data/il2cpp_data/Metadata/global-metadata.dat.
Keep logs and dependency cache outside Player.

## Two separate runs

For each run start HostedCamera.exe from its own directory with the following
arguments. Use a new absolute log path outside the player each time and
capture process output, arguments, elapsed time and exit code. Remove
UGEVR_HOSTED_PLAYER and UGEVR_HOSTED_STEREO from the child environment.
Require exit 0 within five minutes. A timeout or missing log fails the run.

~~~text
-batchmode -force-d3d11 -screen-fullscreen 0 -screen-width 800 -screen-height 600 -logFile <fresh-log>
~~~

Both Unity logs must contain exactly these two CHART lines once, in order.

~~~text
CHART start 2019.4.31f1 Linear Direct3D11
CHART unchanged=480
~~~

Reject any other version, color space or API even with a success marker.
Reject changed state, errors, exceptions or shader failures. Recheck the
entire pristine inventory after each run and staging.

1. **Pristine.** Run Player/HostedCamera.exe. Require no UGEVR_HOST events,
   loader files or generated interop. Retain this log separately.
2. **Inactive.** From the repository root stage the existing pinned BE794
   loader and bundled read-only camera plugin in a fresh sibling. Use a
   verified cache or add --fetch to populate it with hash-checked inputs.

~~~powershell
python diagnostics\Il2CppHosted\prepare.py "$project\Hosted" --player "$project\Player" --cache "$project\cache"
~~~

Confirm every copied player file has its original SHA-256 before and after
the run. Only the Unity backup directory is omitted. Save the staged loader,
plugin and configuration inventory. Require no prior BepInEx/interop
directory or loader logs. Run Hosted/HostedCamera.exe once. Preserve the
new BepInEx log and verify exactly one plugin event in it,
`UGEVR_HOST inactive=opt_in_required`. Reject startup, samples, refusal,
or any additional plugin event. Verify the loader reports successful
generation from this copy. Retain the complete new BepInEx/interop directory
and its sorted SHA-256 inventory including UnityEngine.CoreModule.dll and
Il2Cppmscorlib.dll with the build and source identities. Stop here.

## Controlled result at d967fdd

Unity 2019.4.31f1 (bd5abf232a62), MSVC 14.29.30133 and Windows SDK
10.0.16299.0 built the x64 IL2CPP fixture in 80.69 s. The pristine run
took 1.50 s and the inactive run took 10.55 s. All three exits were zero.
Both players logged the required chart lines. The inactive sibling
generated interop and logged exactly one plugin event,
`inactive=opt_in_required`. The full original inventory matched after
each step. The sibling's copied player files matched before and after
its run.

The receipt, logs and inventories are retained in `X:\u41chart-d967fdd`.
The receipt records source, build and log hashes. The following digests
pin the dependency set, the player inventory and the generated interop.

| Artifact | SHA-256 |
| --- | --- |
| inputs.json | `44fb229a64477fc24b23ec76c75e3283b71f1c064c17209c066cbdbf25830b4e` |
| pristine.json | `2b7976b09cf74b27ab2fd3192b512bc2b10b43b6e5389e7b8f25a979927aef7d` |
| staged.json | `bd96cf28f2b8c1cc4c3ccde61ba640fe4dc9ca9a5cfa8cc6778350be06b07ff3` |
| interop.json | `fa37c03155a6bd9c8fe287ed8d2a01f871bf313d50a89c58d7c2d1d058f1e110` |
