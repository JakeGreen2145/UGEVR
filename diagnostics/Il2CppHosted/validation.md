# Hosted IL2CPP startup probe (#41)

This experiment adds a BepInEx 6 plugin to a **fresh copy** of a controlled
Windows x64 Unity 2019.4.31f1 IL2CPP player after it is built. The player
contains only the independent scene scenario. It has no UGEVR source,
native bridge, plugin registration or linker overrides. Keep the original
player as the baseline. Do not use this on an installed game.

The host provides CoreCLR and Il2CppInterop. The plugin requires an exact
executable-path opt-in and the HostedCamera.exe process filter. The opt-in
controls the plugin, while the staged loader itself starts on every launch
of the copy. The plugin registers one BepInEx component and reads Camera.main,
Unity object equality, active/owning scenes and world pose on LateUpdate.
It publishes through UgevrCameraV1 and logs the native readback. On disable,
quit or owner-thread unload it drains and verifies the closed bridge, releases
its library reference and destroys only its component. The provider and
registered type remain process-owned. No camera writes, late attachment,
stereo, general deployment or public controller integration are claimed.

## Build and offline checks

Use Windows x64, Python 3.12+, curl.exe, .NET 10 SDK and MSVC x64 with
Windows SDK. Run from the repo root with fresh output directories.

~~~powershell
$d = "diagnostics\Il2CppHosted"
python "$d\prepare.py" build\hosted --fetch
dotnet build "$d\Offline" -c Release
foreach ($case in 'inactive','version','normal','fault') {
    dotnet "$d\Offline\bin\Release\net10.0\Offline.dll" build\hosted\UgevrCamera.dll $case
    if ($LASTEXITCODE) { throw $case }
}
python "$d\test_hosted.py"
~~~

The first command fetches four SHA-256 pinned dependencies into
build/hosted-cache. Omit --fetch to require the cache. The standalone build
uses BepInEx win-x64 IL2CPP 6.0.0-be.794+54792c7, its own runtime assemblies,
its UnityEngine.CoreModule compile reference and Il2CppInterop.ReferenceLibs
1.0.0. Only the plugin and compiled camera bridge go into the plugin folder.
The 2019.4.31 base library archive is staged locally with a filename-only
loader setting. Generated interop must come from the actual player at startup.
Keep the local bundle private. The offline executable uses fake provider and
Unity objects with the real native bridge. Its output cannot qualify a player.

## Controlled validation only

In a fresh, short, absolute project path, copy Scenario.cs to Assets and
BuildHosted.cs to Assets/Editor. Use an empty dependencies object in
Packages/manifest.json and m_EditorVersion: 2019.4.31f1 in
ProjectSettings/ProjectVersion.txt. Run the preflighted AOT editor with
the project as working directory and arguments
-batchmode -nographics -quit -projectPath <project> -buildTarget Win64
-executeMethod BuildHosted.Build -logFile <project>\editor.log.
Use a 30-minute build limit. Record editor revision, compiler, source hashes,
pristine player inventory and GameAssembly/metadata hashes. Confirm the
pristine player emits the six HOST_TRUTH lines without UGEVR_HOST.

From the repository root with the same verified cache and absolute $project,
stage the already-built player with

~~~powershell
python diagnostics\Il2CppHosted\prepare.py "$project\Hosted" --player "$project\Player"
~~~

The dependency cache must resolve outside Player, even when fetching.
The staging command checks the fixture layout, x64 PE signatures, serialized
version, metadata and loader conflicts. It creates Hosted-build and Hosted
siblings. It launches nothing. Compare all copied player files with baseline
hashes, excluding the Unity backup directory. Record loader and plugin hashes.

Launch the staged HostedCamera.exe from its own folder with -batchmode
-nographics -logFile <absolute-fresh-log> and a five-minute timeout. First
leave UGEVR_HOSTED_PLAYER unset. Require a zero exit, all ground truth and
only UGEVR_HOST inactive=opt_in_required from the plugin. Save the BepInEx
log and generated interop hashes. Repeat with UGEVR_HOSTED_PLAYER set in
the child environment to the absolute staged executable path, using fresh
logs. Require zero exit and run

~~~powershell
python diagnostics\Il2CppHosted\verify.py <unity-log> <bepinex-log>
~~~

Both logs include Unity Time.frameCount. Rebuild the fixture when upgrading
from logs without frame IDs. The verifier matches native readback at all six
truth frames and requires consecutive callback frames. Motion and replacement
must appear in the same update. Destruction and scene replacement may take
effect in that LateUpdate or the next one. Require motion, a cleared gap, reacquisition,
scene change, two observed destructions and four generations, plus ordered
native readback and exactly one successful drain. Preserve both logs on
failure. Distinguish provider startup, interop generation, stripped wrappers,
component registration, callback and cleanup failures. A provider failure
before plugin load has no plugin refusal. Discard only the private copies
after collecting evidence.

## Controlled result at 2e913cd

One private Unity 2019.4.31f1 (bd5abf232a62) x64 Release IL2CPP build
with MSVC 19.29.30143 took 105.36 s. All four cached inputs passed the
pins outside Player. The four offline bridge cases and Python controls
passed. Local evidence is under `X:\u41h2e913cd` with editor.log,
compiler.txt, sources.json, staged.json and separate run receipts.

* Pristine (0.73 s) emitted six truth rows and no plugin events.
* Inactive (12.67 s) generated interop from the sibling player's metadata.
  Its sole plugin event was `inactive=opt_in_required`.
* Child-only exact-path opt-in (1.67 s) registered Ugevr.Hosted.Observer.
  Native readback matched Unity frames 8, 13, 18, 23, 28 and 38 within
  this process. Object and scene IDs can differ between processes.
  All 40 LateUpdate samples were consecutive. Motion at 10, replacement
  at 15, destruction and clearing at 20, reacquisition at 25 and scene
  replacement with the second destruction at 31 produced four generations.
  The only cleanup event was `cleanup=Ok read=Drained`.

All exits were zero. Every copied player file matched before and after
both staged runs. The complete original inventory including Unity's backup
matched after baseline, staging and each hosted exit. Interop hashes
matched across hosted exits. No Unity or HostedCamera process remained.
This qualifies the controlled headless fixture only.

| SHA-256 input | Digest |
| --- | --- |
| GameAssembly.dll | `5ece9d313e47b752dbc9ded73cc68fd1b8a7846fc5f30547b8c57f57fb1a6cef` |
| global-metadata.dat | `29988d658339ea5ef5de204ef3b3f9eb79daf5af90665ecbf513cbbdbb55b387` |
| winhttp.dll | `0f39399eba05dea9419781187ae2a6b0555afcdf1859f1319b6213be7729013b` |
| Ugevr.Hosted.dll | `b2f37fe0e99462eb5e3bd8bd79e6a92ef08eaff71695a94ea49d8121bfdf2283` |
| UgevrCamera.dll | `eed153f2934066d0eb1f48b73f721aea4f96ad09aa796a9ed6e4f1eb12f3c466` |
| pristine.json | `ccefea4b618fa654fc891c7d640eda1b21139a35843589467d2d233d6e7d8097` |
| active-interop.json | `31e48e739c1505f678f955aee1d1baa6605131e5309fd0aa2f41d6d9753dfec3` |

Replay without launching the fixture from the repository root.

~~~powershell
$p = 'X:\u41h2e913cd'
python diagnostics\Il2CppHosted\verify.py "$p\active.log" "$p\active-loader.log"
~~~
