# Development distribution

[S1: package the integrated development distribution with provenance](https://github.com/JakeGreen2145/UGEVR/issues/31) creates one experimental S1 distribution. Its physical gameplay status is unvalidated. Packaging success does not establish that a game works on a headset.

## Windows user release

See the [desktop walkthrough](user-guide.md) for game selection, launch review and cleanup.

Download the Windows x64 ZIP from GitHub Releases, extract it outside the game
directory, and open `controller/UGEVR.Frontend.exe`. The default release includes
the .NET 10 Desktop Runtime and uses the controller's native session deployment.
Windows x64, the Visual C++ runtime, and a configured OpenVR runtime are required
for a compatible Mono Unity game.

On a Windows build machine with the x64 .NET 10 SDK, PowerShell 7, and the Visual
Studio C++ x64 and x86 tools and Windows SDK, run:

```powershell
./scripts/Package-Release.ps1 -Destination ./build/UGEVR-win-x64
```

The release packager restores the pinned dependencies on first use, compiles
the injector against the [public reference stubs](../src/UnityReferenceStubs/README.md),
and uses x64 native DLLs from `build/runtimes/` and Win32 IL2CPP DLLs from
`build/runtimes/x86/`. It builds both sets if any DLL is missing.
Use `-BuildNative` to rebuild all native outputs, or `-FrameworkDependent` to produce a
smaller ZIP for machines with .NET 10 Desktop Runtime already installed.
GitHub Actions builds self-contained release ZIPs on `v*` tags and manual runs.
The ZIP stores ordinally sorted paths with fixed timestamps. Its manifest
contains SHA-256 hashes of the shipped files.

At the command line, set `--distribution-root` to `payload/` for x64 Mono.
For [eligible IL2CPP builds](installed-player-inspection.md#experimental-native-il2cpp-sessions),
use `payload-il2cpp/` for x64 or `payload-il2cpp-x86/` for x86. Omitting `--deployment-script` or passing
`--deployment-script native` selects native deployment. The release frontend
uses the packaged native deployment marker. Existing explicit PowerShell script
paths continue to use PowerShell 7. Native deployment writes the same version 1
receipt and restores files after the game process exits, including when
`stop` is requested. Restore preserves any files changed outside the session.

## Build once and package

Prepare the official BepInEx 5.4.23.5 Windows x64 release with `scripts/Fetch-Dependencies.ps1`. Packaging verifies the archive against its published release digest, `82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4`. The prepared BepInEx reference DLL must match that archive. The same script restores the OpenVR and OpenXR files and verifies their SHA-256 digests against the [SDK manifest](../vendor/vr-sdk.json).

Run this from PowerShell 7 with the chosen Mono game's Managed directory. Supply a public build label rather than a private path for `ReferenceBuild`.

```powershell
./scripts/Package-DevelopmentDistribution.ps1 `
    -Destination ./dist/UGEVR-development-new `
    -GameManaged $env:UGEVR_GAME_MANAGED `
    -ReferenceBuild 'Firewatch Unity 2017.4.40f1 Mono'
```

For older Mono games that throw from `BepInEx.Logging.DiskLogListener.Finalize` during exit, add `-DisableBepInExDiskLog` to the packaging command. This sets `Enabled = false` under `[Logging.Disk]` in the deployed loader configuration and records `bepinex_disk_log_disabled: true` in the manifest. It affects every plugin using that loader. Omit the switch if you need a separate BepInEx log. When using the switch, collect the Unity player log and check that it contains current injector messages. A preexisting `BepInEx/LogOutput.log` can contain stale data.

The Windows loader writes a full configuration at startup, including generated descriptions and mixed line endings. The package uses the pinned 5.4.23.5 template with those exact bytes so that startup does not invalidate the deployed file hash. Retain the template's Git attributes. Any later external configuration edit still triggers the normal restoration conflict check.

The destination directory and its sibling ZIP must be absent. The operation builds the managed injector once against that reference set, builds the native bridge, and publishes the controller for Windows x64. It never recursively deletes or overwrites an existing package. A failed partial destination is retained for inspection; choose another destination for a retry. Temporary build staging directories are retained under `build/`.

Add `-IncludeSymbols` to ship portable PDBs for the managed injector, controller and frontend. Their source paths are mapped to `/_/ugevr`. The PDBs live under `symbols/`, outside the deployed payload. The manifest records `symbols: managed_portable_pdb` and hashes each PDB. By default it records `symbols: omitted`. Native symbols are outside the scope of this distribution. `Package-Prototype.ps1` is the older payload-only prototype command.

The first baseline requires this one `UnityVRInjector.dll` and one native bridge to be used unchanged in both Firewatch and Outer Wilds. Separate per-game managed rebuilds do not satisfy that requirement.

## Layout and requirements

| Directory or file | Purpose |
| --- | --- |
| `payload/` | Game deployment files only: pinned loader, BepInEx core, configured `HideManagerGameObject = true`, one injector DLL, native bridge and OpenVR runtime DLL |
| `controller/` | Framework-dependent Windows x64 session controller and [desktop library and console frontend](console-frontend.md) |
| `scripts/Deploy-Session.ps1` | Reversible per-launch deployment |
| `scripts/Manage-Installation.ps1` | Optional [persistent installation](persistent-installation.md), update, rollback and removal |
| `scripts/Deployment-Receipt.ps1` | Shared path, receipt and restoration helpers required alongside both scripts |
| `distribution.yaml` | Version, source revision and dirty flag, build/dependency identities, source-file hashes and shipped-file hashes |
| `symbols/` | Optional portable PDBs for the three shipped managed binaries |
| `docs/`, `README.txt`, `THIRD_PARTY_NOTICES.md`, `vendor/` | Operating contracts, provenance and preserved BepInEx/OpenVR licenses and installed .NET host notices |

Normal operation needs Windows x64, the .NET 10 x64 Desktop Runtime, PowerShell 7 accessible as `pwsh.exe`, and the Visual C++ runtime required by the native `/MD` build. Game injection currently needs a compatible Windows x64 Mono Unity build, D3D11 and a configured OpenVR runtime. The controller is framework-dependent; the package does not contain a .NET runtime. The game uses its own Mono runtime, not the controller's .NET runtime.

No Frame Testbench executable, dependency or code is included. It remains an external testing integration. Game assemblies, game executables/assets, generated interop, development captures, runtime settings and personal paths are excluded. The manifest identifies UGEVR as MIT licensed. The [packaged notices](../THIRD_PARTY_NOTICES.md) include the copyright and permission notice. Dependencies retain their own licenses.

## Extracted session operation

Open `controller/UGEVR.Frontend.exe` to review and launch a compatible Mono game from the [desktop library](console-frontend.md#windows-desktop-library). Keep the extracted package in place through game exit and cleanup. Run console commands with `controller/UGEVR.Frontend.Cli.exe`.

The desktop session bar saves **Spectator mode** in the selected game's personal profile. Restart the game to apply it. While the window is following a session or after that session ends, **Export support bundle** lets you choose a local ZIP destination. It contains up to 128 timeline transitions and the last recorded eye dimensions and per-eye submission results when present. The report marks unavailable timing and submission data. Logs, captures, paths, saves and camera identifiers stay local. Open the ZIP to review it before sharing.

The following examples use generic paths. Choose a fresh session directory outside the game directory. Run `status`, `disable`, `configure` and `stop` against that directory afterward.

```powershell
./controller/UGEVR.Controller.exe launch `
    --exe 'C:\Games\Example\Example.exe' `
    --game-root 'C:\Games\Example' `
    --session-dir 'C:\UGEVR\sessions\example-new' `
    --distribution-root "$PWD/payload" `
    --deployment-script "$PWD/scripts/Deploy-Session.ps1" `
    --game-arg '-force-d3d11'

./controller/UGEVR.Controller.exe status --session-dir 'C:\UGEVR\sessions\example-new'
./controller/UGEVR.Controller.exe disable --session-dir 'C:\UGEVR\sessions\example-new'
./controller/UGEVR.Controller.exe stop --session-dir 'C:\UGEVR\sessions\example-new'
```

Pass `payload/` to the deployment operation, not the package root. The latter also contains tools and documentation. Deployment resolves conflicts only when explicitly selected, records ownership and restores unchanged owned files after the selected process exits. A deliberate stop does not silently terminate unrelated processes. Follow the controller and deployment contracts for incomplete cleanup and explicit owned-process termination.

## Manifest and checks

The YAML manifest has a versioned, emitted subset. `source_revision` identifies the Git commit and `source_dirty` reports modified/untracked source at packaging time. `source_files` records relative build-input names and SHA-256 hashes. `reference_files` identifies the Unity reference assembly filenames and SHA-256 hashes without shipping the assemblies. `files` hashes every shipped file except `distribution.yaml` itself. The packaging result supplies the sibling ZIP hash. Member paths are sorted ordinally and ZIP timestamps are fixed. Identical staged files and metadata packaged with the same compression implementation produce the same ZIP bytes. Rebuilding also requires the same source, reference assemblies, dependency bytes, toolchain and options.

| Capability | Evidence and package scope |
| --- | --- |
| Controller and reversible deployment | Controlled extracted-package fixture |
| Mono, D3D11 and OpenVR | Simulated evidence on named Firewatch and Outer Wilds builds |
| Spectator selection | Offline contract checks. Physical desktop output remains unverified |
| Standalone Mono, D3D11 and OpenXR | Experimental opt-in with `-IncludeOpenXRHost` |
| Retail IL2CPP | Experimental integrations outside this package |
| Physical headset gameplay | Unverified |

These are evidence categories for the named routes. Revalidate after a game build, adapter, runtime or profile change.

For source-side verification, put Python 3 on PATH so the test can generate a disposable Mono player with synthetic PE and wrapper metadata. Python is only needed to build the test fixture.

```powershell
./scripts/Test-DevelopmentDistribution.ps1 -Archive ./dist/UGEVR-development-new.zip
```

The verification extracts to a fresh test directory, checks declared hashes and file omissions, matches each optional PDB to its binary, starts the extracted controller CLI, and exercises deployment/restoration through the extracted script with a controlled child executable. The child represents a live injector handshake and does not launch Unity, SteamVR, a game or a headset. It verifies that no developer-only source path is needed by the extracted CLI or deployment operation.

The archive check includes a WinForms test. To repeat just that test from a Windows desktop with the .NET 10 SDK, Python and PowerShell 7 on PATH, use a trusted extracted package.

```powershell
./tests/Test-DesktopLaunchLifecycle.ps1 -PackageRoot ./dist/UGEVR-development-new
```

The test saves a personal profile through the packaged frontend, then hosts the packaged library form with disposable data and an empty Steam root. It selects a synthetic player, cancels the review, and tests an early exit before the first stereo submission. Two fresh launches exercise approval, simulated rendering, natural exit and restoration. A second library window checks session discovery. During the first successful launch the test cancels a live profile update, approves it on a fresh review and checks the injector acknowledgment. The next launch must start with the saved value. The synthetic player reports injector heartbeats without loading Unity or the deployed plugins.

The checks keep functional package behavior separate from the physical gate. Native/compositor/GPU behavior, actual game lifetime, headset stream readiness and 3 to 5 minutes of physical gameplay remain required evidence.

## Optional OpenXR D3D11 host

Add `-IncludeOpenXRHost` to the package command to build the [managed render host](openxr-d3d11-host.md) for integration work. The manifest records the production DLL at `payload/UGEVR.OpenXR.dll`, plus source hashes for the Khronos headers and license. The distribution check verifies their contents and rejects an undeclared or misplaced host. It also rejects bundled OpenXR loaders.

The default package omits this DLL. Neither package activates OpenXR during game deployment. The standalone Mono route requires an explicit player argument and a separately supplied trusted loader. Controller sessions remain OpenVR-only.
