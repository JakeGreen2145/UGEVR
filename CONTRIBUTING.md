# Contributing to UGEVR

UGEVR is a development preview. The [developer guide](docs/README.md) points to the rendering code, SDK examples and known limitations. The [open issues](https://github.com/JakeGreen2145/UGEVR/issues) track work across game integration, rendering, input, extensions and distribution.

## Check a change locally

Start a branch from the latest `origin/main`. From the repository root, use Python 3.11 or later for these game-free checks.

```powershell
python -m pip install PyYAML==6.0.2
python -B -m unittest tests.test_distribution_docs tests.test_smoke_evidence tests.test_il2cpp_openvr_stack_evidence tests.test_openvr_vsync_slot_selection
```

These tests cover the distribution notices, smoke evidence and OpenVR timing. Run the relevant tests for the component you changed as well. For C# changes, install the .NET 10 SDK and build the affected project. The [contributor build](docs/contributor-build.md) lists the Windows and Unity tools needed for native and engine builds.

For a pull request, describe the behavior that changed, how you tested it and any untested paths. Add a regression test for a bug where practical. For runtime changes, state the graphics API, runtime and test setup. If you cannot run a live test, explain what still needs verification. Every change needs independent review.

## Report a compatibility problem

Search for the game or component first. Include the game version, Unity version, scripting backend, rendering pipeline, graphics API and VR runtime when known. Give the shortest steps that reproduce the problem, what you saw, and whether you used a simulator or a physical headset. For performance reports, distinguish Unity updates, accepted stereo pairs and displayed frames.

Review [diagnostic exports](docs/support-bundle.md) before posting. Keep personal paths, credentials, game files, saves and raw captures out of public issues and commits. Use a clean test copy and disposable saves for gameplay testing.

## Reuse

The [MIT license](LICENSE) permits modification and redistribution with the copyright and permission notice. Preserve the separate [upstream notices](THIRD_PARTY_NOTICES.md) for dependencies you redistribute.
