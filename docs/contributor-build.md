# Offline contributor build for Windows x64

This opt-in build compiles the committed HEAD of a Git checkout. Commit source
changes before comparing builds. Use a short **new private path outside the
checkout**. The script leaves source, extracted dependencies, intermediate files,
symbols and hashes there for inspection, including on failure. Never distribute
this directory. No game, Unity project, running editor, headset or runtime is
needed.

## Prepare once

- Use x64 Windows PowerShell 5.1, Git for Windows and the x64 .NET SDK 10.0.300.
- Install Visual Studio 2019 C++ x64 tools (MSVC 14.29.30133, tested with
  cl 19.29.30143.0) and Windows SDK 10.0.16299.0. If discovery selects another
  compiler, pass -CompilerRoot pointing at the 14.29.30133 directory. Use
  -SdkRoot for a nonstandard Windows Kits 10 root.
- Supply a licensed Windows Unity 2019.4.31f1 editor (bd5abf232a62). Only file
  metadata and managed references under Editor\Data\Managed\UnityEngine are
  needed. The full contributor build checks the editor version and five
  reference hashes, including UnityEngine.PhysicsModule.dll. It stops before
  compiling when any reference is missing or differs from its pin. Older
  four-reference contributor exports remain usable for release-candidate
  packaging.
- Save the [official BepInEx Windows x64 5.4.23.5 archive](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip)
  unchanged. The script checks the same SHA-256 as the development package.
  Run `.\scripts\Restore-VrSdk.ps1 -Fetch` once to download the pinned OpenVR and OpenXR files. The offline build verifies their hashes against the committed manifest.
- From the repo root, prime the NuGet cache once with the pinned SDK while
  connected. This restores the pose SDK without compiling the injector.

```powershell
dotnet restore .\sdk\managed\UGEVR.Pose.csproj --configfile .\NuGet.Config
```

The offline build checks the original Microsoft.NETFramework.ReferenceAssemblies
and Microsoft.NETFramework.ReferenceAssemblies.net35 1.0.3 nupkg hashes, copies
those two packages to a private feed and restores to an empty package directory.
Use -PackageCache to override NUGET_PACKAGES or the default user cache.

## Build and compare

```powershell
$inputs = @{
    EditorPath = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
    BepInExArchive = "$HOME\Downloads\BepInEx_win_x64_5.4.23.5.zip"
}
.\scripts\Build-Contributor.ps1 @inputs -Destination "$env:TEMP\ugevr-private-01"
.\tests\ContributorBuild\Test.ps1 @inputs
```

The first command creates one build. The second makes two independent exports
under TEMP, exercises input and overwrite refusals and checks every output
against provenance.json. Both use single-job compilation. The private out
directory contains the net35 injector, x64 native bridge, framework-dependent
net10.0 controller, net35 pose SDK, symbols and two separately compiled consumers.

- pose-client.obj is the existing C assertion client from tests/PoseSdk.
  It uses only its own header and the public pose ABI.
- PoseRegistration.dll compiles sdk/examples/OpenVrPoseRegistration.cs against
  the two built net35 assemblies, with no host implementation sources.
  Neither consumer is linked into the bridge or activated by this check.

## Optional monolithic Mono injector

For a player using a single `UnityEngine.dll` without `UnityEngine.CoreModule.dll`,
build the managed plugin separately after restoring the normal dependencies.
Use the target player's own Managed directory and a separate private output
directory for each build.

```powershell
dotnet build src/UnityVRInjector.csproj -c Release -p:UnityLegacyMono=true `
    "-p:GameManaged=$managed" --artifacts-path $output
