# Synthetic uGUI pointer for a selected game canvas

This #49 adapter is a source opt-in for a controlled Unity 2019.4 Mono host.
It has no registration hook. The injector, headset panel and platform input
modules do not load it. The host supplies all levels and coordinates. No
mouse, keyboard, controller, cursor or VR API is used to produce samples.

## Contract

Compile the [pointer adapter](../adapters/UguiPointer) and geometry
sources listed in the [test project](../tests/UguiPointer/UguiPointer.csproj)
against Unity and uGUI, or reference their public types.
Construct one `SyntheticUguiPointer` on the Unity main thread
with the current EventSystem and the chosen root canvas GraphicRaycaster.
Use an active Screen Space Camera canvas on display zero with its original
camera restored and no target texture. The selected canvas must own this
interaction surface. Other canvases are never searched for hits. The host
must reserve this synthetic channel and avoid simultaneously feeding the
same action through a game module.

For each capture supply a `PanelHitMap` with the full projected corners
in bottom-left, top-left, top-right, bottom-right order, and the eye width
and height. Supply a continuous bottom-left eye coordinate (add 0.5 to
integer pixel indices for centres). The shared PanelPixels rectangle bounds
the visible whole pixels. Normalization uses the **unclipped** rectangle.
The original camera pixelRect supplies the desktop origin and scale. A
capture clipped on the left therefore still hits the corresponding interior
column. The map assumes the entire original viewport was placed on an
axis-aligned panel. Canted, masked multi-canvas and multi-display
routing and cross-canvas drops are outside the pointer slice.

Call `Sample(selected, map, eyePixel, tracked, focused, pressed, scroll)`
after restoration. Pass the current selection each time. Forward a neutral
sample first. On failed capture pass a null map or call `Cancel()` immediately.
The host must signal loss even if no more samples arrive. Dispose on teardown.
Recreate the pointer after replacing the canvas, camera or viewport.
If the host can replace the ray source or capture session while keeping
the same canvas, use the overload with an opaque reference token after
`selected`. Keep the token stable across map updates from that capture;
use a new token for a replacement and null when ownership is revoked.
The first sample with a replacement token cancels the previous capture
and is consumed. The next valid sample starts with zero movement delta.
While the button is held after cancellation, hover can resume but press,
drag and scroll wait for a valid released sample. Hosts using the original
overload must still signal discontinuities via a null map or `Cancel()`.
The pointer rechecks that the captured leaf, press and drag handlers still
belong to the selected canvas across callbacks. Reparenting to another canvas
cancels capture. Only owed up, end-drag and hover exit cleanup can reach
the surviving original handlers after that move. A new neutral sample is
required to rearm. Scroll follows hover while
drag and release stay with the original handlers. A click requires the same
leaf and click handler through the up callback. This conservative rule can
suppress clicks across two children of the same button. Handlers themselves
can change game state or selection. The adapter never selects a replacement
module, disables an existing module or writes EventSystem selection.

### Cylindrical captures

For a host-rendered vertical cylindrical surface, supply a
`CylindricalPanelHitMap` and call `SampleCurved` with the same stable capture
token. Use tracking meters and a rigid pose at the front midpoint. Local
+X is right, +Y is up and +Z is forward from the viewer; the cylinder axis
is one radius behind the midpoint along −Z. The ray's pose supplies the
origin and its local +Z direction in the same tracking space.

The map accepts only rays starting inside the cylinder. It projects the
forward exit's angle and height onto the original camera's pixelRect.
The left and bottom edges are inclusive; the right and top edges are
exclusive. A miss or switching between flat and curved samples cancels
capture and requires neutral input before another press. The host must
match the actual displayed arc, height and pose. Only unwarped, uncropped
content covering the full arc and height is supported, with an arc of at
most 180 degrees. External rays, occlusion, custom UVs and mixed surfaces
are outside the supported route.

Hosts that need uGUI drop targets can construct the pointer with
`allowDrop: true`. A completed drag sends pointer up to the captured press
handler, one drop to the release target's nearest `IDropHandler` within the
selected canvas, then end drag to the captured drag handler. Drop requires
the same hit and handler after pointer up. Cancellation, an invalidated hit,
or replacement of the target during pointer up permits only owed cleanup.
This dispatches uGUI events. The receiving handler decides what any drop
does, and transfers across canvases remain unsupported.

