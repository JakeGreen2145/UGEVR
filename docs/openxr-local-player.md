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

## Split West into Select and Pause

The bound player can call `input.MapPauseSelect(this)` once before neutral
admission. This reserves the mapped West button (normally right primary on
Touch and Index) without requesting a system button. Both `MapDpad` and
`MapVector` reject sharing West with this gesture in either configuration
order. A South shift can run independently while West is held. Without
this call, the existing West mapping remains unchanged.

Read `next.MenuAction` once per accepted sample. Releasing before one
second emits `OpenXRLocalMenuAction.Select`. The first sample at or after
one second emits `Pause`, including a release at the threshold. Holding
longer or releasing afterward emits nothing more. Both are single-sample
commands. West is suppressed, Start is unchanged and no SDK button is
synthesized.

Timing uses predicted display timestamps in nanoseconds. A gap over 200 ms,
invalid or non-increasing time, or a changed generation, epoch or profile
discards the pending gesture. A held button must come up before a new press.
Cancellation emits neither command. Explicitly opt in again on a new binding.
This maps input for a cooperative recipient. The game decides how to handle
the commands. The `-ConfirmOnly` tests use synthetic Touch and Index pairs,
without a running game.

## Choose independent OpenXR stick deadzones

Immediately after binding the selected player, before the first paired
sample, choose one radius for Move and one for Look.

~~~csharp
input.MapStickDeadzones(this, move: 0.125f, look: 0.5f);
~~~

Both radii must be finite and between 0.1 and 0.8 inclusive. Each applies
to the length of its logical stick after hand selection. At or inside the
radius the stick is neutral. Outside, the remaining range scales linearly
to unit length while preserving direction. The same radii govern all
three neutral admission samples. A held stick above either radius interrupts
admission. Configure before sampling so a new radius cannot reclassify
earlier drift.

Each new binding defaults to 0.2 on both sticks. A peer, a second selection
or a cached gamepad binding cannot change the radii. Cached gamepad values
are already normalized by their owner. The recording route keeps its
existing defaults. Synthetic checks cover each boundary and new ownership.
Live game response remains unverified.

## Map a digital Confirm action

After binding and selecting the input source, the selected component can
choose one Confirm control on the Unity thread before neutral admission.

~~~csharp
input.MapConfirm(this, OpenXRLocalConfirmSource.RightTrigger);
~~~

With `RightTrigger`, pressure at or above 0.8 presses Confirm. Pressure below
0.6 releases it. Another press requires a return to 0.02 or less first.
The existing mapper still supplies proportional `Trigger` and applies its
stick deadzones. For a paired gamepad with a South button and no pressure
axis, explicitly select `OpenXRLocalConfirmSource.SouthButton` instead.
This follows `South` directly and never manufactures pressure.

To choose different digital thresholds, use this call in place of
`MapConfirm` before admission.

~~~csharp
input.MapTriggerConfirm(this, pressAt: 0.625, releaseBelow: 0.375);
~~~

In this example, 0.625 presses Confirm. A held press stays active at 0.375
and releases below it. After release, pressure must return to 0.02 or less
before another press. The receiver still gets the same proportional
`Trigger` values. These thresholds affect only local Confirm.

Both values must be finite and satisfy
`0.02 < releaseBelow < pressAt <= 1`. Invalid values leave the existing
selection unchanged. A binding can have only one Confirm mapping across
button, trigger and vector choices. Replacement bindings start unmapped.
Calling `MapConfirm` with `RightTrigger` on a new binding uses the original
0.8 and 0.6 thresholds.

Read `next.ConfirmSource` and `next.Confirm` in `AcceptOpenXR`. Count a press
only on a `Sample` that changes Confirm from false to true. Use Confirm once
for that game action, since the underlying controls remain available.
`Cancelled` clears Confirm without a release action. A source switch or new
binding starts with `None` and Confirm false. A peer, duplicate selection,
unsupported choice or change after admission is refused.

Run `powershell -NoProfile -File scripts/Test-OpenXRActionHost.ps1 -ConfirmOnly`
for managed synthetic Touch and Index pairs and a button-only cached gamepad.
The latter is a cooperative input fallback within the existing host. It
does not add an OpenXR interaction profile or bypass paired tracking.
The SDK action bridge continues to publish the original controls. Live
device bindings and shipped game consumption remain unverified.

## Shift a stick to a four-way D-pad

After selecting the source and before admission, the bound player can
reserve West or South as a modifier for either Move or Look. For example,
to keep moving while using the look stick for directions, call

~~~csharp
input.MapDpad(this, OpenXRLocalStick.Look, OpenXRLocalModifier.West);
~~~

