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
after collecting evidence. Live validation remains pending.
