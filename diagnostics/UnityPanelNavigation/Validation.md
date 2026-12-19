# I44 controlled panel navigation player fixture

The private Unity 2019.4.31f1 Built-in Mono scene feeds authored navigation samples directly to the production `RecenterPanel` and renders with `RecenterPanelStereo`, the production texture and production eye projection. The fixture uses independent RGB24 D3D11 targets and managed stereo calibration with parallel eyes, asymmetric horizontal frusta and a 64 mm baseline. The built-in VR module supplies the `XRSettings` API for the runtime refusal check, and the built-in UI module supplies the Canvas APIs for display transitions. The editor disables legacy VR in the private project, and the fixture imports no XR loader, game, injector bootstrap or native VR binding.

The trace covers a held direction at open, neutral rearm, directional focus, staged preview, Back rollback, source-token loss, held Submit on reopen, Apply and focus from the committed choice. An independent replay expects exact trace rows and compares both eyes for panel geometry, four button states, unchanged background outside the panel and byte-identical hidden frames. The scenario compares caller GL state across each draw and checks texture retirement after the deferred destruction frame.

The original model trace owns its preview and committed placement records. A separate owned route calls the production injector panel partial with an authored action feed, real Unity camera selection and a private `InjectorSession`. It keeps an independent gameplay sink that receives only the menu-filtered shared button levels. An unreserved stick click reaches the sink both before and during menu activation, while the reserved keyboard button produces no gameplay edge. Direction, Submit and Back remain on the dedicated panel feed. The owned trace checks held input, preview, ownership loss, neutral rearm, explicit Apply and a reopen from the committed default. Replay also checks the persisted placement heartbeat and both eyes at preview, loss, Apply and reopen.

The fixture supplies eligibility and optics locally and starts no game or runtime. Its gameplay proof is scoped to the cooperative shared-button sink. It does not cover OS input, physical input, game routing, desktop commands, compositor submission or canted eyes.

## HUD and flat display case

The first `panel-navigation-379f978` attempt stopped after its first stereo
pair and before replay. Its player log reported a changed snapshot for the
display-1 canvas without identifying the field. The original run does not
establish whether Unity layout or a capture operation caused the change.

`panel-navigation-a26eb80-r3` passed at `a26eb80`. The first unborrowed
warmup logged two changes on the inactive display-1 overlay: `position`
`(2560, 720, 0)` ? `(1920, 1080, 0)` and `sizeDelta` `(5120, 1440)` ?
`(3840, 2160)`. The original camera snapshot matched. A second unborrowed
pass preserved that settled canvas baseline. The deliberate `sortingOrder`
write triggered the unrelated-HUD snapshot refusal, and restoring the value
passed before capture began. Every measured pass kept the same settled
canvas baseline and original camera snapshot. These observations came from the successor. The original refusal did not
report either field.

Stage, editor, player, and independent replay exited zero. Replay checked
73 RGB24 images (60 panel and 13 display-transition images), authored traces,
and teardown. Cleanup verified zero owned processes before lease release.

A separate case keeps the original panel traces. A desktop camera sees a cyan
world-space canvas, a green captured screen overlay, and a yellow screen
overlay assigned to a different display. The case drives the production
`DisplayTransitions`, `FlatDisplayCapture`, and `FlatDisplayStereo`.

The replay checks that hiding the captured HUD removes green while preserving
the complete cyan mask and pixels outside the green HUD footprint. Yellow
must never enter the eyes. The fixture checks unrelated canvas state and
borrow selection. Display 1 was inactive, so the result does not establish
rendering on a second display. Authored head motion moves the stereo scene
while the flat projection stays unchanged, and returned stereo matches
its initial images byte for byte. It checks the flat markers in each eye
against the mono capture and independently projected quad.

The fixture also checks unsupported-mode refusal, an ancestor HUD refusal
before borrowing, and a camera move from a render callback that forces
restoration verification to refuse the capture. It checks original camera
and canvas snapshots, restored graphics state and deferred cleanup. This
controlled case exercises the GL and Unity camera/UI paths. It does not call
the injector's native submission or measure compositor cadence.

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

Staging copies the complete compile inventory from a clean checkout and records the revision and source hashes. It does not invoke Unity. The offline check requires the same built-in UI and VR modules in the staged manifest and reference compile. The Python tests use authored pixels and include hidden-frame mutation, crossed eye, wrong preview, HUD or world marker loss, and unrestored stereo negatives.

The original `panel-navigation-3922e87` attempt failed before the fixture compiled because the validator launched a different editor command. Its successor `panel-navigation-3922e87-r1` used the correct command and failed with CS1069 because the staged manifest omitted the built-in VR module. Neither attempt reached the panel player or yielded paired pixels.

## Controlled player procedure

A separately authorized runner uses the staged `Project` as `-projectPath` and Unity 2019.4.31f1 with `-batchmode -quit -force-d3d11 -executeMethod BuildPanelNavigation.Build`. Launch the resulting `PanelNavigation.exe` once with `-force-d3d11 -panelEvidence <fresh absolute evidence directory>`. Keep editor and player logs outside that directory. Require zero exits and replay with `python -B diagnostics/UnityPanelNavigation/verify.py <evidence directory>`. Keep the source hash manifest, trace, both RGB eyes at every step, teardown receipt and logs. These commands require graphical execution and are outside the offline implementation checks.
