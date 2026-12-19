# I44 controlled panel navigation player fixture

The private Unity 2019.4.31f1 Built-in Mono scene feeds authored navigation samples directly to the production `RecenterPanel` and renders with `RecenterPanelStereo`, the production texture and production eye projection. The fixture uses independent RGB24 D3D11 targets and managed stereo calibration with parallel eyes, asymmetric horizontal frusta and a 64 mm baseline. The built-in VR module supplies the `XRSettings` API for the runtime refusal check. The editor disables legacy VR in the private project, and the fixture imports no XR loader, game, injector bootstrap or native VR binding.

The trace covers a held direction at open, neutral rearm, directional focus, staged preview, Back rollback, source-token loss, held Submit on reopen, Apply and focus from the committed choice. An independent replay expects exact trace rows and compares both eyes for panel geometry, four button states, unchanged background outside the panel and byte-identical hidden frames. The scenario compares caller GL state across each draw and checks texture retirement after the deferred destruction frame.

The original model trace owns its preview and committed placement records. A separate owned route calls the production injector panel partial with an authored action feed, real Unity camera selection and a private `InjectorSession`. It keeps an independent gameplay sink that receives only the menu-filtered shared button levels. An unreserved stick click reaches the sink both before and during menu activation, while the reserved keyboard button produces no gameplay edge. Direction, Submit and Back remain on the dedicated panel feed. The owned trace checks held input, preview, ownership loss, neutral rearm, explicit Apply and a reopen from the committed default. Replay also checks the persisted placement heartbeat and both eyes at preview, loss, Apply and reopen.

The fixture supplies eligibility and optics locally and starts no game or runtime. Its gameplay proof is scoped to the cooperative shared-button sink. It does not cover OS input, physical input, game routing, desktop commands, compositor submission or canted eyes.

## Offline commands

Run the combined check from the clean fixture checkout after any desktop compiler pause ends.
It uses a fresh temporary staging directory outside the checkout and removes it on exit.

```powershell
python -B diagnostics/UnityPanelNavigation/check_offline.py
```

To diagnose an individual check, use the following commands.

```powershell
dotnet build tests/PanelNavigation/Editor/PanelNavigation.Editor.csproj
dotnet run --project tests/RecenterPanelStereo/RecenterPanelStereo.csproj
python -B -m unittest discover -s diagnostics/UnityPanelNavigation -p test_verify.py
powershell -NoProfile -File diagnostics/UnityPanelNavigation/Stage.ps1 -Destination X:/private/new-panel-navigation-stage
```

Staging copies the complete compile inventory from a clean checkout and records the revision and source hashes. It does not invoke Unity. The offline check also requires the same built-in VR module in the staged package manifest and the reference compile. The Python tests use authored pixels and include hidden-frame mutation, crossed eye and wrong-preview negatives.

The original `panel-navigation-3922e87` attempt failed before the fixture compiled because the validator launched a different editor command. Its successor `panel-navigation-3922e87-r1` used the correct command and failed with CS1069 because the staged manifest omitted the built-in VR module. Neither attempt reached the panel player or yielded paired pixels.

## Future controlled player check

A separately authorized runner would use the staged `Project` as `-projectPath` and Unity 2019.4.31f1 with `-batchmode -quit -force-d3d11 -executeMethod BuildPanelNavigation.Build`. Launch the resulting `PanelNavigation.exe` once with `-force-d3d11 -panelEvidence <fresh absolute evidence directory>`. Keep editor and player logs outside that directory. Require zero exits and replay with `python -B diagnostics/UnityPanelNavigation/verify.py <evidence directory>`. Keep the source hash manifest, trace, both RGB eyes at every step, teardown receipt and logs. These commands require graphical execution and are outside the offline implementation checks.
