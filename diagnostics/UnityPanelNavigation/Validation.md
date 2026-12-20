# I44 controlled panel navigation player fixture

The private Unity 2019.4.31f1 Built-in Mono scene feeds authored navigation samples directly to the production `RecenterPanel` and renders with `RecenterPanelStereo`, the production texture and production eye projection. The fixture uses independent RGB24 D3D11 targets and managed stereo calibration with parallel eyes, asymmetric horizontal frusta and a 64 mm baseline. The built-in VR module supplies the `XRSettings` API for the runtime refusal check, and the built-in UI module supplies the Canvas APIs for display transitions. The built-in IMGUI module supplies the desktop repaint control. The editor disables legacy VR in the private project, and the fixture imports no XR loader, game, injector bootstrap or native VR binding.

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

## Overlay extraction and presentation extension

The extension retains the original traces and images and adds eight RGB24
pairs. Two ordinary camera renders establish per-pose baselines with no
green screen-overlay marker. The captured pairs use the production
screen-overlay borrow, placement state and opacity lease. A 30 cm lateral
head translation shifts the fixed 1.5 m panel by 80 pixels in each eye.
The head-follow panel stays at its original per-eye coordinates. Replay
checks each eye against the authored frusta, tests an opaque and half-alpha
green interior over black, and requires zero opacity to reproduce the
ordinary eye image byte for byte.

The magenta screen-camera Canvas and cyan world-space Canvas are positive
controls for ordinary rendering. Replay expects their full masks to match
the corresponding unborrowed eye and compares all pixels outside the
captured HUD footprint. The fixture observes an actual desktop IMGUI
repaint with a blue marker and expects no such repaint during the new manual
eye renders or blue marker in those captures. That tests exclusion of this
desktop IMGUI route. It does not demonstrate a general IMGUI extraction
adapter, screen-camera or world-canvas extraction, UI-only textures, or
native game compositor submission. The supported path exercised here borrows
a screen-overlay Canvas into the eye scene. Camera and world Canvas pixels
come from ordinary rendering.

The paired-pixel assertions have synthetic replay controls. The retained
`panel-navigation-a92f73b` attempt passed at `a92f73b` in the private Unity
2019.4.31f1 Built-in Mono D3D11 player. Stage, editor, player and independent
replay each exited zero. Replay verified 89 RGB24 images (60 panel, 13 flat
display, and 16 HUD presentation), including fixed and following positions
in both eyes, half-opacity blending, and zero-opacity equality with the
ordinary eye. The camera and world UI masks and the pixels outside the
captured HUD footprint matched their per-pose baselines. The route trace
confirmed the desktop IMGUI repaint was excluded from the manual eye draws
and the captured Canvas alpha and state were restored. Cleanup verified zero
owned processes before lease release. The earlier 73-image result remains
bound to its original fixture revision.

## Dedicated screen-camera capture extension

This case calls the [cooperative screen-camera capture API](../../docs/screen-camera-hud-capture.md)
from #596 with an explicitly disabled mono camera, a private layer and an
RGBA render target. A red marker belongs to its authored screen-camera Canvas.
The two captured textures must show the opaque and half-alpha interiors over
transparent black, with the entire region outside the authored footprint
transparent. The separate ordinary eye pairs must contain the magenta
screen-camera and cyan world controls, exclude the red marker, and match
before and after capture.

The fixture expects exactly two private camera renders. It verifies that
an inactive foreign object on the private layer and stereo targeting are
both refused before another render. It checks the authored camera/Canvas
binding and restored alpha and uses the existing deferred teardown check.
Replay requires the six new image files (two RGBA targets and four ordinary
RGB24 eyes) and the exact refusal/restoration trace. Synthetic replay controls
reject wrong alpha, missing HUD content, and leakage between the ordinary
scene and isolated target.

This is a host-owned screen-camera capture. It does not extract an arbitrary
game Canvas, submit the target to a headset, or extract world-space or IMGUI
content. Actual pixels and alpha await a separately authorized Unity run.
The retained #580 result remains bound to its original fixture revision.

The original `panel-navigation-12d6d76` player exited zero, and independent
replay refused its `UI/Default` half-alpha image. The 4,096 opaque marker
pixels were RGBA `(255,0,0,255)`. The 4,096 half-alpha marker pixels were
`(128,0,0,64)`. Both captures had 45,056 transparent black pixels outside
the marker. This is consistent with applying the same source-alpha factor
to the color and alpha channels over a transparent clear: for source
coverage 0.5, red becomes 0.5 and destination alpha becomes 0.25. The raw
bytes do not identify the original shader pass declaration.

The successor uses an [authored coverage shader](ScreenCameraCoverage.shader)
only for the private capture marker. It uses straight source RGB with
source-alpha color factors and separate coverage factors `One` and
`OneMinusSrcAlpha` for the alpha channel. At 0.5 coverage over transparent
black, both stored premultiplied red and stored alpha should be near 128.
Replay still refuses alpha 64, missing coverage, wrong color and leaked
scene pixels. This is a fixture material contract. An arbitrary game
material can produce a different output alpha. The successor shader's
actual Unity output needs separate qualification.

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

Staging copies the complete compile inventory and the authored coverage shader from a clean checkout and records the revision and source hashes. It does not invoke Unity. The offline check requires the same built-in IMGUI, UI and VR modules in the staged manifest and reference compile. The Python tests use authored pixels and include hidden-frame mutation, crossed eye, wrong preview, HUD or world marker loss, and unrestored stereo negatives.

The original `panel-navigation-3922e87` attempt failed before the fixture compiled because the validator launched a different editor command. Its successor `panel-navigation-3922e87-r1` used the correct command and failed with CS1069 because the staged manifest omitted the built-in VR module. Neither attempt reached the panel player or yielded paired pixels.

## Controlled player procedure

A separately authorized runner uses the staged `Project` as `-projectPath` and Unity 2019.4.31f1 with `-batchmode -quit -force-d3d11 -executeMethod BuildPanelNavigation.Build`. Launch the resulting `PanelNavigation.exe` once with `-force-d3d11 -panelEvidence <fresh absolute evidence directory>`. Keep editor and player logs outside that directory. Require zero exits and replay with `python -B diagnostics/UnityPanelNavigation/verify.py <evidence directory>`. Keep the source hash manifest, trace, both RGB eyes at every step, teardown receipt and logs. These commands require graphical execution and are outside the offline implementation checks.

### Separate cooperative IMGUI case

Use the same finite BuildPanelNavigation.Build and private Gamma Built-in
Mono D3D11 player, with the additional player argument -cooperativeImgui
and the existing fresh absolute -panelEvidence directory. Replay using
`python -B diagnostics/UnityPanelNavigation/verify.py --cooperative-imgui <evidence>`.
The standard panel run and its evidence inventory are unchanged.

The case waits for the real OnGUI repaint counter, then draws between
camera renders with CooperativeImguiCapture. The independent ordinary
blue render-target canary checks ordinary-pass exclusion and the restored
projection. Private RGBA must contain only the opaque green rectangle
over transparent clear. An exception after a partial red draw tests scope
restoration, and the next green frame must contain no red residue. The
failed private buffer is never saved. Replay requires both clean private
frames, four unchanged ordinary buffers, the ordered repaint/fault/state
receipt and deferred Unity object destruction.

The desktop repaint is evidenced by the real OnGUI callback count. The
blue canary is independently authored within the fixture. Neither is a
capture of the desktop framebuffer. Stock OnGUI extraction, compositor
presentation and generic IMGUI input remain outside this case.
