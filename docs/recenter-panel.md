# Recenter panel placement

[Issue #49](https://github.com/JakeGreen2145/UGEVR/issues/49) covers injector menus and game UI under [#24](https://github.com/JakeGreen2145/UGEVR/issues/24). This slice connects a controlled host to the two-button panel on the Built-in Mono OpenVR D3D11 route. It has no automatic activation, physical controller binding or game event adapter.

## Controlled host contract

Set `[Extensions]` key `EnableControlledRecenterPanel = true` in the injector configuration before launch. This enables registration only. An already loaded, trusted in-process host must explicitly call `injector.OpenControlledPanel(reader)` on the Unity thread while focused and submitting frames. No client is discovered or loaded. False means unavailable or already owned. A missing or unsupported `Unlit/Texture` shader refuses admission. The separate pose publisher is unnecessary.

Keep one `Ugevr.ReadControlledPanelPointer` delegate until dismissal. The host must own an independent pointer with no gameplay path, including the opening and closing edges and any held input after cancellation. The injector cannot suppress events another adapter or the game reads independently. Never copy physical triggers, keyboard, mouse, gamepad or game actions into this channel. Exclusive is a trusted host assertion, with no operating-system capture. Only controlled synthetic input is qualified offline.

The callback runs synchronously before shortcut application for each valid pose. Return one fresh `Ugevr.ControlledPanelPointer` with the supplied Generation and Frame, a stable positive Source and OriginEpoch, current Aim in standing tracking meters (+Z forward), Down and Exclusive. Change OriginEpoch on any tracking-space reset or replacement of the wrist pose source. Return default on loss of pointer ownership. Keep the callback short and free of game side effects. Use `injector.CloseControlledPanel(reader)` for explicit cancellation or host teardown.

The one-argument call starts with a fixed placement one meter ahead of the head pose at opening. To select placement for a specific open, call `OpenControlledPanel(reader, placement)` with a `Ugevr.ControlledPanelPlacement` value. `HeadFollow` uses the current head pose at the same distance. `Wrist` uses the freshly supplied nullable `Wrist` pose and places the center 12 cm along its local +Z. The host supplies the desired panel-axis orientation in that pose. A missing or invalid wrist pose hides the wrist panel. The game and injector do not discover or select a controller for this purpose.

For a custom size or offset, call
`OpenControlledPanel(reader, placement, distanceMeters, scale)`. Distance is
0.05–5 m along the selected pose's local +Z. Uniform scale is 0.25–4 times
the standard 0.6 by 0.2 m size. The original overloads keep their default
distances and scale 1. Both eyes and hit testing use the same size. These
values apply only to that open, persist through brief moving-placement
tracking recovery, and do not change either session placement preferences
or game HUD geometry. Close and reopen explicitly to change them.

The managed stereo fixture uses the same authored rays at several distances
and scales, including a ray that moves between the Close control, the button
gap and an off-panel miss. It checks both eyes' corners and gameplay HUD
camera state at each hit, including after the viewer moves while the panel
stays fixed. This checks geometry with stand-ins for Unity graphics.

## Preview and apply the default placement

With the same opt-in and exclusive reader, a trusted host can explicitly call
`OpenControlledPanelSettings(reader)`. The panel starts at the current
session default and marks the staged choice. Release on **Fixed** or **Follow** to
preview that placement in both eyes. **Apply** commits the staged choice
for later one-argument opens in the same session and closes the editor.
**Cancel** closes the editor and keeps the prior default. Explicit placement
opens, including Wrist, use the supplied placement for that open. They leave
the session default intact.

The desktop controller can also update the default with
`configure --enabled true --panel-placement fixed|head-follow` on an
already rendering session. The acknowledged value appears in desktop
status and in the next settings editor. A valid desktop session command
cancels any older panel draft. A draft never appears in desktop status.
A new session begins at Fixed. Changes to this preference affect the
controlled panel only and never alter a game, pose or saved profile.
Loss of tracking or ownership, a rejected camera, stale samples, and
host or injector teardown close the editor and discard its draft. A
pressed Apply has no effect without a valid release on Apply. Settings
editing must be explicitly opened again after loss.

### Navigate the placement editor

An exclusive host can opt into directional navigation using
`OpenControlledPanelSettings(reader, navigation: true)` or
`BindControlledPanelMenu(reader, reserved, settings: true, navigation: true)`.
Return one absolute `ControlledPanelNavigation` level with each valid owned
sample. Set pointer `Down` and `ContextDown` to false. Navigation-only mode
leaves the ray unused, and a mixed pointer press cancels the editor. The host must reserve
these navigation actions before gameplay, independently of the menu-toggle
buttons. The injector never writes Unity's selected object or reads a
keyboard, gamepad or physical controller.

The white outline starts on the currently applied Fixed or Follow option.
Directions move within the two-by-two Fixed/Follow and Apply/Cancel grid
without wrapping. Submit previews the focused placement or activates Apply
or Cancel. Back discards the draft. A fresh neutral sample is required before
each action, including after opening. A held level does not repeat. Focus,
tracking, pointer ownership, stale frames and desktop session changes retire
the editor and discard the draft. The original pointer routes retain their
ray behavior and focus styling.

Opening requires a neutral sample before a press can start. Fixed placement retires on tracking loss. Moving placements clear the press, hide the panel and release its stereo resources during brief head or wrist tracking loss. Recovery requires a successful scene submission acknowledged for a post-loss frame with a valid HMD pose and running tracking. It also requires a current valid placement, unchanged generation, source and origin epoch, and a neutral pointer within 250 ms of the last accepted sample. A held pointer cannot wake the panel or extend that window. A frame gap outside suspension, origin or source change, invalid aim, lost focus, camera loss, session edit, competing shortcut, reader fault, target drain or disable retires the request. Opening again requires an explicit call.

Releasing over the same uninterrupted target closes the panel and requests recenter or dismissal. Only successful `PoseCommands.ApplyShortcut` establishes a tracking change. It uses the latest valid head and retains the existing 250 ms shortcut expiry.

### Context click and cooperative aim handoff

A ray reader can supply the separate `ContextDown` level. After a sample
with both buttons neutral, press and release context over the same control
to dismiss the recenter panel or cancel a placement draft. A context click
over Recenter or Apply never invokes that control. A miss, ownership loss,
or a mixed or overlapping primary/context press cancels the gesture.
Release both levels before trying again.

A trusted host with a separate game aim can call
`BindControlledPanelAimHandoff()` on the Unity thread. After each panel
frame, call the binding's `TryRoute` with a fresh increasing sequence, the
current gameplay ray, ownership, focus, tracking and both button levels.
Deliver aim to the cooperative recipient only when the method returns true.
The panel reserves aim while registered, including while suspended, and on
its dismissal frame. After dismissal or loss, a later valid neutral sample
releases the current gameplay ray. The method never returns the panel ray
or button events. Report loss on the panel reader independently, call
`Cancel()` when aim samples stop, and dispose the binding on teardown.
A new render generation requires a new binding. This contract makes no
claim about game or OS input received outside the cooperative recipient.

## Opt-in menu entry

A controlled host on the same Built-in Mono OpenVR route can call
`BindControlledPanelMenu(reader, reserved)` on the Unity thread instead of
opening the panel directly. Select `ControlledPanelMenuButtons.Keyboard`,
`StickClick` or both. Binding reserves only those software levels and does
not open the panel. Pass `settings: true` to toggle the placement editor
instead of the recenter panel. Outside the pointer callback, supply absolute
levels and a strictly increasing sequence to the returned object's `Sample`
before delivering that tick to
the host's cooperative gameplay sink. Deliver only the returned levels.
The adapter never reads the OS keyboard or a controller, and the host must
own these controls before any game consumer receives them.

One valid neutral sample arms one toggle edge. Holding either reserved
control, including pressing the other while held, does not toggle again
until both reserved controls are released. An edge opens with the current
session default or dismisses that menu's open panel without applying a
held pointer gesture. The binding cannot close a directly opened panel.
Reserved levels remain suppressed during invalid samples and until the
binding ends. Revoke or clear held source levels before handing control
back to any other recipient.

Report input ownership, focus and tracking each sample, call `Cancel()`
when samples stop, and dispose on teardown. A stale sequence, context loss
or injector tracking loss cancels the menu-owned panel and requires valid
neutral input again. A new render generation requires a new binding.
Physical bindings, long-press gestures and persistence of open state are
outside this route.

## Opt-in wrist gaze activation

A trusted host can explicitly call `ArmControlledWristPanel(reader)` with
its dedicated pointer and tracked wrist pose. The injector waits for the
standing-space head's forward ray to intersect the wrist panel and for a
valid pointer sample with primary and context both neutral. It uses head
direction as a gaze proxy and does not poll an eye tracker. The normal
explicit Wrist placement call is unchanged.

Aiming away after opening retires the registration and clears any held
gesture before it can fire, including on the release frame. Invalid or
lost wrist tracking also retires the watch. Looking back alone cannot
reopen it. The host must arm it again and supply a neutral sample. No
automatic device activation or gameplay input forwarding is added.

## Stereo presentation

The [texture renderer](../tests/RecenterPanelTexture/README.md) uses top-left hit coordinates. The 600 by 200 image spans 0.6 by 0.2 meters at scale 1. Hit testing and both eyes use the same accepted panel pose for the frame. The stereo draw also uses the raw tracking head and the scene pair's captured eye-to-head translations, rotations and asymmetric frusta. Game scale, camera motion and game recenter offsets do not move the anchor. The injector draws after scene and borrowed UI restoration, before native handoff. A temporary depth surface keeps game geometry from hiding the controls. It restores the active target, matrices, culling and sRGB write state and releases temporary depth. Close disposes the material and texture. A drawing exception aborts handoff through the existing failure and drain path.

## Verification

Run these CPU checks from the repository root.

```
dotnet run --project tests/RecenterPanelStereo -c Release
dotnet run --project tests/RecenterPanelTexture -c Release
dotnet run --project tests/ManagedBoundary -c Release -- --session-checks
```

The stereo fixture runs the injector partial, model, PoseCommands, InjectorSession, CameraLifetime, CameraViewport, texture renderer, StereoOptics and draw path with stand-ins for Unity and OpenVR. It checks the emitted vertices, texture coordinates, asymmetric projections, pointer lifecycle and restoration after a second-eye fault. These checks cannot verify GPU pixels or live isolation.

To verify the controller accepts the resulting status, run the following commands. The fixture publishes a heartbeat for its own process in each mode. The controller must report fresh status with the shortcut count omitted for a plain launch and increased from 7 to 8 for an enabled gameplay profile.

```
dotnet build controller/UGEVR.Controller -c Release
dotnet run --project tests/RecenterPanelStereo -c Release -- controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll
```

The injector stages the pointer until fresh desktop camera selection completes. If a held press ends as the camera becomes orthographic, gains a target texture or matches an ambiguous viewport, the fixture requires dismissal with unchanged tracking and shortcut count. The selected camera must still match the last submitted pair. A sample older than 250 ms at draw time retires the panel before any panel drawing, even if the session remains active.

For an authorized validation worker, use a controlled Built-in Mono D3D11 player with OpenVR, an independent game input counter and paired eye captures. Record build, settings, first refusal and cleanup separately. Leave other input adapters off. Check default refusal, then enable the key and explicitly open once per trial. A synthetic reader can use this sequence for the recenter trial.

```csharp
int step = 0;
RigidPose opening = default(RigidPose);
ReadControlledPanelPointer reader = (generation, frame, head) =>
{
    if (step == 0) opening = head;
    int phase = step++ / 8;
    return new ControlledPanelPointer {
        Generation = generation, Frame = frame, Source = 1, OriginEpoch = 1,
        Exclusive = true, Aim = opening, Down = phase == 2
    };
};
bool accepted = injector.OpenControlledPanel(reader);
```

1. Check upright text and correct left/right disparity against independent projections of all four corners. Translate and turn the head after opening. The panel must stay fixed while the scene moves. Verify mint hover, amber press and disappearance on release in both eyes. Check exactly one successful recenter against the release pose and zero game clicks.
2. Repeat with Aim.Position offset by `opening.Rotation.Rotate(new Position(.2,0,0))` for Close. Expect dismissal without recenter. Repeat while held with Exclusive false, focus loss, disable and an origin change separately. Verify no deferred action, no automatic reopening, clean next frame and no retained material or texture after Unity destruction runs.
3. Preserve paired images, host samples, game counter and injector logs. A CONTROLLED_PANEL action of Recenter records queueing. Verify `CONTROLLED_PANEL applied=position_and_yaw` and resulting tracking separately. Only sessions with the gameplay shortcut counter enabled report CAMERA_SHORTCUT. Physical pointing, readability, shared settings, follow and wrist modes, game UI events and the five-profile matrix remain open.