```

Use the inspected player version to select the extra build option. The
engine assembly itself may have a placeholder version.

| Unity player | Extra option |
| --- | --- |
| 5.2 | `-p:Unity52=true` |
| 5.3 | `-p:Unity53=true` |
| 5.4 | `-p:Unity54=true` |
| 5.5 | `-p:Unity55=true` |
| 5.6 or 2017.1 | None |

Unity 5.2 uses the level index, name and load notifications to invalidate
camera selections on level changes and reloads. This profile cannot identify
the scene that owns an individual object. Scene inventory, scene-scoped edits
and isolated canvas capture are unavailable. Use OpenVR on D3D11 and leave
the render preset empty. See the [render bridge checks](installed-player-inspection.md#engine-adapter-preflight).

Unity 5.3 checks the active scene when using the selected camera because
the later scene-change events are unavailable. A switch away and back
between checks can go undetected.

For Unity 5.2 and 5.3, use automatic culling and
the default asynchronous pose polling. Leave `UseEyeCullingMatrix` off and
`PoseCompletionWaitMs` at zero. UI and diagnostic modes that require
`Graphics.CopyTexture` are unavailable.

Unity 5.2 through 5.4 leave shadow quality, shadow resolution and soft particles under
game control. These profiles disable shadow reuse and hidden-area depth
masking because the engines lack APIs needed to verify and restore render state.
Desktop jitter requires a readable and writable non-jittered projection.
Separate temporal history also requires control of transparent jitter.
The injector checks these optional features at startup when requested.

The pre-5.6 profiles use older camera HDR and line renderer APIs and
require single-sample UI targets. They accept input only after a focus
callback and confirmation that the foreground Unity window belongs to this
process. Check focus loss and return in a live session before relying on input.

The resulting `UnityVRInjector.V5.dll` records the SHA-256 of its engine reference
in the assembly description. Rebuild it if that DLL changes. Keep the engine
files out of the distribution. See [runtime selection](openxr-d3d11-host.md)
for deployment and runtime requirements.

This profile targets Built-in rendering on D3D11. Offline builds have covered
Unity 5.2 through 5.6 and 2017.1 references. Earlier releases lack the targeted
render callback required by the bridge. The profile excludes SRP and D3D12 hooks, desktop camera
suppression and features requiring separate physics or animation modules.
Compilation alone does not establish working stereo rendering.

## Existing Mono loader reference checks

Use a separate output directory for each build. Stage verified copies of
`BepInEx.dll` and `0Harmony.dll` from the same BepInEx 5 core directory
in `$core`. Set `$bepHash` and `$harmonyHash` from the original inspection
report. For a modular Unity player using the .NET 4.x API, supply a staged
copy of its Unity references in `$managed`. This combination targets
.NET Framework 4.7.1 so that the UI assembly can reference mscorlib 4.
Omit `GameManaged` for a .NET 3.5 check against the repository Unity stubs.

```powershell
dotnet build src/UnityVRInjector.csproj -c Release --artifacts-path $output `
    "-p:ExistingLoaderReferences=$core" "-p:GameManaged=$managed"
if ($LASTEXITCODE) { throw 'Reference build failed' }
$plugin = Join-Path $output 'bin/UnityVRInjector/release/UnityVRInjector.dll'
.\scripts\Test-ExistingLoaderReferences.ps1 -Injector $plugin -LoaderCore $core `
    -InjectorSha256 (Get-FileHash -LiteralPath $plugin).Hash `
    -BepInExSha256 $bepHash -HarmonySha256 $harmonyHash -RequireExactIdentity
```

The verifier reads metadata and checks direct type and member references,
assembly identities and hashes. Run it in a clean PowerShell process with
the repository's pinned Cecil dependency. The build does not package loader
DLLs. A match leaves custom patcher behavior, transitive dependencies and
runtime binding unverified. It does not authorize automatic deployment.

## Experimental integer-event bridge

