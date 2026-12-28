# Primary desktop spectator output

The OpenVR injector can show either completed eye on the primary desktop.
The mirror defaults to `Off`. [Desktop scene suppression](srp-stereo-rendering.md#desktop-scene-rendering)
defaults to `true`, so the window may show a stale image without a mirror.
An explicit [saved profile selection](profiles.md#saved-spectator-output) overrides the two plugin fields for that launch. In the injector configuration,
select an eye and specify the known source orientation for the game.

```ini
[Spectator]
Eye = Left
SourceOrientation = Upright
```

Choose `Off`, `Left` or `Right`. An unspecified orientation skips the copy.
Set `UpsideDown` for vertically inverted sources. The injector reads the
bound values per pair. File changes take effect after a configuration
reload or restart. This is an optional view of the submitted eye, so
desktop-only menus can be obscured. For normal desktop interaction, set
`Eye = Off` under `[Spectator]` and `SuppressRedundantDesktopRender = false`
under `[Rendering]`, then restart.

## Integration

The Unity end-of-frame owner snapshots generation and frame before drawing.
After camera and UI restoration, pointer revalidation and queuing native
submission, it offers the pair to one presenter before capture consumption.
An exception in drawing or restoring state disables output for this injector
lifetime. GPU completion and compositor acceptance remain unknown.

Supply only the current synchronous pair while the owner guarantees target
identity and lifetime. Never queue borrowed textures for later use. The active
generation is authoritative and monotonically increasing. Frame numbers must
increase within each generation and both identifiers start above zero. A fresh
frame is consumed even on refusal or failure. A new generation allows frame
numbers to restart. The caller must exclude drains and partial renders.
Single-eye updates and alternating-eye retention are outside this contract.

### Separate alternating desktop comparison

The [controlled comparison](../diagnostics/UnityAlternatingEyes/README.md)
uses its own capture history. Sequential draws share one pose. Alternating
draws retain the other eye for one frame. A cadence change retires both
records. Switching back requires two current draws before presentation.
Restarting alternation warms up with a fresh left image. The desktop owner
already resets its targets on a switch. The history also enforces this
boundary when the caller changes only cadence.

Run `dotnet run --project tests/AlternatingEyes -c Release` for the offline
moving chart. Its synthetic clock advances a marker one pixel per millisecond.
The motion column subtracts the fixed eight-pixel binocular disparity from
the left minus right marker position.

| Frame | Mode | Pose skew | CPU draw-return skew | Motion |
| --- | --- | ---: | ---: | ---: |
| 2 | Alternating | 10 ms | 11 ms | −10 px |
| 3 | Alternating | 13 ms | 11 ms | +13 px |
| 4 | Sequential | 0 ms | 3 ms | 0 px |
| 6 | Alternating | 9 ms | 9 ms | −9 px |
| 8 | Sequential | 0 ms | 4 ms | 0 px |

Frames 1 and 5 warm up. Frame 7 deliberately offers a retired right eye
after drawing the new left eye. The pair is refused. Frame 8 redraws both.
These synthetic intervals do not measure GPU completion or display latency.

## Presentation and recovery

The primary game window fills with a centered crop. A wider window removes
top and bottom, a narrower window removes the sides, and equal aspect uses
the full image. Source pixels are assumed square. Upright means source v=0
belongs at the desktop bottom. UpsideDown reverses the cropped vertical range.
Choose this from observed source orientation for the specific route. The code
does not infer it from a graphics API or headset submission convention.

Use only with a conventional primary backbuffer and default ARGB32 eye targets
whose sRGB setting matches the desktop write conversion. A main camera with
a target texture can redirect a null destination, so presentation skips it.
Missing, aliased, uncreated or differently sized eyes leave the desktop alone.
There is no fallback to the opposite eye, saved image, camera change or input
remapping. If a requested copy cannot be issued, that pair cannot suppress
the next desktop scene draw. Off skips the copy independently of suppression.

Check Failure, TargetRestoreFailure and ColorRestoreFailure separately.
Disable spectator output and report any exception without retrying the frame
or changing headset submission. BlitIssued only means the Unity call returned.
A failed draw can already have changed pixels. Restoration covers the active
render texture and GL.sRGBWrite, not pixels or custom MRT/viewport state.

## Controlled Unity evidence

The [Unity 2019.4.31f1 Built-in readback](../diagnostics/UnitySpectator/README.md) exercised both eyes, both vertical orientations, both crop axes and Off in a Gamma D3D11 player. All twelve pre/post images matched exactly. The probe invoked the presenter directly. It used the earlier presenter layout from `ed2bd17`, before the enum split and launch settings integration. Historical replay reports `currentSources=false` and `checkedBuildFiles=false`. The current source layout passed reference compilation. Game UI usability, later overlays and the OS display remain unverified.

## Offline evidence

Run `dotnet run --project tests/Spectator -c Release` with .NET 10.
The stand-in Unity boundary observes source and destination, UV endpoints,
write state, skips and injected draw and cleanup failures. It executes no GPU work.

The full net35 injector rebuilt in Release with SDK 10.0.300 and each local
GameManaged reference set. UnityEngine.CoreModule.dll SHA-256 values follow.

| Reference | SHA-256 |
| --- | --- |
| Firewatch | 49C2EB2295D731773A5549FC2325C9633E908DED86F31A2E80DFB5DF79150887 |
| Outer Wilds | 9CBD669F76900A90025B7ACE9A90025360EDA03ED0877F630BD2AD91713F9969 |

These checks establish API availability and requested transforms only. Actual
orientation, color, desktop UI and pointer usability, timing, later overwrites
and headset delivery require separate runtime observations.
