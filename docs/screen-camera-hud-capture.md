# Cooperative screen-camera HUD capture

A Built-in Unity host can explicitly render an authored Screen Space -
Camera Canvas to a private render texture with
`Ugevr.ScreenCameraHudCapture`. This is a cooperative API for a host that owns
the camera, Canvas hierarchy and target. The injector does not discover or
switch live game HUDs to this route. Existing screen-overlay capture is
unchanged.

Configure an active root Canvas with a dedicated disabled camera on the same
display and in the same loaded scene. Set `hudCamera.stereoTargetEye` to
`StereoTargetEyeMask.None` before capture. Give the Canvas hierarchy a private
user layer (8–31). Configure the camera to render only that layer, clear to
transparent black, cover its full viewport and keep a created private target
assigned. Use a target format with alpha if the host intends to composite
transparent pixels. Arrange the camera pose, projection and Canvas layout
before calling the adapter.

```csharp
var capture = new Ugevr.ScreenCameraHudCapture(hudCamera, hudCanvas, hudTexture, hudLayer);
// Invoke on the Unity thread between renders.
capture.Capture();
```

The adapter renders once on the owning thread and restores the caller's
active render target and GL flags. It refuses nested Canvas boundaries,
world renderers, another loaded object on the HUD layer, another Canvas
bound to its camera, another camera sharing its target, and reentrant or
off-thread calls. After rendering, it rechecks mono targeting and ownership,
then compares the hierarchy, camera projection and view, Canvas plane, and
display. If
anything fails, discard the target contents for that sample. The adapter
does not reverse changes a host callback makes to camera or Canvas state.

`dotnet run --project tests/ManagedBoundary -c Release -- --screen-camera-hud`
exercises routing, rejection, restoration and failure handling using managed
stand-ins. It does not render pixels. A separate Unity player check must
establish target pixels and alpha with ordinary scene markers excluded. The
adapter does not submit headset frames or extract world-space or IMGUI
content.
