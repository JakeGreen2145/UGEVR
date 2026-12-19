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
  OpenVR inputs come from the Git snapshot.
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

For PRs, send the exact commit and scoped build results to the assigned
reviewer. Keep private build directories, symbols and input paths local.
See [PR readiness and validation](agents/pr-validation.md) for evidence
bindings, the shadow rollout and the desktop queue handoff.

For repo-only work, run the applicable repository checks yourself and report
actual commands and outcomes for independent review. Keep build and runtime
claims tied to their own evidence. Route only GPU or genuine singleton or
shared-resource tests to exclusive validation when trusted policy requires
them. A mixed PR keeps the repository checks with its implementation worker
and submits only the ready exclusive portion.

Before rebuilding, compare the committed source, toolchain and dependency
inputs, and the check scope against retained provenance. Reuse trusted exact-source
artifacts for matching inputs under current gates. Automate repeatable checks
and rerun the checks affected by changed inputs or required by the current gate.
Share a short summary of new results and references to retained evidence.
For agent assignments and evidence reuse, see the
[workflow guidance](agents/pr-validation.md#agent-assignments-and-check-reuse).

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
[release candidate](release-candidate.md) with the installed .NET 10 runtime.
