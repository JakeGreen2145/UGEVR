# Authored local turning

`sdk/turning/LocalTurning.cs` is an opt-in adapter for an authored movement owner. Compile it with the existing `TrackingMath` and `CameraOffset` sources. Keep one instance on the synchronous owning motor phase. Preserve a monotonic phase tick across recipient changes, or replace the instance when the phase clock is replaced.

Keep the existing game turn route until selection and local ownership are verified. Gate the game turn action with `LocalTurning.OwnsTurn` on the actual coupled recipient. While the adapter owns the action, route the post-filter axis to it once per owning phase and suppress the game's turn action for that recipient. Missing or invalid input in that phase produces no turn. Supply stable object tokens for the recipient and paired source, with a new admission generation whenever the binding is retired and reacquired. Stamp the sample at acquisition and use the actual elapsed time of the owning phase.

Smooth turning uses axis × radians per second × elapsed seconds. Snap fires at its engage threshold and rearms only on a fresh sample inside the neutral threshold. Both modes require fresh neutral after loss of tracking, binding, ownership or input freshness.

Implement `ITurnMotor` using the game's yaw and horizontal collision authority. Read the actual body transform and use one unchanged tracking sample for each composed HMD read within the transaction. The adapter requests the horizontal pivot that would return the HMD to its original world position, measures accepted movement, rebases roomscale, then reconciles the remaining HMD displacement in the tracking anchor. Accumulate that world correction through the host's anchor representation. Apply it once. If a motor callback fails, retire the binding and recover through the game's own movement state before allowing another turn.

When roomscale is present, the rebase callback must use the same phase tick and the post-turn basis with `Transition.Rebase` and publish the resulting roomscale view correction before the final HMD read. Invalidate cached head contact in that callback. Resample contact and composed head and hand poses after the adapter returns, then resolve aim and movement with actual body yaw. Serialize all motor writes on that same phase.

## Offline check

Run `dotnet run --project tests/Turning/Turning.csproj -c Release`. The synthetic consumer checks clear and blocked pivots, partial accepted yaw, independent body and HMD transforms, repeated smooth input, snap hysteresis, same-tick and old-tick refusal, neutral after loss and rebind, an untouched remote route and no next-phase roomscale sweep.

## Controlled runtime follow-up

Use a dedicated authored local actor with scripted post-filter samples and an independent observer. In its owning phase, record the body transform, composed HMD world transform, turn authority, roomscale and contact before and after each turn. Run a clear pivot and a physically blocked pivot, then remove the obstruction and check that no rejected movement replays. Include a remote actor, duplicate and stale ticks, tracking loss and a source rebind with held input followed by neutral. Require stable HMD world position through accepted body yaw, collision-limited displacement, one yaw write per accepted phase, an unchanged remote actor, and no accepted turn until fresh neutral after loss. This follow-up requires separately queued authorization with the exact build and fixture. The offline consumer establishes no Unity, game, SteamVR or physical acceptance.