## Optional keyboard or controller navigation

Construct a separate `SyntheticUguiNavigation` with the current EventSystem,
selected screen-camera canvas and initial Selectable. Reserve navigation,
submit and cancel actions for this host while it owns the channel. Existing
modules remain enabled. The adapter acquires selection only when the
EventSystem has no selection and releases only the object it selected.

Provide the selected canvas, tracking and focus state, and absolute
direction, submit and cancel levels to `Sample`. A valid neutral sample
selects the initial control and arms one action. Explicit uGUI navigation
links route movement only to active, interactable Selectables in the same
canvas. Submits reach the selected object's submit handler. A cancel action
reaches its cancel handler and clears owned selection. Mixed actions and
held levels do not repeat. Focus, capture or selection loss cancels ownership
and requires neutral input before reacquisition. Call `Cancel()` if samples
stop and dispose on teardown. Automatic navigation and wrapping remain
outside the navigation adapter. Hosts can opt into release submission
with `submitOnRelease`. Press captures the owned selection and a clean
release dispatches once. Mixed input, focus or selection loss, and
teardown discard the pending submit. The default dispatches on press.

Buffered feeds can opt into `orderedInput` and use `SampleOrdered` with
positive, consecutive sequence numbers. Older, duplicate and unsequenced
samples leave selection and input state alone. A gap cancels pending
input without releasing owned selection. A valid neutral sample can rearm;
a current focus or canvas loss still releases the selection.

## Optional committed text

Use `SyntheticUguiText` for one explicitly owned, writable legacy uGUI
`InputField` on the selected canvas. Reserve committed text for this channel
while it is active. Only standard single-line fields without validation
callbacks are supported. Leave the EventSystem selection empty and the field
outside native edit mode. The adapter never selects or activates the field,
opens a keyboard, reads global keys or changes an input module.

Pass a stable reference token for the current capture. A neutral sample
with no text or backspace arms one append or backspace. Backspace removes
one Unicode scalar from the end; appends respect the field's character
limit and use its normal text-changed notification. Mixed commands, malformed
Unicode, control characters and line breaks are refused. Call `Cancel()`
when samples stop, and dispose on teardown. Focus, tracking, ownership or
field changes require another neutral sample. Completed edits remain in the
field. Caret movement, selection, composition, clipboard, secure fields
and multiline editing are outside this slice.

For a buffered text feed, opt into `orderedInput` and call `SampleOrdered`
with positive, consecutive sequence numbers for the life of the adapter.
Duplicate or older edits and context reports are ignored. A gap drops prior
neutral, so neither append nor backspace can act until a valid neutral
sample. A current focus or owner change still interrupts the channel.
After neutral, `SampleReplacement` can replace all committed text when the
host's expected value matches the field exactly. An empty replacement clears
it. A stale expected value, invalid text, or no-op consumes the edit without
a change notification. Ordered hosts must include the next sequence number.

## Optional ordered pointer input

A buffered host can opt into `orderedInput` and call `SampleOrdered` or
`SampleCurvedOrdered` with a single positive, consecutive sequence across
both surfaces. Older, duplicate and unsequenced samples are ignored. A gap
cancels the owned press or drag and consumes the gap sample, including any
release or scroll. A later neutral sample is required before another press.
Cleanup sends the owed up, end-drag and exit events without click or drop.
Hover dispatch uses the adapter's own path. Event callbacks may inspect the
public hover data, but editing it cannot add a recipient or remove owed exits.
Scroll pins the handler before callbacks and rechecks the authored pointer
position, hit and handler afterward. A changed hit or handler drops the
event, and a stable target receives the original scroll delta.
A new press also pins its down, press and drag recipients before hover.
A changed recipient before down cancels the press. After down, drag
initialization requires the live raycast to still hit the same leaf and
handler. Cancellation still sends the owed up.

## Offline replay

Run the following command from the repository root.

```powershell
dotnet run --project tests/UguiPointer -c Release
```

The .NET checks use the real mapping and dispatch code with chosen raycast
leaves. Verify event delivery separately with the target canvas, raycaster
and actual Unity handlers.