Read `next.Dpad` as a level (None, Up, Right, Down or Left). Compare
successive samples for edges. While `DpadShifted` is true the selected
stick and modifier are suppressed, including in the existing observed
controls. Other controls keep their values. The SDK has no new direction
field. South cannot serve as both Confirm and the modifier.

The gate uses the already mapped axes. The paired mapper applies the
selected radius once. Cached gamepad values are already normalized. A
cardinal requires at least 0.8 on one axis and at most 0.25 on the other.
Diagonals produce no direction. Holding requires at least 0.6 in the same
direction with the same cross-axis limit. After a release or reversal,
both axes must return to center (absolute values below 0.001) to rearm.
Pressing the modifier during existing movement also requires centering.
Releasing the modifier first suppresses the stick through the center sample.

Cancellation clears the shift without a release action. Each binding starts
unmapped. Repeated or late configuration is refused. The `-ConfirmOnly`
managed suite also covers these direction and deadzone boundaries with
synthetic inputs. This does not add device discovery or gesture detection.

## Map one modified stick direction to an action

After binding and before neutral admission, the selected player can reserve
one stick and modifier for a single association. For example, hold West and
push Move right to confirm.

~~~csharp
input.MapVector(this, OpenXRLocalStick.Move, OpenXRLocalModifier.West,
                OpenXRLocalDirection.Right, OpenXRLocalVectorOutput.Confirm);
~~~

Choose Move or Look, West or South, and one cardinal direction. Select
`Confirm` or one of `DpadUp`, `DpadRight`, `DpadDown`, `DpadLeft` as the
output. The output direction can differ from the input. In the example,
`ConfirmSource` is `StickDirection`, `Confirm` carries the held level and
`Dpad` stays `None`. For a D-pad output read the remapped level in `Dpad`.
All other directions produce no shifted action. Unrelated controls retain
their values.

This uses the same thresholds, centering and `DpadShifted` suppression as
the four-way shift above. Release the modifier first and the output clears
immediately, but movement stays suppressed through the center sample.
A wrong cardinal also requires centering before another direction can fire.
Count edges on samples only. Cancellation clears the held output without
an ordinary release. Configure each replacement binding explicitly.

Only one shift is allowed per binding. A Confirm association excludes
`MapConfirm` in either configuration order. A D-pad association can coexist
with a separate Confirm control if it leaves the modifier free. These are
cooperative local game mappings. They do not edit OpenXR suggestions or
extend the SDK observer. The `-ConfirmOnly` contract uses synthetic Touch
and Index pairs. Live game consumption remains unverified.

## Explicit local source handoff

`Bind` still selects the paired OpenXR mapper. A cooperating player that
already owns a gamepad can also implement `IOpenXRLocalGamepad`. Supply a
value copy of the player's cached `OwnedDualPadState` from its normal input
phase. The player is responsible for exclusive local pairing and for
preventing a second delivery path to gameplay.

~~~csharp
// Members of the same MonoBehaviour that implements IOpenXRLocalPlayer.
LocalGamepadSample cached;
bool available;

public void CacheGamepad(int pairedDeviceId, ulong sequence, OwnedDualPadState state)
{
    cached = new LocalGamepadSample {
        DeviceId = pairedDeviceId, Sequence = sequence,
        UnityFrame = Time.frameCount, State = state
    };
    available = true;
}

public bool TryGetLocalGamepad(out LocalGamepadSample sample)
{
    sample = cached;
    return available;
}

public void ChooseGamepad(int pairedDeviceId) { input.SelectGamepad(this, pairedDeviceId); }
public void ChooseOpenXR() { input.SelectOpenXR(this); }
public void LoseOwnership() { available = false; input.Unbind(); }
~~~

Call the selection methods only on a deliberate change on the main thread,
outside the pump and input callbacks. Only the bound receiver may switch.
Selecting the same source twice is an error. Changing devices requires a
new selection with the new positive device ID. Call `LoseOwnership` before
device removal or reassignment, even during a pause in stereo
submissions. Never restamp a previous reading or update input in the getter.

The old source loses authority before its cancellation callback. A failed
cancellation blocks takeover. The selection frame is skipped and the next
source must provide three fresh neutral samples. A held gamepad resets the
count. Once admitted, each submitted stereo pair uses at most one cached
gamepad reading in that Unity frame. The device must be added and enabled.
Sticks must be in [-1, 1] and the trigger in [0, 1]. The producer must
advance a positive sequence for each fresh reading, even at rest.
Missing, stale, malformed or mismatched readings revoke the binding without
falling back. The OpenXR session still supplies timing and ownership checks.

