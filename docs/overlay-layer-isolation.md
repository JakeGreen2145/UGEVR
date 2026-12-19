# Explicit after-effects UI isolation layer

The experimental `UI.OverlayAfterImageEffects` path isolates selected screen overlay UI into a layer for its separate UI render. `UI.OverlayIsolationLayer=-1` retains the existing default, which requires an unused unnamed layer in indices 8 through 31. A failure to find one does not prove every layer is occupied.

An explicitly selected value from 8 through 31 may borrow an unused named layer. The loaded-scene occupancy check includes inactive GameObjects and excludes invalid or unloaded asset scenes. An occupied layer is always rejected, including when the occupied object belongs to the selected UI. The injector never renames a layer or edits project assets. This setting takes effect on the next launch.

When selection fails and `Diagnostics.CaptureImages=true`, a controller session can receive `UnityVR-evidence/ui-layer-selection-failure-1.yaml`, up to four numbered files per run. Each private result contains run/PID identity, the requested layer, scan completeness, used mask and exactly 32 layer names and occupancy counts. Layer names are bounded to 128 characters; the reason is bounded to 512, with control characters normalized. It contains no scene object names. An incomplete scan cannot establish that a zero-count layer is unused. No numeric candidate is automatically selected from the diagnostic.

Selection and every exclusivity query inspect at most 100,000 objects by default. `UI.OverlaySceneScanLimit` accepts bounds between 100,000 and 1,000,000. Borrowed objects remain bounded to 8,192. Before and after rendering, the injector checks for unowned loaded-scene objects on the isolated layer, including objects with no renderer. It also checks during layer restoration and after the final desktop rebuild. Any intrusion fails the pass or records a restoration conflict before submission. Restoration returns owned layers to their saved values, preserves newer game-owned changes and leaves unowned objects untouched.

This is an explicit fidelity fallback. Its game-specific rendering, callback effects and performance still need validation on the physical gameplay gate.

## Experimental depth slice

To try the faster path, set the following keys under `[UI]` in the test copy's injector configuration. Keep `PanelClipping = none`. The default for `DepthSlice` is false.

```ini
[UI]
CaptureOverlayCanvases = true
OverlayAfterImageEffects = true
DepthSlice = true
OverlayPanelWidthMeters = 3.6
OverlayPlaneDistanceMeters = 2
```

The separate UI camera uses the original layers of the selected canvases and their renderers. No layer is leased and the game camera retains its original mask. The injector translates the UI rig four panel distances behind the tracked head and scales the panel, eye offsets and distance by one eighth. This preserves the projected stereo coordinates. For parallel eyes the UI camera clips at 99% and 101% of the resulting eye-to-panel depth. A 2 m panel distance with zero axial eye offset gives a 5 mm slice. For canted eyes, the depth row of the UI projection clips around the same head-relative plane. The shallowest corner sets the slope so the slice stays within the parallel depth margin. Corners with less than 0.25 head-forward displacement per unit of eye-forward depth are refused. The injector also skips writing unchanged rectangles after exact component checks and checks every surviving rectangle after the desktop rebuild.

This mode trades layer exclusivity for speed. Other geometry on those layers that intersects the slice can appear in the UI pass. Deeply offset UI children can be clipped. Moving the rig may affect scripts that depend on world coordinates, and large coordinates can lose precision. Use the layer path when these effects matter. Check `overlayCapture.depthSlice`, both eyes, restoration conflicts and the desktop after a scene transition.

The [simulator runs](simulated-openvr-regression.md) also used `UI.FlushDesktopLayoutBeforeBorrow = true` for Outer Wilds and `UI.CopyPanelOnly = true` for Firewatch. These switches remain independent.

With `CopyPanelOnly` and a canted runtime eye, the injector projects a convex panel and copies whole pixels inside all four edges. It merges adjacent columns with identical limits and reuses the run buffers. The number of texture copies can grow to the eye width. All roots must agree on pixel coverage before and after UI rendering. A folded panel, a corner behind the eye or a changed footprint fails the pass. With `CaptureBeforeUi` and `CaptureUncroppedUi`, the capture stores `panelCopyRegionsBottomLeft` for canted panels and retains `panelCopyXYWHBottomLeft` for ordinary rectangular copies.

With `CopyPanelOnly` and parallel eyes, an edge skew over 0.25 pixels makes the rectangular copy unsafe. On this specific failure the injector unwinds camera and overlay state, checks restoration, skips submission of both eyes and requests a fresh pose on the next cycle. Look for `UI_PANEL_SKEW` in the injector log. A fourth consecutive skew disables rendering. A completed render resets the count. Invalid coordinates, panels behind the camera, mismatched rectangles and restoration failures still fail immediately.

## Overlay placement and opacity

The ordinary Built-in captured screen-overlay route supports explicit
`[UI] OverlayFollow = HeadFollow|Fixed` and `OverlayOpacity = 0–1`.
HeadFollow and 1 are the defaults. Fixed uses the tracked head pose from the
first accepted captured frame for the current camera and render generation.
The game camera anchor and current calibration still map that pose into each
eye's world. A new camera or generation, or a frame without a captured root,
retires the fixed pose.

Opacity multiplies the existing alpha of each borrowed screen-overlay root's
active CanvasGroup. Nondefault opacity requires exactly one active group at
each root and refuses descendant groups that bypass inherited opacity. The
adapter never adds a group or changes interactable or raycast settings.
The offline suite also exercises two roots with different authored alpha,
including failure after the first write and preservation of a newer
callback-owned value during cleanup.
Both eyes use the same multiplication, then the scope restores the original
alpha. A foreign edit to the borrowed value is preserved and prevents
submission. Separate world-space UI stays outside this borrow.

These overrides require regular Built-in overlay capture. Depth slices,
panel-only copies and panel clipping are outside this settings route. Run
`dotnet run --project tests/ManagedBoundary -c Release -- --overlay-presentation`
for authored motion, opacity, refusal, and restoration checks with managed
stand-ins. The [controlled overlay presentation fixture](../diagnostics/UnityPanelNavigation/Validation.md#overlay-extraction-and-presentation-extension)
has separate paired-pixel controls for the captured HUD, ordinary
screen-camera and world-space UI, and exclusion of a desktop IMGUI repaint.
The retained Unity 2019.4.31f1 D3D11 run at `a92f73b` passed all 89 RGB24
image checks. Its 16 overlay presentation images include fixed and following
positions, half-alpha blending, and zero-opacity equality in both eyes.
Camera and world UI stayed unchanged against matching ordinary renders.
Screen-camera, world-space and IMGUI extraction remain outside this
screen-overlay adapter. The result also leaves a separate HUD texture,
in-game compatibility and native compositor delivery unverified.
