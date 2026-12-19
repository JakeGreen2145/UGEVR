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
  needed. The script checks the editor version and four reference hashes.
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
Release packaging, Lua, activation, deployment and runtime compatibility require
separate validation. Existing build and distribution commands are unchanged.