Use `OpenXRLocalEvent.Source` to distinguish the controls. Generation, frame,
display time, profile and epoch identify the scheduling OpenXR pair.
`DeviceId` and `GamepadSequence` identify the selected gamepad sample and are
zero for OpenXR. Cancellation retains the last delivered identity. The
component ignores the pad's `Current` flag and never reads a global device.

### Opt-in idle handback

A player that wants automatic handback can call
`input.TryHandBackToGamepad(this, pairedDeviceId)` on the main thread after
the pump each frame while its own paired gamepad is available. The call
returns true only when it switches. Configure the new binding before the
next pump. Without this call, selection stays manual.

One second of continuous neutral OpenXR samples qualifies. The interval uses
predicted display time, starting at neutral admission or the first rest
sample after activity. Every mapped axis must be exactly zero and every
button up, including controls reserved by modifiers. A gap over 200 ms,
non-increasing time or frame, or changed generation, profile or epoch resets
the interval. A frame without a fresh submission cannot trigger a switch.
The method never samples the prospective gamepad.

Use `SelectOpenXR(this)` on a deliberate return request. Both directions
cancel the previous binding and require fresh neutral admission. Missing
gamepad input revokes the binding. It never triggers an automatic return.
The offline Touch and Index contracts cover idle timing, interrupted rest,
held takeover and loss. Actual game input and Unity callback timing remain
unverified.

## Menu capture

The cooperating UI can block local gameplay input for the lifetime of a
menu. Call `CaptureLocalInputForMenu()` on the exact local injector on the
Unity thread before the menu takes ownership. Keep the returned handle until
the menu closes. Each overlay needs its own handle. This also works before
the first player binds.

~~~csharp
System.IDisposable menu;

void OpenMenu(Injector source)
{
    if (menu == null) menu = source.CaptureLocalInputForMenu();
}

void CloseMenu()
{
    if (menu == null) return;
    menu.Dispose();
    menu = null;
}
~~~

Capture immediately seals the binding for both input sources. An admitted
player gets one neutral cancellation, deferred until its current callback
returns if necessary. A pending sample cannot reach the player. A refused
cancellation blocks reuse. Other players cannot bind during capture, even
across session replacement on that injector. The recording route refuses
menu capture.

Release each handle on the Unity thread, including when its menu is destroyed.
Repeated disposal is harmless. The last release permits a new explicit
`Bind` and, if desired, gamepad selection. It never restores the old binding.
The release frame cannot contribute to the three fresh neutral samples.
Discard the player's cached gamepad state on cancellation. Menu navigation
and input outside this cooperating injector remain the game's responsibility.

## Two-stick receiver trace

Run `powershell -NoProfile -File scripts/Test-OpenXRActionHost.ps1 -ConfirmOnly`
to trace the cooperative receiver with synthetic Touch and Index pairs.
The trace uses the default 0.2 radius and exercises both normal and mirrored
mapper assignments. Each accepted sample logs Move and Look together.

Both sticks reach each signed axis extreme. With simultaneous inputs of
(0.3, 0.4) and (-1, 0.75), the expected outputs are (0.225, 0.3) and
(-0.8, 0.6) respectively. Each stick clips independently to the unit
circle. A repeated diagonal stays held, either stick can return to rest
independently, and finally all four axes must equal zero before cancellation.
The trace checks the managed receiver only. It does not exercise a game
or expose a new handedness setting.

## Offline evidence

Run `scripts/Test-OpenXRActionHost.ps1` and `scripts/Test-OpenXRActions.ps1`.
The host contract uses CPU WARP, scripted native input and Unity lifecycle
stand-ins. It tests an admitted component and a peer, mapped values, source
and recipient loss, cancellation versus normal release, stale disposal and
callback refusal. The injector also compiles against Unity references.
These checks do not establish live Unity callbacks, Input System delivery,
shipped game consumption or hardware support.

The source-switch cases use supplied software snapshots. They cover both
directions, neutral interruption, stale and duplicate readings, peer refusal,
ordinary release versus cancellation and failure to acknowledge cancellation.
Live handoff in Unity or a shipped game, physical input, automatic takeover
and Steam Input remain unverified. Existing competing-device restrictions
in the [gameplay adapters](gameplay-input.md) still apply.

Offline menu checks cover nested holds, wrong-thread release, capture during
a callback or a pending pair, cancellation refusal and fresh readmission.
The earlier controlled player result below did not exercise menu capture.

## Record cooperative feedback in software

After binding or selecting a source, the selected component can opt in once
with `feedback = input.RecordFeedback(this)` on the Unity thread. Store the
returned `OpenXRLocalFeedback` for that selection. Inside `AcceptOpenXR`
the component may answer a `Sample` with its own two motor values.

~~~csharp
if (next.Phase == OpenXRLocalPhase.Sample && next.West && !State.West)
    feedback.TryRumble(this, next, 0.25f, 0.75f);
