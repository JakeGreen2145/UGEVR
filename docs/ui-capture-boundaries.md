# World-space Canvas and desktop IMGUI capture boundaries

The screen-overlay adapter leaves independent world-space Canvases in the
scene. The [controlled panel baseline](../diagnostics/UnityPanelNavigation/Validation.md#overlay-extraction-and-presentation-extension)
checks unchanged ordinary world UI and desktop IMGUI repaint exclusion. That
result does not qualify either route for extraction.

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
