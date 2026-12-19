# Observe accepted local OpenXR actions

The observer is read-only. A selected player may separately authorize
[pose-triggered software feedback](../examples/pose-feedback/README.md).

A cooperating player can subscribe to its own OpenXR binding before neutral
admission. The component has no SDK dependency. Compile [LocalActionBridge.cs](LocalActionBridge.cs)
into the cooperating adapter with references to the assembly containing
`Ugevr.OpenXRLocalInput`, UnityEngine and [UGEVR.Actions](../actions/UGEVR.Actions.csproj).
Supply a trusted host's explicit cdecl bindings for one [action publisher](../host/ActionPublisher.h).
The bridge loads no plug-ins, selects no devices and never subscribes by itself.

On the frame owner, after opting into local paired actions, call the existing
`input.Bind(injector, player)`. The same component must implement
`IOpenXRLocalPlayer`. Before its first event, use the host's unique, increasing
binding ID and expected profile. Here `BeginLocal`, `EndLocal` and `PublishLocal`
are the functions in the [private host example](../examples/local-actions/host.cpp).

```csharp
var origin = new ActionOrigin {
    Binding = bindingId, Source = ActionSource.OpenXR, Profile = ActionProfile.Index
};
LocalActionBridge bridge;
ActionStatus result = LocalActionBridge.Start(input, player, origin,
    BeginLocal, EndLocal, PublishLocal, borrow => {
        ActionSnapshot value;
        if (borrow.TryRead(out value) == ActionStatus.Ok && value.Event == ActionEvent.Sample)
            ObserveControls(value);
        else
            ClearHeldControls();
    }, out bridge);
```

- Keep the returned bridge. Registration for a wrong player, thread, duplicate,
  gamepad or already admitted binding throws `InvalidOperationException` before
  native registration. A host refusal returns its status and removes the observer.
  Start/stop bindings must follow the [SDK contract](../examples/actions/README.md).
  Publish synchronously on the same owner. Forward cancellations to
  `ActionPublisher::cancel` and admissions and samples to `publish`.
- The mirror sees a value copy after player acceptance while the binding is
  still current and eligible. It cannot respond to feedback offers. A refused
  or throwing player, disable inside acceptance, or loss of eligibility never
  publishes the pending controls. The mirror does not drive gameplay acceptance.
- Keep reads inside the callback. An observer failure detaches the mirror
  independently. Check `bridge.Status` and `bridge.Closed` and discard held
  controls on failure even if a broken client cannot receive cancellation.
- Loss, unbind, handoff or explicit `bridge.Stop()` ends observation. If the
  publisher accepted a snapshot, the bridge attempts one neutral cancellation
  with that identity, including when the last player offer was rejected.
  No admission means no cancellation. A new binding needs a new explicit
  subscription. Stop on the owner outside callbacks. Busy during a callback
  means defer stop. If the host refuses cleanup, retain the bridge and retry
  stop before releasing the host. Stopping observation leaves gameplay bound.

## Offline check

In a VS 2019 x64 Native Tools prompt with .NET 3.5 reference assemblies and
the .NET 10 SDK, run `sdk\examples\local-actions\run.cmd` at the repository
root. The [exercise](../examples/local-actions/Program.cs) builds the real
binding component, delivery, bridge, managed client and native publisher.
[Stand-ins](../examples/local-actions/Stubs.cs) supply Unity lifecycle flags,
the injector entry point and mapped input values. The private DLL runs in
the test process only. This check covers neither live Unity or OpenXR
delivery nor an installed native export. Gamepad mirroring and actuator
output are outside the contract.
