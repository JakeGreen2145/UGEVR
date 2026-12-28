# Contributing to UGEVR

UGEVR is a development preview. The [developer guide](docs/README.md) points to the rendering code, SDK examples and known limitations. The [open issues](https://github.com/JakeGreen2145/UGEVR/issues) track work across game integration, rendering, input, extensions and distribution.

## Check a change locally

Start a branch from the latest `origin/main`. From the repository root, use Python 3.11 or later for these game-free checks.

```powershell
python -B -m unittest tools.test_check_and_pr
python tools/check_and_pr.py
```

The second command chooses checks from the changed files. For C# changes, install the .NET 10 SDK and build the affected project. The [contributor build](docs/contributor-build.md) lists the Windows and Unity tools needed for native and engine builds.

For a pull request, describe the behavior that changed, how you tested it and any untested paths. Add a regression test for a bug where practical. Runtime changes need a matching [GPU test](docs/agents/pr-validation.md) and every change needs independent review. Leave live testing to the project runner if you lack the setup.

## Report a compatibility problem

Search for the game or component first. Include the game version, Unity version, scripting backend, rendering pipeline, graphics API and VR runtime when known. Give the shortest steps that reproduce the problem, what you saw, and whether you used a simulator or a physical headset. For performance reports, distinguish Unity updates, accepted stereo pairs and displayed frames.

Review [diagnostic exports](docs/support-bundle.md) before posting. Keep personal paths, credentials, game files, saves and raw captures out of public issues and commits. Use a clean test copy and disposable saves for gameplay testing.

## Reuse

The [MIT license](LICENSE) permits modification and redistribution with the copyright and permission notice. Preserve the separate [upstream notices](THIRD_PARTY_NOTICES.md) for dependencies you redistribute.
