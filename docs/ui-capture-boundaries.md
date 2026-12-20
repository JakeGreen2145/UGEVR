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

The cooperative control adds `Ugevr.CooperativeImguiCapture` for a
host-owned routine that can draw directly to an explicit `RenderTexture`.
It does not call the desktop `OnGUI` handler. The host calls it between
camera renders with a created private target, passes its ordinary target
for alias rejection, and selects the private pass explicitly. Calling
`Render(false, ordinaryTarget)` skips the draw and the clear.

The scope clears the private target to transparent black, invokes the
routine once, and restores the active target, sRGB write flag, culling
flag, and GL matrix stack even when the clear or routine throws. It refuses
an active camera, a shared target, reentry, and off-thread calls. A routine
that replaces the active target invalidates the sample. This is cooperative
ownership. The host must draw only to the supplied target and keep any
additional GL operations balanced. A failure means the target should not
be used for that sample.

The managed-only fixture can emit a synthetic capture for independent
replay. Use a fresh output directory outside the checkout.

```powershell
dotnet run --project tests/ManagedBoundary -c Release -- --cooperative-imgui X:/private/new-imgui-control
python -B -m diagnostics.replay_cooperative_imgui_evidence X:/private/new-imgui-control
```

Replay checks exactly one authored blue rectangle on a transparent
background, exact equality of the two ordinary control frames, and the
trace from the restoration assertions. Synthetic negatives cover missing
or leaked pixels and missing failure-restoration evidence. Separately, the
reader's `--retained` mode checks the 16 existing #580 eye images and route
trace for desktop repaint exclusion. That result comes from the controlled
player. The private capture's pixels are managed stand-ins. No stock
offscreen `OnGUI` repaint, arbitrary game IMGUI extraction, or headset
composition has been qualified.


## Cooperative HUD frame recovery

A host can wrap the private draw in `Ugevr.CooperativeHudFrames` with two
matching, already-created private textures and one owned draw routine.
Call `Render` on the Unity thread for every observed pass, passing a stable
reference token for the current host source and its live ordinary target.
`Current` returns the last complete private texture for that exact pair.
Use it synchronously before the next update. The frame holder does not
allocate or dispose the textures.

While replacing the current frame, the host draws only into the other
buffer. A same-route draw failure leaves the preceding complete image
visible and the failed buffer stays private. A successful replacement
promotes the new buffer. A source switch, ordinary-target switch, observed
target loss, or `Reset` revokes the old frame. Call `Reset` explicitly on
focus loss, teardown, or before recreating targets. An ordinary pass can
revoke a frame but cannot draw or rearm it.

The managed recovery fixture can emit a disposable three-frame sequence
and ordinary before/after evidence. For example:

```powershell
dotnet run --project tests/ManagedBoundary -c Release -- --cooperative-hud-recovery X:/private/new-hud-recovery
python -B -m diagnostics.replay_cooperative_imgui_evidence --recovery X:/private/new-hud-recovery
```

Replay requires an unchanged complete front image after an interrupted
back-buffer draw, a distinct complete replacement, exact ordinary pixels,
and the revocation trace. This is managed synthetic evidence. GPU buffer
contents, Unity player appearance, and compositor delivery remain outside
the test.


## Confirm input for the presented HUD frame

A cooperative host can obtain `CurrentPresentation(source, ordinaryTarget)`
and draw its `Texture`. Pass that same receipt to
`CooperativeHudConfirm.Sample` with the active source, ordinary target,
focus state and synthetic confirm level. Only a new edge after a valid
neutral sample returns true. The host owns the resulting action. The
interface does not poll keys, send gameplay input, or emulate a pointer.
A host can opt into Cancel with `SampleAction` by supplying both button levels
on every sample. A chord consumes the armed edge without an action. The host
must observe both buttons released before Confirm or Cancel can fire again.
Hosts that buffer input can opt into ordered input at construction and call
`SampleOrderedAction` with a positive, increasing sequence for the gate's
lifetime. Duplicate, older, and unsequenced samples cannot change the route,
disarm the gate, or supply neutral. Start a new gate with a new feed.

Hosts can also opt into release activation. A press after neutral captures
one action, and a valid release on the same route delivers it. A fresh
receipt from the same route can continue the gesture. A chord, button swap,
focus loss, stale receipt, or route retirement cancels it. Press activation
remains the default. When ordered input and release activation are both
enabled, number successive samples consecutively. A gap discards any
pending press and prior neutral. A valid neutral sample at or after the
gap can rearm, but cannot deliver the discarded action.

A failed replacement keeps the same receipt for the still-visible frame
while its resources remain valid. If a presentation read observes resource
loss during a draw, both the old receipt and that draw are invalidated.
Restoring the resource inside the callback still requires a fresh draw.
A complete replacement gets its own receipt even when it reuses a texture.
Submitting an outdated receipt, losing focus, or sampling during a capture
disarms confirm. A source change, ordinary-target change, reset, or observed
loss creates a new route and requires neutral before another action. Regular
frame refreshes on the same route can carry one armed edge forward when the
host always supplies the current receipt. An input sample that observes a
different source or ordinary target retires the previous output even between
draws. Returning to the prior route requires a fresh draw and neutral sample.
Managed controls exercise source-only and target-only changes.

When a host removes the HUD from composition without changing its source or
target, call `RetirePresentation` between draws with the withdrawn receipt.
A delayed retirement for an older frame has no effect, even if it reused
the same texture. Exact retirement requires a successful fresh draw and a
neutral input sample before another action.

The managed private-target control records the exact accept/refuse trace
and the existing frame recovery sequence. Replay requires both.

```powershell
dotnet run --project tests/ManagedBoundary -c Release -- --cooperative-hud-input X:/private/new-hud-input
python -B -m diagnostics.replay_cooperative_imgui_evidence --presented-input X:/private/new-hud-input
```

This proves the cooperative synthetic confirm gate against managed buffers.
It does not establish gameplay routing, native IMGUI pixels, or compositor
delivery.