~~~

A true return stages one reply to the current sample. Both the exact receiver
and the current event are required, including the selected source and device.
Peer, stale, duplicate, off-thread, nonfinite and out-of-callback requests
return false. Admission and cancellation cannot request feedback. The
recorder commits only after the player accepts and remains eligible.

Read `Left` (low motor, 80 Hz) and `Right` (high motor, 160 Hz) on the
Unity thread. Each snapshot reports intensity and pulse and explicit stop
counts. Positive values clamp at one and replace that hand's pulse for
100 ms. Nonpositive values stop only an active hand. Expiry needs no update
and does not count as an explicit stop. Menu capture, source change, unbind
or detected ownership loss discards staged work and stops both active hands
before cancellation. A new binding needs its own opt-in and neutral admission.

The sealed recorder has no device backend. `ActuatorAvailable` is always
false. This tests cooperative replies and software timing only, including
cached gamepad input. It does not intercept game rumble commands or establish
Unity gameplay, runtime origin readiness or physical vibration.

### Filter commands addressed to a source

Use the three-argument `RecordFeedback` when one component receives motor
commands for multiple slots. Choose the expected destination after selecting
input. Use `OpenXRLocalSource.OpenXR` with ID zero for the paired mapper,
or `OpenXRLocalSource.Gamepad` with the selected positive device ID.

~~~csharp
// After input.SelectGamepad(this, pairedDeviceId)
feedback = input.RecordFeedback(this, OpenXRLocalSource.Gamepad, pairedDeviceId);

// During AcceptOpenXR, with the originating command's own address
var result = feedback.StageRumble(this, next, commandSource, commandDeviceId, low, high);
~~~

Registration rejects a mismatched address. In this mode the unaddressed
`TryRumble` always returns false. A current callback gets `WrongSource` for
a mismatched command and `Unsupported` for nonfinite levels on the correct
source. Neither consumes the offer, stops a hand or renews a deadline.
`Refused` covers a stale or duplicate offer, peer or wrong thread. Only
`Staged` can commit after callback acceptance. The same clamps, frequencies
and duration apply to both registration modes.

The adapter must supply the real command address, discard pending commands
on cancellation and register again on handoff. Copying the current input
address onto an unrelated command defeats filtering. This cooperative API
does not authenticate the game or discover which device originated a command.
The software test switches from slot 42 to 43 and back, reuses frame and
sequence numbers, and checks independent low, high and mixed pulses.

### Consume feedback with a software host

The selected player can give one local host a software output for the left
hand, right hand or both. Open it on the binding thread outside callbacks.
An empty or unknown hand mask, a peer or a second host is refused.

~~~csharp
var host = feedback.OpenSoftwareHost(this, OpenXRLocalHands.Right);
// On the same thread after delivery, for example in a later update
if (host.TryConsume())
{
    var right = host.Right;
    var skipped = host.LastUnassigned;
}
// When this consumer no longer owns the output
host.Dispose();
~~~

`TryConsume` reads the latest committed reply once. Attaching skips prior
replies. Multiple writes before a read replace each other. A true result
means the host consumed a reply, even if it was silent or expired. The two
software outputs retain the original deadline. Reading after 90 ms leaves
at most 10 ms, and an expired pulse never starts. `LastUnassigned` identifies
live requests skipped on that read. The host never redirects them to the
other hand. `ActuatorAvailable` is always false, including on assigned hands.

Zero commands stop the corresponding output immediately. Disposing the host
stops both outputs while leaving the recorder usable. Losing the selection
stops and closes both before the player's cancellation callback. Neither
the read-only SDK observer nor the normal recording path opens a host.

Run `powershell -NoProfile -File scripts/Test-OpenXRActionHost.ps1 -FeedbackOnly`
for the managed contract with a manual clock and fake outputs. This entry
does not build native code or create an XR session.

### Paired button-to-rumble trace

Run `powershell -NoProfile -File scripts/Test-OpenXRActionHost.ps1 -ConfirmOnly`
for the [cooperative player fixture](../tests/OpenXRLocalConfirmContract.cs).
It maps synthetic Touch and Index primary buttons through gameplay before
the player answers rising South and West edges with low and high motor
commands. These reactions belong to the fixture alone.

The software clock is independent of display time. The left pulse committed
at 10 ms and consumed at 35 ms expires at 110 ms. A right pulse at 120 ms
stops at 160 ms when only South rises. Both hands restart together at
200 ms and stop on ownership loss at 260 ms. The trace checks held inputs,
duplicate stereo delivery, a wrong source and both hand outputs before and
after cancellation. No Unity device commands, game rumble interception,
OpenVR origins or physical feedback are exercised.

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
