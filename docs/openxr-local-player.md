# Cooperative local OpenXR recipient

This opt-in sends the paired mapper's controls directly to one local Unity
component. The source is still the [private scripted action host](openxr-action-client.md).
It requires the same preloaded loader marker and paired action package.
It neither creates a virtual device nor selects a current gamepad. The host
does not discover a player, change a game's bindings or read physical controls.

## Select the recipient

Use the standalone Mono D3D11 route with `-ugevrPairedActions` and explicitly
set `[Input] EnableOpenXRLocalPlayer = true` in the injector configuration.
The option defaults to false. With the flag alone the recording route stays
unchanged. Conflicting gameplay profiles and input experiments still refuse
startup. In local mode there is no recording fallback when unbound.

Reference the matching injector assembly from a cooperating Unity component.
The owner supplies the exact injector instance and selects the local player.
Bind on the Unity thread after startup, outside render or input callbacks.
The receiver and its `OpenXRLocalInput` must be enabled on the same GameObject.
A peer on another object cannot use that connection. Do not register a remote
player or infer ownership from scene order.

~~~csharp
using UnityEngine;
using Ugevr;

public sealed class LocalControls : MonoBehaviour, IOpenXRLocalPlayer
{
    OpenXRLocalInput input;
    public OpenXRLocalEvent State { get; private set; }
    public int Released { get; private set; }

    public void Connect(Injector source)
    {
        if (input == null) input = gameObject.AddComponent<OpenXRLocalInput>();
        input.Bind(source, this);
    }

    public bool AcceptOpenXR(OpenXRLocalEvent next)
    {
        if (next.Phase == OpenXRLocalPhase.Sample && State.West && !next.West)
            ++Released;
        State = next;
        return true;
    }

    public void Disconnect()
    {
        if (input != null) input.Unbind();
    }

    void OnDisable() { Disconnect(); }
}
~~~

Call `Disconnect` before surrendering local ownership, including when the same
component remains enabled. A component can be bound while still waiting for
three fresh neutral pairs. Only `Admitted` opens delivery. Each later
`Sample` contains both sticks, trigger and button levels for one submitted
prediction. Compare levels for edges. Frame, generation, nanosecond display
time, profile and revocation epoch identify the source within this binding.

Focus loss, pause, disable, source revocation, replacement or stop ends the
binding. After admission the receiver must synchronously accept a final
`Cancelled` snapshot with zero controls and the last offered identity. Clear
held state even when disabled. Discard pending actions without firing a
release-only action. Unbinding inside a callback seals the connection at once
and defers cancellation until that callback returns. A refusal or exception
stops delivery. Failed cancellation blocks reuse of that host. A successor
needs an explicit new connection and fresh neutral admission.

## Offline evidence

Run `scripts/Test-OpenXRActionHost.ps1` and `scripts/Test-OpenXRActions.ps1`.
The host contract uses CPU WARP, scripted native input and Unity lifecycle
stand-ins. It tests an admitted component and a peer, mapped values, source
and recipient loss, cancellation versus normal release, stale disposal and
callback refusal. The injector also compiles against Unity references.
These checks do not establish live Unity callbacks, Input System delivery,
shipped game consumption or hardware support.

## Controlled component delivery

The [scripted Mono D3D11 player](https://github.com/JakeGreen2145/UGEVR/pull/360)
at `3ba5921` rendered eight stereo pairs. The selected component saw the same
held state in both eyes of pair five. Focus loss and restart produced one
neutral cancellation. The peer received no input, the component emitted no
ordinary release, and delivery stayed unbound through pair eight.

Independent replay matched 16 eye callbacks and 14 ordered markers. The
player drained at tick 10, all four graphics resources were destroyed, and
cleanup found no remaining processes from the run. The fixture used a
scripted source and a cooperating component. Game bindings, Unity Input
System delivery and physical controllers remain unverified.
