# Movement reference at paired input delivery

This is an internal opt-in for a game adaptation under [#47](https://github.com/JakeGreen2145/UGEVR/issues/47). No shipped profile activates it. With no conversion or with Game selected, both routes deliver the original filtered values without reading player state. Timed diagnostics ignore the policy.

## What the adaptation must establish

Device ownership alone cannot establish which player will consume input. Neither the [gamepad binding](../src/GamepadDiagnosticBinding.cs) nor the [Rewired adapter](../src/PublicOwnedRewiredInput.cs) proves exclusive routing to an identified local movement owner. Before enabling conversion, a named game adaptation must verify that routing through consumption, bind a stable local player object, distinguish gameplay from menus, and supply current body and tracked headings in a common calibrated basis. It must invalidate the sample on ownership, scene, tracking or basis loss. Do not infer authority from the current camera, gamepad or Rewired system player.

Attach [MovementConversion](../src/MovementConversion.cs) to the paired session feed. The provider must return the actual recipient by reference, current local status, context, runtime generation and the exact time of the input tick for which the headings were sampled. Never relabel a cached pose with a new tick. Yaw is in degrees within [-360, 360], positive toward the right. Missing headings are null. Gameplay requires body yaw and only the selected head, left hand or right hand yaw. Missing, invalid, stale or mismatched authority or a failed read neutralizes movement on that update. A verified local menu uses the original stick.

## Delivery and evidence

[Gamepad](../src/OpenVrDualGamepadDiagnostic.cs) and [Rewired](../src/RewiredFiveInputDiagnostic.cs) rotate the filtered left stick by selected yaw minus body yaw after gesture handling. A forward stick with a reference 90 degrees right of the body becomes rightward with the same magnitude. Rewired UI actions 17 and 18 keep the filtered original even when movement actions 29 and 30 change. Look, turn, trigger, buttons and game aim have no new writers.

Run the offline fixtures with `dotnet run --project tests/ManagedBoundary -- --movement` and `dotnet run --project tests/ManagedBoundary -- --gamepad`. They observe owned pad state after normal update and Rewired action readback after the callback. The checks establish values at delivery only. Queued events and callback state still follow existing release and expiry rules. No live player routing, accepted displacement, aim ray, tracking quality or comfort was measured.