Unity 5.1 and earlier expose a [native plugin interface](https://docs.unity3d.com/510/Documentation/Manual/NativePluginInterface.html)
where the script issues an integer and Unity calls `UnityRenderEvent`.
The integer carries no plugin address. Another listener could act on the same
value. Use this bridge only in an isolated test player where the host controls
all event producers and listeners. The controller continues to refuse automatic
deployment for these versions.

On Windows, run the following offline tests with the pinned OpenVR SDK,
MSVC, the Windows SDK, .NET 10 and .NET Framework 4.7.1 reference assemblies.

```powershell
.\scripts\Test-LegacyRenderBridge.ps1
```

For x86 and x64, the script checks that the regular bridge omits the legacy
exports. It builds an experimental `UnityVRRenderBridge.dll` with
`UGEVR_LEGACY_RENDER_EVENTS` under `build/legacy-render-contract/<architecture>`.
The native test uses a software D3D11 device and a simulated compositor.
The managed test exercises the compiled DLL through the real P/Invoke bindings
and simulates Unity's integer event delivery. Neither test launches Unity or
starts a VR session. The standard packages omit the experimental plugin.

For offline compilation, read `engine_adapter.experimental_mono_profile`
from the inspection report. Supply the corresponding option alongside
`UnityLegacyMono=true` and a private output directory per engine build.

| Profile | Reference coverage |
| --- | --- |
| `UnityEarly` | Unity 4.2, 4.3, 4.5, 4.6, 4.7 and 5.0.0 |
| `Unity50` | Unity 5.0.2 |
| `Unity51` | Unity 5.1.3 |

For example, the following commands build and verify an early player
against its own Managed directory. The check reads assembly metadata
without loading player code. It verifies the embedded engine hash, resolves
Unity type and member references and checks the integer event overload.

```powershell
dotnet build src/UnityVRInjector.csproj -c Release -p:UnityLegacyMono=true `
    -p:UnityEarly=true "-p:GameManaged=$managed" --artifacts-path $output
.\scripts\Test-LegacyInjectorReferences.ps1 -GameManaged $managed `
    -Injector "$output\bin\UnityVRInjector\release\UnityVRInjector.V5.dll"
```

The early profile requires an isolated test host with
`UGEVR_UNITY_EARLY=1`. It draws through a private camera and uses a
per-camera post-render callback to check that each eye finished. It selects
an eligible main camera or a single unambiguous perspective camera. It
skips orthographic, offscreen and overlay cameras. Level changes invalidate
the selection. Tracking assumes one game unit per meter. Controller sessions,
input mapping and optional rendering features are unavailable.

All three profiles require OpenVR on D3D11. The experimental bridge accepts
live D3D11 texture interfaces or single-mip 2D shader resource views. It
resolves a view to the underlying texture before checking device ownership
and rendering. GPU timing events, variable rate shading and native canvas
diagnostics are unavailable.

Unity must register the same native module that the injector calls. The
device callback and render callback must arrive on the same thread. A single
managed issuer stages each operation against a frame and texture revision,
then posts the resulting one-use ticket through `GL.IssuePluginEvent(int)`.
The native bridge consumes tickets in order and reuses the OpenVR frame
handler. A final drain can finish after managed disposal. If shutdown races
an active submission and resources cannot be released safely, the bridge
retains them until process exit and refuses another session.

Before enabling a player, verify plugin registration, callback ownership,
device and thread identity, stereo output and shutdown in a controlled Unity
run. A passing software-device test leaves those checks open.

## Evidence limits

On one prepared desktop, two distinct build paths produced identical SHA-256
values for all six PE files, four managed PDBs, the C object and both controller
JSON files. The native bridge PDB retained absolute paths and differed. Its hash
was the only provenance difference. The comparison permits that single exception
and reports it. Keep symbols with their own build. The manifest records HEAD,
tool versions, dependency hashes and output hashes. It does not attest to a clean
machine or cover the private intermediate tree.

This is compile evidence for [#58](https://github.com/JakeGreen2145/UGEVR/issues/58).
Release packaging, in-game activation, deployment and runtime compatibility
require separate validation.

Report the commit, toolchain, checks and results in the pull request.
Keep private build directories, symbols and input paths local. Build evidence
alone cannot establish runtime behavior. See [Contributing](../CONTRIBUTING.md)
for the offline tests and reporting guidelines.

## Include the offline Lua SDK example

Download the [Lua 5.4.8 source archive](https://www.lua.org/ftp/lua-5.4.8.tar.gz)
before building. Pass its path explicitly to opt in. The build checks the
pinned archive SHA-256 before creating output, then verifies a private copy
and extracts only that copy with Windows system tar. Provenance records the Git
revision, resolved tool versions,
Lua archive hash, Windows tar version and hash, and output hashes.

```powershell
.\scripts\Build-Contributor.ps1 @inputs -Destination "$env:TEMP\ugevr-lua-private-01" -LuaSourceArchive .\lua-5.4.8.tar.gz
.\tests\ContributorBuild\Test.ps1 @inputs -LuaSourceArchive .\lua-5.4.8.tar.gz
```

The build adds `lua-pose.exe`, `height.lua`, the upstream Lua notices, and a
native PDB. The two-path build comparison checks the executable, script and
notices byte for byte. Each build records its own native PDB hash.
The optional export includes the three example files in public and the Lua
PDB in private-symbols. Run the [offline example](../sdk/lua/Offline.md)
from the detached public export, using `lua-pose.exe` as the executable.
This host uses synthetic poses and requires no game, Unity launch, headset or
VR runtime.

## Export and verify contributor artifacts

Run the exporter against a completed private build. It checks the original
inventory and hashes before copying files.

    $export = .\scripts\Contributor-Artifacts.ps1 -BuildDirectory "$env:TEMP\ugevr-private-01" -Destination "$env:TEMP\ugevr-export-01"
    $export | Format-List

Distribute only the public directory. It holds binaries, the C object,
controller metadata and a manifest with SHA-256 checksums. The SDK-generated
controller apphost embeds an absolute build path, so invoke the DLL directly
with the installed .NET 10 runtime. The exporter screens the selected public
outputs for common absolute Windows path strings in ASCII and UTF-16.
Keep private-symbols local. It holds the PDBs, original build provenance
and its own checksum manifest.

    $root = "$env:TEMP\ugevr-export-01"
    .\scripts\Contributor-Artifacts.ps1 -PublicDirectory "$root\public" -ExpectedManifestHash $export.PublicManifestSha256
    dotnet "$root\public\UGEVR.Controller.dll" --help
    .\scripts\Contributor-Artifacts.ps1 -SymbolsDirectory "$root\private-symbols" -ExpectedManifestHash $export.PrivateManifestSha256
    .\scripts\Contributor-Artifacts.ps1 -PublicDirectory "$root\public" -MatchingSymbolsDirectory "$root\private-symbols" -ExpectedManifestHash $export.PublicManifestSha256

Verification needs only the script and the copied directory or pair. Record the
manifest digests separately through a trusted channel. A directory checked
without an expected digest is checked for consistency with its own manifest.
The public manifest pins the exact private manifest, and paired verification
checks the build revision and binary hashes from the original provenance.
An interrupted export can leave a partial directory. Verify before use and
retry with a fresh destination.

Run tests\ContributorBuild\Test-Artifacts.ps1 with -FirstBuild and -SecondBuild
pointing to the two private outputs from the build comparison. It verifies
detached copies, runs controller help, and exercises mismatched symbols,
modified payloads, modified manifests and bad build input. The development
distribution remains the route for deployment and runtime dependencies.

## Optional console frontend

Add -IncludeFrontend to Build-Contributor.ps1 to build the console alongside
the exact controller from the same source snapshot and SDK. The build checks
that the controller DLL copied beside the frontend matches the contributor
controller byte for byte. The exporter puts the frontend DLL and .NET runtime
metadata in the public set and its managed PDB in the matching private set.
Use dotnet UGEVR.Frontend.dll preferences show from an extracted
[development distribution](development-distribution.md) with the installed .NET 10 runtime.
