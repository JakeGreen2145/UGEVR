# Primary desktop spectator output

This is the completed-pair portion of #57. The injector does not call it yet.
There is no setting, startup hook or automatic activation in this change.

## Integration

Keep one Ugevr.SpectatorOutput per injector lifetime, including across mode
switches and generation changes. Default SpectatorEye to Off. Require explicit
Left or Right and a known source orientation before enabling.

In Injector.Tick on the Unity thread via EndFrames, snapshot pairGeneration
and pairFrame from generation and frameId before rendering the two eyes.
After both eyes, camera/UI restoration, pair rejection checks and native
pointer revalidation, insert the following immediately after the phase=2
assignment ending in ++rendered, before capture-request consumption.
The native submit event has been queued at this point. GPU completion and
compositor acceptance remain unknown.

```csharp
var result = spectator.Present(generation, pairGeneration, pairFrame,
    eyes[0], eyes[1], selectedEye, sourceOrientation);
```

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
remapping. Off leaves subsequent normal game draws untouched.

Check Failure, TargetRestoreFailure and ColorRestoreFailure separately.
Disable spectator output and report any exception without retrying the frame
or changing headset submission. BlitIssued only means the Unity call returned.
A failed draw can already have changed pixels. Restoration covers the active
render texture and GL.sRGBWrite, not pixels or custom MRT/viewport state.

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
