# Motion controls and roomscale

Motion settings are read at startup. On an unclaimed input route, tracked
controllers enable right-hand aim, 30 degree snap turning and hand haptics
after a neutral sample. Tracking loss releases synthesized input and held
models. Reconnecting requires neutral sticks, buttons, triggers and grips.
Automatic movement passes the stick through to the game without moving a
CharacterController. Roomscale and contact clicks remain off. Existing
explicit settings take precedence, including `off` and `Haptics=false`.

Use the same section in a controller
profile or in the Mono injector configuration. Controller launches use OpenVR.
Standalone OpenXR uses the injector configuration and an explicit loader. An
OpenXR build needs the actions-enabled D3D11 host for hand input. Build the
development distribution with both `-IncludeOpenXRHost` and
`-IncludeOpenXRActions`. Leave the scripted `-ugevrPairedActions` flag off.

This example uses right-hand aim, head-relative movement through the game input
route and 30 degree snap turns. An adapter can read the aim pose. The injector
looks for a held model under the local game camera when no adapter owns one.

~~~ini
[Motion]
Aim=right
AimTarget=adapter
AutoHeldAttachment=true
VisibleSurfaceSnapping=true
HandBumpInteraction=true
HandBumpHaptics=true
HandBumpAction=off
Movement=head
MoveSpeed=0
Turn=snap
SnapDegrees=30
SmoothDegreesPerSecond=120
Haptics=true
Roomscale=false
BlockingLayers=0
~~~

| Key | Accepted values | Plugin default |
| --- | --- | --- |
| Aim | `auto`, `off`, `left`, `right`, `two-left`, `two-right` | `auto` |
| AimTarget | `adapter` or a relative child path such as `Rig/Weapon` | `adapter` |
| AutoHeldAttachment | Automatically follow the aiming hand with a camera-child model | `true` |
| VisibleSurfaceSnapping | Draw a laser and reticle at a visible physics hit | `true` |
| HandBumpInteraction | Probe both tracked hands and mark contact in orange | `true` |
| HandBumpHaptics | Pulse on contact when `Haptics` is also enabled | `true` |
| HandBumpAction | `off`, `trigger`, `grip` or `bump` | `off` |
| Movement | `auto`, `off`, `body`, `head`, `left`, `right` | `auto` |
| MoveSpeed | 0 for game input, or up to 6 metres per second through CharacterController | 0 |
| Turn | `auto`, `off`, `snap`, `smooth` | `auto` |
| SnapDegrees | 5 to 90 | 30 |
| SmoothDegreesPerSecond | 15 to 360 | 120 |
| Haptics | `auto`, `true` or `false` | `auto` |
| Roomscale | `true` or `false` | `false` |
| BlockingLayers | Signed 32-bit Unity layer mask, 0 disables contact queries | 0 |

Omitted profile keys and the controller value `plugin` inherit the injector
configuration. For example, save `Motion.Turn` with the controller's
`profile save` command and restart the game. Existing grip tilt presets keep
their original behavior with motion controls off. Selecting motion controls
takes over stick processing from grip tilt. Roomscale alone leaves sticks alone.

## Automatic held models and world contact

Set `Aim=right` or `Aim=left` to try automatic interaction without a game
profile. Two-hand aim also works. With `Aim=off` these features stay idle.
All five interaction settings require a restart.

With `AimTarget=adapter`, an adapter target, an active authored attachment
or the in-world editor takes precedence over discovery. An exact camera-relative
path such as `Rig/Weapon` disables discovery even if the path is missing.
Set `AutoHeldAttachment=false` to leave the camera hierarchy alone when
using an adapter that only reads aim.

The injector looks for a small mesh in front of the camera, within 1.25 metres.
It moves one camera-child branch as a unit, retaining the model's orientation
and smoothing the controller pose. It skips UI, sky, nested cameras, large
bodies, humanoid and root-motion rigs. With the animation module present it
keeps the branch's animators running offscreen. Losing tracking, opening an
injector menu or changing camera restores the original local pose and animator
culling. A model on a separate weapon camera, an unusual pivot, or several
similar branches may require an explicit path or adapter.

