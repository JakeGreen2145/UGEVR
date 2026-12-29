# Explicit after-effects UI isolation layer

The experimental `UI.OverlayAfterImageEffects` path isolates selected screen overlay UI into a layer for its separate UI render. `UI.OverlayIsolationLayer=-1` retains the existing default, which requires an unused unnamed layer in indices 8 through 31. A failure to find one does not prove every layer is occupied.

An explicitly selected value from 8 through 31 may borrow an unused named layer. The loaded-scene occupancy check includes inactive GameObjects and excludes invalid or unloaded asset scenes. An occupied layer is always rejected, including when the occupied object belongs to the selected UI. The injector never renames a layer or edits project assets. This setting takes effect on the next launch.

When selection fails and `Diagnostics.CaptureImages=true`, a controller session can receive `UnityVR-evidence/ui-layer-selection-failure-1.yaml`, up to four numbered files per run. Each private result contains run/PID identity, the requested layer, scan completeness, used mask and exactly 32 layer names and occupancy counts. Layer names are bounded to 128 characters; the reason is bounded to 512, with control characters normalized. It contains no scene object names. An incomplete scan cannot establish that a zero-count layer is unused. No numeric candidate is automatically selected from the diagnostic.

Selection and every exclusivity query inspect at most 100,000 objects by default. `UI.OverlaySceneScanLimit` accepts bounds between 100,000 and 1,000,000. Borrowed objects remain bounded to 8,192. Before and after rendering, the injector checks for unowned loaded-scene objects on the isolated layer, including objects with no renderer. It also checks during layer restoration and after the final desktop rebuild. Any intrusion fails the pass or records a restoration conflict before submission. Restoration returns owned layers to their saved values, preserves newer game-owned changes and leaves unowned objects untouched.

This is an explicit fidelity fallback. Its game-specific rendering, callback effects and performance still need validation on the physical gameplay gate.

## Cropped screen UI composition

Set `UI.CaptureScreenCameraCanvases = true` for the Built-in Mono OpenVR or
OpenXR route. This enables an isolated after-effects pass with texture copies.
Use the ordinary overlay path without a depth slice or the experimental
CanvasRenderer clipping mode. On OpenVR, this setting enables overlay capture
and after-effects rendering together.

The pass borrows active root uGUI canvases on the rendered display, including
overlay canvases, canvases with a live desktop camera, and supported independent
screen-space roots nested inside them. CanvasRenderer content includes TMPro.
Both eyes share the desktop layout and panel placement. A screen-camera canvas
keeps its desktop aspect and its position within the camera's normalized
viewport. Copies cover whole visible pixels inside the projected panels. Solid
strips outside the panels are excluded by position. Dimming and text drawn
inside the panels are preserved.

The adapter also detects orthographic NGUI overlays by a live `UICamera` and
an ancestor `UIRoot` from the same assembly and namespace. Automatic admission
requires an on-display camera rendered at or after the scene camera, a valid
viewport, depth-only or no clear, and a single dedicated layer outside the
scene camera's mask. The private stereo camera draws those layers in desktop
depth order before the uGUI pass. Each draw starts from the eye's existing
color and copies back only the projected desktop viewport. The adapter leaves
the desktop cameras and their attached scripts in control of desktop rendering.
Custom stacks with shared layers or color clears require separate integration.

The camera inventory is refreshed for every pair. A detected change to an
admitted route during a draw discards the pair after cleanup. Camera discovery
reuses its storage. The uGUI inventory and layer exclusivity checks still use
Unity queries that allocate managed arrays. These paths have managed fixture
coverage. Firewatch and Outer Wilds readability still need live verification.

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

`UI.FlushDesktopLayoutBeforeBorrow` and `UI.CopyPanelOnly` can be set independently.

With `CopyPanelOnly` and a canted runtime eye, the injector projects a convex panel and copies whole pixels inside all four edges. It merges adjacent columns with identical limits and reuses the run buffers. The number of texture copies can grow to the eye width. All roots must agree on pixel coverage before and after UI rendering. A folded panel, a corner behind the eye or a changed footprint fails the pass. With `CaptureBeforeUi` and `CaptureUncroppedUi`, the capture stores `panelCopyRegionsBottomLeft` for canted panels and retains `panelCopyXYWHBottomLeft` for ordinary rectangular copies.

With `CopyPanelOnly` and parallel eyes, an edge skew over 0.25 pixels makes the rectangular copy unsafe. On this specific failure the injector unwinds camera and overlay state, checks restoration, skips submission of both eyes and requests a fresh pose on the next cycle. Look for `UI_PANEL_SKEW` in the injector log. A fourth consecutive skew disables rendering. A completed render resets the count. Invalid coordinates, panels behind the camera, mismatched rectangles and restoration failures still fail immediately.

## Overlay placement and opacity

Mono captured screen overlays default to `[UI] OverlayFollow = Fixed` and
`OverlayOpacity = 1`. Existing configurations that specify `HeadFollow`
keep that behavior. Change the setting to `Fixed` to anchor a menu. Fixed uses the tracked head pose from the
first accepted captured frame for the current camera and render generation.
The game camera anchor and current calibration still map that pose into each
eye's world. A new camera or generation, or a frame without a captured root,
retires the fixed pose.

On Mono OpenVR with the Universal Render Pipeline, fixed menus from the
slice presets share the game camera when it renders all selected layers.
This keeps a second Base camera from clearing the scene. Scene effects
and depth testing can affect the menu. Camera stacks, separate screen
camera capture and before-UI diagnostics retain the separate pass.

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

For a fixed panel, OpenVR uses the isolated UI camera in place of depth
slicing and panel-only copies. This lets you turn away from the panel.
Explicit fullscreen fade, panel clipping and uncropped diagnostic capture
keep their original placement constraints. Opacity overrides require
regular Built-in overlay capture. In portal mode the desktop canvas plane
fits inside the portal at the window distance regardless of follow mode.
Run
`dotnet run --project tests/ManagedBoundary -c Release -- --overlay-presentation`
for authored motion, opacity, refusal, and restoration checks with managed
stand-ins. Screen-camera, world-space and IMGUI extraction remain outside
this screen-overlay adapter.
