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

## Offline checks

Run `dotnet run --project tests/Spectator -c Release` with .NET 10.
The stand-in Unity boundary observes source and destination, UV endpoints,
write state, skips and injected draw and cleanup failures. It executes no GPU work.

These checks establish API availability and requested transforms only. Actual
orientation, color, desktop UI and pointer usability, timing, later overwrites
and headset delivery require separate runtime observations.