With Unity physics available, the laser stops at the nearest qualifying hit
within 30 metres. Each tracked hand probes a 4.5 cm sphere. Renderers on the
collider or below it must be active, enabled and on a layer the camera draws.
An oversized trigger only counts near its visible bounds. Terrain uses the
physics hit directly. The check approximates geometry with world-aligned
bounds and common material alpha properties. It can miss GPU-only draws,
separately parented meshes and custom shader transparency. A saturated physics
query produces no hit. The laser changes neither the game's firing ray nor
the aim pose reported to adapters.

With `Haptics=true`, contact entry offers a 25 ms pulse to that hand with a
180 ms cooldown. Contact alone never clicks at the default settings. To send
one click, select `trigger` or `grip` and squeeze while touching the object.
`bump` clicks on entry, including accidental contact. Clicks have a separate
250 ms cooldown. A collider receives local `OnMouseDown` and `OnMouseUp`
messages. Builds with UnityEngine.UI also support world-space canvases with
an active EventSystem and a GraphicRaycaster using the selected camera.
They receive a pointer click on the top graphic under the hand. Screen UI
and desktop or gamepad input retain their existing routes. A game may also
act on the original trigger or grip. Games that require a private use action,
dragging, or a specific firing API still need an adapter.

## Input and adapter ownership

The injector uses the paired OpenVR controller roles or a focused OpenXR Touch
or Index pair. OpenXR single-hand aim uses aim poses. Two-hand mode solves from
the dominant grip toward the supporting grip. Bad spacing falls back to the
dominant orientation. The paired OpenXR action contract revokes the whole pair
on tracking loss. OpenVR can fall back to one tracked hand.

The movement reference is independent of aim. Body means the upright game
camera heading. Turns rotate the tracked view around the head and consume
horizontal look. They leave the game's own body rotation unchanged. With
`MoveSpeed=0`, use the owned gamepad or Rewired pair, or a cooperative native
adapter. For the latter, the active runtime DLL exports
`UgevrInput_ReadGamepad` and `UgevrInput_SetVibration` from
`UniversalNativeInputAbi.h`. Use ABI version 1, XInput slot 0 and an
`XINPUT_STATE` buffer for reads. The default motion route is gamepad-first.
Reads merge physical and VR buttons, use the stronger trigger on each side
and add stick axes with clamping. An idle VR stick leaves physical values
untouched. An active VR stick ignores physical center noise within the XInput
deadzone. Hand and pointer ownership suppress only VR channels.
The keyboard-only route has no XInput slot. The injector installs no system
XInput hook. A game must consume a supported route or supply an adapter.

With haptics enabled, the injector observes dual-motor commands for its own
Unity Input System gamepad when that route owns gameplay. Otherwise the native
adapter can send 16-bit low and high motor levels for the owned slot. Low goes
to the left hand and high to the right. Commands produce bounded replacement
pulses. Zero stops output. OpenVR legacy pulses expire within 3999 microseconds.
OpenXR queues a time-limited offer for the render thread and drops stale offers.
Physical output depends on the runtime bindings.

On the Unity thread, adapters can call `Injector.TryReadMotionAim(out pose)`
for the most recent world-space aim and `Injector.SetMotionMenuOpen(bool)` for
game menus. Register game menu transitions explicitly. The injector handles its
own panels, focus loss and tracking interruption. Return both sticks, buttons,
grips and triggers to neutral after any interruption. Game-specific firing,
animation and hit tests remain the adapter's responsibility.

## Movement authority and contact

Enable `Roomscale` or set a positive `MoveSpeed` only for a local first-person
camera parented under the game's enabled CharacterController. Both require the
Unity physics module. Other movement motors need a game adapter. Direct stick
movement consumes the movement axes. Physical horizontal head displacement
uses one separate sweep per Unity frame before stereo rendering. Only accepted
movement is subtracted from the tracked view. Rejected movement is never
retried. The game keeps the resulting body position on disable.

Roomscale uses the unsmoothed camera anchor. Platform travel stays in that
anchor. Large body or tracking jumps, tracking recovery and heading changes
establish a fresh movement baseline. Camera, session, scale and calibration
changes reset the binding. Choose blocking layers explicitly to black out the
world on head contact within 8 cm. The probe ignores triggers and the local
body and supports primitive and convex mesh colliders. Unsupported or saturated
queries leave protection unavailable. The injector draws its panel separately.
This is a visual aid and provides no physical boundary protection.

The offline checks use synthetic poses, recorded adapters and scripted OpenXR
dispatch. Verify camera ownership, movement collisions, menu handoff, comfort
and physical vibration in each target game before relying on this configuration.
