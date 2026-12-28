# Contributing to UGEVR

UGEVR is a development preview. The [developer guide](docs/README.md) points to the rendering code, SDK examples and known limitations. The [open issues](https://github.com/JakeGreen2145/UGEVR/issues) track work across game integration, rendering, input, extensions and distribution.

## Check a change locally

Start a branch from the latest `origin/main`. Run these checks from the repository root with Python 3.11+ and the .NET 10 SDK.

```powershell
python -B -m unittest tests.test_distribution_docs tests.test_source_layout
dotnet run --project tests/FrameTimeTracker -c Release
```

For the managed runtime tests on Windows, restore the pinned SDK files and BepInEx first.

```powershell
.\scripts\Fetch-Dependencies.ps1
dotnet run --project tests/ManagedBoundary -c Release
```

For IL2CPP client changes, edit status codes, struct layouts and exported signatures in the native
`src/Il2Cpp*Abi.h` headers. [Bindings.targets](adapters/Il2Cpp/Bindings.targets)
calls Python 3.11+ during the managed build to generate the client bindings
under `obj`. The same headers supply the DLL export checks. Run
`./scripts/Test-Il2CppVrSessionOrchestrator.ps1` to exercise all seven modules.

For single-adapter session calls, declare the public partial method in
`Il2CppVrSessionOrchestrator.cs`. Its native status output selects the subsystem.
[bindings.py](adapters/Il2Cpp/bindings.py) lists adapter name differences and
the calls allowed during shutdown. Keep multi-step operations in C#.

The direct Unity bridge shares [one method list](src/Il2CppIcallMethods.h)
between C++ and C#. Append new entries to preserve existing symbol IDs and
fallback slots. Import `Bindings.targets` when compiling the managed bridge.
Run `./scripts/Test-Il2CppIcallBridge.ps1` to check the C ABI and managed calls.

Run the relevant tests for the component you changed as well. The [contributor build](docs/contributor-build.md) lists the Windows and Unity tools needed for native and engine builds.

For a pull request, describe the behavior that changed, how you tested it and any untested paths. Add a regression test for a bug where practical. For runtime changes, state the graphics API, runtime and test setup. If you cannot run a live test, explain what still needs verification. Every change needs independent review.

## Report a compatibility problem

Search for the game or component first. Include the game version, Unity version, scripting backend, rendering pipeline, graphics API and VR runtime when known. Give the shortest steps that reproduce the problem, what you saw, and whether you used a simulator or a physical headset. For performance reports, distinguish Unity updates, accepted stereo pairs and displayed frames.

Review log excerpts before posting. Keep personal paths, credentials, game files, saves and raw captures out of public issues and commits. Use a clean test copy and disposable saves for gameplay testing.

## Reuse

The [MIT license](LICENSE) permits modification and redistribution with the copyright and permission notice. Preserve the separate [upstream notices](THIRD_PARTY_NOTICES.md) for dependencies you redistribute.
