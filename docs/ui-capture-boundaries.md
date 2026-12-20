# World-space Canvas and desktop IMGUI capture boundaries

The screen-overlay adapter leaves independent world-space Canvases in the
scene. The [controlled panel baseline](../diagnostics/UnityPanelNavigation/Validation.md#overlay-extraction-and-presentation-extension)
checks unchanged ordinary world UI and desktop IMGUI repaint exclusion. That
result does not qualify either route for extraction.

## Retained ordinary world-space rendering

The read-only [world Canvas replay](../diagnostics/replay_world_canvas_evidence.py)
checked all 16 retained HUD-presentation eye images from the #580 Unity
2019.4.31f1 D3D11 player at `a92f73b`. Its independent projection uses the
authored 2.1 m marker distance, 0.4 m square, asymmetric frusta, 64 mm eye
separation and 30 cm lateral head translation. Coordinates are half-open
pixel bounds in bottom-left image space.

| Eye | Opening bounds | Translated bounds |
| --- | --- | --- |
| Left | (201, 255) to (276, 311) | (143, 255) to (219, 311) |
| Right | (28, 255) to (104, 311) | (0, 255) to (47, 311) |

The translated right-eye marker clips at the left viewport boundary.
Each opaque cyan rectangle is solid and identical to its same-pose ordinary
mask across the fixed, follow, half-alpha and zero-alpha cases. The zero-alpha
frames match their ordinary images byte for byte.

Run `python -B diagnostics/replay_world_canvas_evidence.py <hud-presentation-directory>`
against the retained `display-transitions/hud-presentation` directory.
The report lists each frame's bounds, cyan pixel count and SHA-256. Synthetic
controls reject swapped eyes, a head-locked marker, a same-bounds hole,
mask drift, zero-opacity scene changes, and missing evidence. The retained
replay left all 17 input files unchanged. This proof covers ordinary world
Canvas rendering in the controlled scene. Private-target world-space
extraction still requires separate pixel evidence.

## Owned world-space Canvas control

`dotnet run --project tests/ManagedBoundary -c Release -- --world-canvas-isolation`
uses the existing isolation lease and separate camera pass with an authored
world-space root and its one renderer. An unrelated Canvas and a scene
marker share the original layers. The controlled render sees only the
owned pair on the temporary layer. It preserves the root's world-space mode,
camera binding, position, rotation, and scale. Cleanup releases the borrowed
camera target and restores the two owned layers. A late inactive foreign
occupant invalidates the sample without moving that object. A simulated
render exception also unwinds both scopes. This is managed routing and
restoration evidence. It has no native pixel result.

For a future separately authorized player fixture, use one explicitly owned
root and dedicated texture camera. Author a green HUD patch, a magenta
non-UI renderer on an original layer, and a cyan neighboring Canvas. The
private transparent target must contain the projected green patch and
no magenta or cyan pixels. The ordinary eyes before and after must match
byte for byte and contain all three authored ordinary markers. Pin the
root, renderer, view, target and layer before drawing. Treat a foreign
layer occupant as a refusal and discard the capture if its state changes
during the draw. Preserve original layers, transforms, Canvas bindings, and
camera and graphics state. A different pose must move the world marker in
the ordinary view instead of converting it to a head-follow overlay.

## Desktop IMGUI control

`OnGUI` repaint callbacks are outside the Canvas hierarchy and are not
selected by a camera layer. A desktop repaint plus an absent marker in the
private eye textures demonstrates exclusion only. Capturing the whole
desktop or replaying arbitrary game callbacks would include content outside
the owned HUD and can run unrelated code.

A bounded candidate is a cooperative host that owns an explicitly named
draw routine and can draw its authored controls to a private target without
re-entering the desktop callback. An independent target oracle would
require the owned marker, a transparent outside region, and absence of an
unrelated desktop repaint marker. The ordinary framebuffer and caller
graphics state must match before and after. No generic IMGUI adapter or
offscreen repaint contract is established by the current fixture.
