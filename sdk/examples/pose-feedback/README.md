# Pose-triggered software feedback

A cooperating [local player](../../../docs/openxr-local-player.md) may
give one trusted extension permission to request software pulses for one
hand. The [managed adapter](../../local/PoseFeedback.cs) occupies the
existing v1 pose client slot and the recorder’s software host slot. This
requires explicit setup. A read-only action observer gains no authority.
There is no actuator, device command, runtime startup or script loader.

## Owner setup

Compile the adapter and [registration helper](../OpenVrPoseRegistration.cs)
into the cooperative host with references to the current local player
assembly and [UGEVR.Pose](../../managed/README.md). Select the OpenXR
player and its matching pose session from the same injector. Bind first.
On that frame owner, after approving the extension and exact hand, create
a dedicated addressed recorder. Keep the grant private to the player.

```csharp
var recorder = input.RecordFeedback(this, OpenXRLocalSource.OpenXR, 0);
PoseFeedback grant;
var status = PoseFeedback.Connect(injector.PoseHost, recorder, this,
    OpenXRLocalHands.Right, Extension, out grant);
```

Check for Ok before proceeding. An invalid selection, wrong thread or
occupied software host can throw InvalidOperationException. A busy pose
slot returns Busy. No automatic replacement or fallback occurs.

Inside the selected player's `AcceptOpenXR`, forward every original event
with `grant.Offer(this, inputEvent)`. Preserve the player's own acceptance
decision. A true result means a prior request was staged. Only acceptance
with unchanged ownership commits it. After dispatch, call `grant.TryConsume()`
on the owner to record the latest committed, unexpired pulse once. Inspect
`grant.Left` and `grant.Right` for software results. Player rumble commands
are independent and cannot count as extension delivery.

## Extension callback

Only pass the synchronous frame to the extension. For example,

```csharp
void Extension(PoseFeedback.Frame frame)
{
    HeadPose pose;
    if (frame.TryRead(out pose) != PoseStatus.Ok) return;
    if (pose.Y > 1.5 && frame.Hand == OpenXRLocalHands.Right)
    {
        var result = frame.Request(OpenXRLocalHands.Right, 0.625f);
        // Ok means queued. Delivery still needs a matching accepted sample.
    }
}
```

The borrowed pose uses tracking metres before recentering. Reads and
requests expire on callback return. A finite intensity in (0, 1] is
required. One successful request per callback is permitted.

The [injector](../../../src/Injector.OpenXR.cs) delivers paired input
before publishing the submitted head. A recipient sample and head must
match generation and frame. Admission, cancellation and gamepad input
cannot authorize a request. A request from frame N can only stage on
N+1 of the same selection, generation, profile and epoch. It expires
100 ms after the matching pose callback begins, including time spent
waiting for player acceptance. The software pulse then lasts at most
100 ms from commit. Delayed consumption never extends it. Left uses
80 Hz and right uses 160 Hz.

Call `grant.Revoke()` on withdrawal, binding loss, cancellation or shutdown.
This discards pending and staged requests, closes the grant's software
outputs and leaves the local player bound. A busy callback seals immediately.
Retry after return to confirm pose unregistration. Even if the recorder
already closed, complete this step before reusing the pose slot. Obtain
fresh approval for a replacement. Trusted in-process code is assumed.

## Offline verification

From a Windows x64 Visual Studio developer prompt with .NET SDK and
net35 references, run `sdk\examples\pose-feedback\run.cmd`. It builds
only the private pose exports under the name UGEVR.OpenXR.dll. Never deploy
that file. The [checks](Program.cs) use the shipping pose and local delivery
sources, synthetic inputs, an injected recorder clock and engine stand-ins
on .NET 3.5 and .NET 10. No Unity, runtime or physical output is tested.
