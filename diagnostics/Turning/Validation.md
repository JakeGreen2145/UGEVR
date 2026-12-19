# Authored local turning

`sdk/turning/LocalTurning.cs` is an opt-in adapter for an authored movement owner. Compile it with the existing `TrackingMath` and `CameraOffset` sources. Keep one instance on the synchronous owning motor phase. Preserve a monotonic phase tick across recipient changes, or replace the instance when the phase clock is replaced.

Keep the existing game turn route until selection and local ownership are verified. Gate the game turn action with `LocalTurning.OwnsTurn` on the actual coupled recipient. While the adapter owns the action, route the post-filter axis to it once per owning phase and suppress the game's turn action for that recipient. Missing or invalid input in that phase produces no turn. Supply stable object tokens for the recipient and paired source, with a new admission generation whenever the binding is retired and reacquired. Stamp the sample at acquisition and use the actual elapsed time of the owning phase.

Smooth turning uses axis × radians per second × elapsed seconds. Snap fires at its engage threshold and rearms only on a fresh sample inside the neutral threshold. Both modes require fresh neutral after loss of tracking, binding, ownership or input freshness.

Implement `ITurnMotor` using the game's yaw and horizontal collision authority. Read the actual body transform and use one unchanged tracking sample for each composed HMD read within the transaction. The adapter requests the horizontal pivot that would return the HMD to its original world position, measures accepted movement, rebases roomscale, then reconciles the remaining HMD displacement in the tracking anchor. Accumulate that world correction through the host's anchor representation. Apply it once. If a motor callback fails, retire the binding and recover through the game's own movement state before allowing another turn.

When roomscale is present, the rebase callback must use the same phase tick and the post-turn basis with `Transition.Rebase` and publish the resulting roomscale view correction before the final HMD read. Invalidate cached head contact in that callback. Resample contact and composed head and hand poses after the adapter returns, then resolve aim and movement with actual body yaw. Serialize all motor writes on that same phase.

## Offline check

Run `dotnet run --project tests/Turning/Turning.csproj -c Release`. The synthetic consumer checks clear and blocked pivots, partial accepted yaw, independent body and HMD transforms, repeated smooth input, snap hysteresis, same-tick and old-tick refusal, neutral after loss and rebind, an untouched remote route and no next-phase roomscale sweep.

## Authored Unity fixture

The fixture targets Unity 2019.4.31f1, Windows x64, Mono. It stages an empty project, disables built-in VR, builds the authored scene, then runs a synthetic input sequence using an actual `CharacterController` for pivot sweeps. The editor and player both require batch mode and Null graphics. The scene has no camera, input device, XR loader or game dependencies.

Offline compilation against the installed editor references and independent replay controls run without Unity execution.

```powershell
dotnet build tests/Turning/UnityReferences/UnityReferences.csproj -c Release
python -B tests/Turning/test_verify.py
```

The receipt captures before/after transforms for the local body, composed HMD and remote body. Replay checks them against independent geometry. The clear 90-degree turn moves the capsule by (1, 0, 1). The blocked snap requests 180 degrees and the authored motor accepts 90. Its capsule must stop near the wall front at Z=.60 less the capsule radius of .25. The composed HMD must remain in place through both turns. A marker independently exercises head contact across invalidation and resampling. After removing the wall and marker, the held sample must produce no additional pivot and the actual roomscale adapter must report a stationary phase. The trace also checks game-default authority, remote refusal, duplicate and stale ticks, tracking and identity loss, invalid initial geometry and a fresh reverse snap.

Before the clear turn, the roomscale adapter accepts a .25-unit sweep along world X. Replay requires its view correction to change from (-.25, 0, 0) to (0, 0, .25) when rebased to the turned basis, then checks that the anchor moves by (-.25, 0, -.25) while the HMD stays fixed. Reconciling against the pre-rebase correction would produce a zero anchor delta and fail replay.

Run only after independent review of the exact fixture commit and separate authorization from the exclusive validation queue. Use the primary desktop and allow 120 seconds for editor build plus 15 seconds for the player.

```powershell
& ./diagnostics/Turning/Run-Headless.ps1 -ReviewedCommit 'FULL_REVIEWED_SHA'
```

Retain the reported evidence directory with source commit, build and player logs, process exit records, binary hashes, phase receipt and replay result. If a stage times out, preserve its process record and recover the owned process through the queue before continuing. Replay a retained receipt offline with `python -B diagnostics/Turning/verify.py <phases.jsonl>`. This fixture establishes a controlled cooperative motor route once it passes. Live game integration, SteamVR and physical acceptance require separate evidence.
