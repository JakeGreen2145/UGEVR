# I44 controlled panel navigation player fixture

The private Unity 2019.4.31f1 Built-in Mono scene feeds authored navigation samples directly to the production `RecenterPanel` and renders with `RecenterPanelStereo`, the production texture and production eye projection. The fixture uses independent RGB24 D3D11 targets and managed stereo calibration with parallel eyes, asymmetric horizontal frusta and a 64 mm baseline. There is no game, injector bootstrap, XR package or native VR binding.

The trace covers a held direction at open, neutral rearm, directional focus, staged preview, Back rollback, source-token loss, held Submit on reopen, Apply and focus from the committed choice. An independent replay expects exact trace rows and compares both eyes for panel geometry, four button states, unchanged background outside the panel and byte-identical hidden frames. The scenario compares caller GL state across each draw and checks texture retirement after the deferred destruction frame.

The fixture owns the preview and committed placement records. It covers production model and renderer behavior. Injector registration, gameplay routing and session commits are covered by the managed `tests/RecenterPanelStereo` host harness. This fixture does not exercise runtime tracking, game input, desktop commands, compositor submission or canted eyes.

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

Staging copies the complete compile inventory from a clean checkout and records the revision and source hashes. It does not invoke Unity. The Python tests use authored pixels and include hidden-frame mutation, crossed eye and wrong-preview negatives.

## Future controlled player check

A separately authorized runner would use the staged `Project` as `-projectPath` and Unity 2019.4.31f1 with `-batchmode -quit -force-d3d11 -executeMethod BuildPanelNavigation.Build`. Launch the resulting `PanelNavigation.exe` once with `-force-d3d11 -panelEvidence <fresh absolute evidence directory>`. Keep editor and player logs outside that directory. Require zero exits and replay with `python -B diagnostics/UnityPanelNavigation/verify.py <evidence directory>`. Keep the source hash manifest, trace, both RGB eyes at every step, teardown receipt and logs. These commands require graphical execution and are outside the offline implementation checks.
