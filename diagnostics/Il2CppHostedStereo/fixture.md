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
