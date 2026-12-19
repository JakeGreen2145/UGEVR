# Opt-in action snapshots v1

Run `sdk\examples\actions\run.cmd` from the repository root in a VS 2019
x64 Native Tools prompt with the .NET 10 SDK and .NET 3.5 reference assemblies.
It compiles [a separate C consumer](client.c) against public headers only,
runs [native contract checks](native.cpp), then builds a private
[controlled DLL](host.cpp) and [managed client](Program.cs) for net35 and
net10.0. The host supplies synthetic accepted gameplay values. This example
does no runtime polling, device selection, feedback or input injection.

## Subscribe

- C clients include [actions.h](../../include/ugevr/actions.h). Use default
  x64 packing and cdecl. Set the descriptor byte size, action ABI 1, required
  mask `UGEVR_CAP_ACTIONS`, phase `UGEVR_PHASE_ACTIONS_READY`, thread
  `UGEVR_THREAD_FRAME_OWNER`, exact origin, function and user context.
  The host copies the known descriptor prefix. Keep callback code and user
  storage alive through the last callback and successful stop.
- C++ clients use [action_client and read_actions](../../include/ugevr/actions.hpp).
  A read returns a value copy. The C read requires initialized size and version.
  For a valid output buffer it clears controls on expiry or wrong thread.
  Discard output on any error. The helper also clears output on negotiation errors.
- C# clients reference [UGEVR.Actions](../../actions/UGEVR.Actions.csproj).
  Supply matching start and stop delegates for one host. The adapter roots the
  subscription until stop or callback failure and expires the borrow in a finally
  block. The pose assembly and pose capability table stay independent.

```csharp
ActionClient client;
ActionStatus status = ActionClient.Start(BeginActions, StopActions, origin, borrow => {
    ActionSnapshot input;
    if (borrow.TryRead(out input) != ActionStatus.Ok ||
        input.Event != ActionEvent.Sample) {
        ClearHeldControls();
        return;
    }
    Observe(input.MoveX, input.MoveY, input.Buttons);
}, out client);
```

Call `client.Stop()` outside dispatch on the registering thread if start
succeeded. Clear client-side state on stop, cancellation, failure or loss of
delivery. A copy is historical once the callback returns. The API function
pointer is valid only while its host module remains loaded.

## Host responsibilities

Construct one [ActionPublisher](../../host/ActionPublisher.h) per explicit
recipient binding on the frame owner. Assign a unique nonzero binding ID
and one OpenXR Touch or Index profile. Bind the registration functions to
that publisher. Keep it alive throughout dispatch and stop it before destruction.
Serialize the producer, callback and stop on the same thread. Start accepts
one explicit client. Reentry into dispatch or stop during delivery returns
busy. Never unwind across C. A nonzero callback result or caught exception
disables the client. The callback report records the failure and duration.
Build with /EHs as for the pose publisher.

Mirror a committed local delivery once, after recipient acceptance. Translate
the producer's event explicitly into the SDK fields, including the public event
and button constants. The SDK layout is independent of the private producer.
Populate size and version and call `publish(UGEVR_PHASE_ACTIONS_READY, event)`.

1. Start with an all-zero **Admitted** event after producer-owned neutral
   qualification. Epoch can start at zero. Generation and frame start above
   zero. Frame and predicted display time increase within a generation.
2. **Sample** carries normalized move and look axes in [-1,1], trigger in
   [0,1], and West/South/East/Start levels. Predicted display time identifies
   the frame. Controls describe current accepted input. Repeated reads return
   the same copy without consuming another sample.
3. On loss, focus change, handoff or generation/epoch transition, call
   `cancel(UGEVR_PHASE_ACTIONS_READY, last)` with the last accepted origin,
   generation, frame, epoch and display time. The publisher emits **Cancelled**
   once with that identity and neutral controls. Ignore it for release edges.
   Require a fresh neutral admission before more samples. Stop preserves the
   high-water marks. A different recipient or profile requires a new binding.

The host owns source authentication, neutral qualification and timely loss
notification. Binding IDs and leases are lifetime checks within a trusted host.
The mirror cannot observe a missing producer notification or choose a new
device. This slice covers only the private desktop host. Gamepad, raw aim/grip,
shipping injector registration, Unity delivery and actual runtime behavior
remain outside its scope.
