# Recenter panel texture (#49)

Create one `RecenterPanelTexture` per Unity-thread owner. While the model
is visible, call `Render(panel.Hover, panel.Pressed)` on that thread.
The returned Texture2D is borrowed. Do not destroy it, change its pixels
or retain it beyond the owner's lifetime. Hide the drawing surface when
the model closes and call Dispose on the Unity thread at teardown,
including after a drawing exception. Dispose schedules Unity destruction
once. It is safe to dispose an unused instance.

The texture uses opaque RGBA32, clamp sampling, bilinear filtering and no
mip chain. Its upper-left pixel corresponds to the model's (0,0). Place
v=1 at the top and u=0 at the left of the viewer-facing surface. The
inactive border and central gap use the backing color. A thicker mint
outline and brighter fill mark hover. An amber fill, dark label and
four-pixel downward shift mark the matching pressed action. An orphaned
press is ignored. The bitmap letters and icons need no font, canvas,
scene traversal or input handling.

One CPU array and one texture are reused. The cache is committed only
after Apply succeeds. Repeated visible states skip the upload. Unity
may defer release until the end of the frame.

Run `dotnet run --project tests/RecenterPanelTexture -c Release`.
The stand-in checks the production renderer against the actual model's
AtPixel over the entire 600 by 200 surface, decodes both labels in
top-left order, checks that only the selected region changes, and tests
upload reuse, failure and disposal. A synthetic ray sweep drives the model
and renderer together at both button edges. It checks opening while held,
dragging across the gap, cancelling on tracking loss and a neutral reopen. PoseCommands is a stub since this
fixture consumes only the model layout. Session checks separately
exercise pointing and release. These tests exclude GPU sampling, quad
placement, in-headset legibility and activation.
