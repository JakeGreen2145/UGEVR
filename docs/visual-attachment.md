# Visual attachment

For temporary visibility or shadow changes on a selected renderer, use the
separate [renderer scope](renderer-scope.md).

The [controlled Unity player](../diagnostics/UnityAttachment/README.md) verified placement, rotation and restoration with synthetic poses and a controller-selected mesh. It supplied the selector and offset directly. Production activation and render hooks remain open for #51. The host must own an explicitly enabled AuthoringBrowser on the Unity main thread. Resolve a GameObject selector under approved roots and construct a VisualAttachment for that handle and one source (Hmd, LeftAim, LeftGrip, RightAim or RightGrip). Keep independent calibration per selection and source. The RigidPose offset contains XYZ in game world units along source-local axes and a local quaternion for all three rotational degrees of freedom.

For each synchronous render scope, call TryRender with the current browser and approved roots, the exact handle separately approved for visual use, a nonnegative render frame ID, a VisualAttachmentSample and a draw callback. The tracking owner must authenticate validity, source, session and freshness before setting Trusted. Supply the matching frame ID and a Unity world pose with origin, recentering and units already applied. Never substitute another hand or aim for grip. World position is the source position plus the source-rotated offset. World rotation is source times offset.

Approval requires host knowledge that gameplay does not consume this transform, including via external references or callbacks. The code also requires a childless MeshRenderer object with only Transform and optional MeshFilter alongside it. Ancestors up to the approved hierarchy root must have only Transform and that root must have no parent. This excludes scripts, physics, cameras, animation owners and unknown components along the path. Browser validation scans only supplied roots. On replacement, scene change or respawn, resolve again and renew approval. Retire the browser when pooling reuses indistinguishable wrappers.

False means no draw or mutation occurred. The host may then render normally. After admission the callback must draw synchronously without gameplay, reparenting, hierarchy edits or other transform writers. For a synchronized pair, wrap both draws together. Local position, local rotation and the changed flag are restored before return, including on draw failure. Apply, draw and cleanup exceptions propagate. Do not retry the draw on exception. A destroyed transform cannot be restored and cleanup never follows a replacement. A failed cleanup setter raises `VisualRestorationException` with the original operation error and each independent cleanup error. A failed pose restore leaves the transform marked changed if the flag setter succeeds. Stop using the scope on such failures. To detach, stop invoking it.

For an explicitly cooperative gameplay consumer, see the separate
[phase-owned transform scope](phase-owned-transform.md).

## Offline rule and personal calibration

Use `selector load` to review the saved target for the exact game and build. Only a GameObject selector (empty `component_type`) is eligible. Pass the revision you approved explicitly. Saving a rule records one visual source for that selection. It grants no runtime approval, stores no runtime IDs and never activates tracking or changes a session.

In PowerShell, set `$root`, `$game` and `$build` to the profile storage root, game ID and lowercase build SHA-256. This example assumes you reviewed selector revision 3 and have no prior rule or RightGrip calibration for it.

```powershell
$identity = @('--storage-root', $root, '--game-id', $game, '--build-sha256', $build)
UGEVR selector load @identity
$target = $identity + @('--selector-revision', '3')
UGEVR attachment save @target --expected-revision 0 --source RightGrip
UGEVR attachment save-calibration @target --source RightGrip --expected-revision 0 --offset-world '0.1,-0.02,0.3' --rotation-xyzw '0,0,0,1'
UGEVR attachment load @target
UGEVR attachment load-calibration @target --source RightGrip
UGEVR attachment remove @target --expected-revision 1
```

Use invariant decimal numbers. XYZ translations follow the source-local axes in game world units. Rotation is a local Unity quaternion in X,Y,Z,W order, with squared length within 0.000001 of one. Identity is `0,0,0,1`. All components must be finite and within the float range. The composition order is the same as for the render scope above.

Each write requires the current record's `revision` as `--expected-revision` (zero for first creation). The rule and each source's calibration advance independently. Removing a rule leaves a revision marker with `removed: "true"` and no source. Use the marker's revision from `load` to recreate the rule. Removal preserves every calibration. A missing record or refused operation returns exit code 2 with a YAML error.

The controller stores flat YAML under the game's `personal/attachments/<build>/<selector-revision>/` directory in `rule.yaml` and separate source files such as `RightGrip.yaml`. Each record binds the game, build, selector revision and a digest of the saved selector fields. A selector edit makes prior records inaccessible through these commands. Review the new selector before authoring fresh records. No automatic migration or cleanup occurs.

## Resolve an offline snapshot

Pin all three reviewed revisions for the exact game and build. For example, with selector 2, rule 1 and calibration 3, run this before removing the rule.

```powershell
UGEVR attachment resolve @identity --selector-revision 2 --rule-revision 1 --calibration-revision 3
```

The controller holds the selector writer lock across all three reads. The rule alone selects the source. Resolution accepts no source override and never substitutes a default pose. A missing record, removed rule, stale revision, identity mismatch, invalid record or unavailable lock returns exit code 2 with only an `error` string on stdout.

Exit code 0 returns one flat YAML mapping on stdout. All values are double-quoted strings. Read keys by name, with one `path_N` per segment from zero through `path_count` minus one. The following example shows the complete output for a two-segment GameObject selector.

```yaml
schema_version: "1"
game_id: "steam:383870"
build_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
scene_name: "Room"
path_count: "2"
path_0: "Mesh"
component_type: ""
path_1: "Handle"
kind: "visual_attachment_snapshot"
selector_revision: "2"
selector_sha256: "2b1b5e788316cf3b0f78f0c15221033f599bf44f4b21fe59ca40bac4d14fbb82"
rule_revision: "1"
calibration_revision: "3"
source: "RightGrip"
offset_world: "1.25,-2,0.003"
rotation_xyzw: "0.5,-0.5,0.5,0.5"
```

The snapshot describes the records at read time. It grants no permission and activates nothing. The host must still resolve the scene and path under approved roots, separately approve the live handle and validate tracking for each render scope as described above.

## Checks and limits

Build with `dotnet build controller/UGEVR.Controller -c Release` and run `python -m unittest discover -s tests/Authoring -p test_attachments.py` for offline attachment checks. Run `dotnet run --project tests/VisualAttachment -c Release` for controlled checks with a Unity stand-in. The two net35 reference builds check API compatibility only. No player, GPU, tracking runtime, gameplay behavior or physical device is qualified here. Session wiring, game-state attachments, mounts and material controls remain separate work.

## Controlled stored-rule host

The opt-in [stored attachment fixture](../diagnostics/UnityAttachment/README.md#stored-attachment-fixture-v1)
connects a real pinned controller response to `StoredVisualAttachment`. The
host checks the response against the reviewed game and build, GameObject
scene and path, selector, rule and calibration revisions, and rule source.
The controller validates record binding and selector digest. The host also
checks the calibration fields and requires the tracking owner to supply a
trusted source-matched world pose for the current, strictly increasing render
frame. Each new target needs separate approval of the exact handle returned
by `ResolveTarget` under the caller's approved roots.

The controlled caller owns the resolver and serializes profile edits with
each synchronous draw. Its resolver runs the exact pinned command against the
same store and returns successful stdout in the same representation, or null
on refusal. The controller lock covers its read. It is released before the
draw, so this contract requires the controlled caller to exclude concurrent
writers in that interval. The host retires after a changed or refused snapshot
or an exception. Scene changes and ambiguity refuse stale handles. The caller
can resolve and independently approve a replacement under a current scope.
The host reuses the synchronous visual render and restoration API. The fixture
uses a controller process per admitted scope for validation and has no
automatic startup or production render hook.

## Inspect and reattach after a scene change

Use `RebindingVisualAttachment` for an opt-in workflow that keeps live approval
in one place. Enable it with the same reviewed selector, rule, calibration and
current resolver as the controlled stored-rule host. On the Unity thread, call
`InspectTarget` under the full approved roots and show the result to the author.
`Missing` means the saved path has no match, `Ambiguous` means it has multiple
matches, and `Unique` offers one candidate for review. The offer is transient and
only the latest one can be confirmed.

After separate visual-only approval of that candidate, call `ConfirmTarget`.
It checks the current scope and saved snapshot before giving the candidate live
approval. A scene or target change between inspection and confirmation invalidates
the offer. Call `TryRender` with a new trusted source-matched sample each frame
only after confirmation. If it refuses with `Missing`, `Ambiguous`, `Destroyed`
or `Stale`, present that result and inspect again when ready. A later unique
result still requires explicit confirmation. `Unique` on a render refusal
means the target still matches but the pose or visual scope was refused.

Call `Detach` on the Unity thread outside the render scope to clear both a
pending offer and live approval. Detach keeps the saved rule and personal
calibration available. Call it on a known transition before pooling can reuse
an indistinguishable wrapper. Use the separate revision-checked
`attachment remove` command to remove the rule. A removed or changed saved
snapshot disables the current host on confirmation or the next eligible draw.
Review a new snapshot and create a new host to resume after that refusal.
Drawing still uses the existing visual-only scope, including its restoration
and retired-on-error behavior.

## Use a saved HMD rule with the software pose feed

The [profile attachment host](../sdk/examples/ProfileHmdVisualAttachment.cs)
is an optional Mono consumer of the existing [PoseClient v1 feed](../sdk/README.md).
Compile it with the existing [registration adapter](../sdk/examples/OpenVrPoseRegistration.cs)
the [calibration consumer](../sdk/examples/ProfileHmdCalibration.cs) and
the [saved startup settings](../sdk/examples/ProfileHmdStartup.cs), with
references to the injector and managed pose SDK. A new host is disabled.
It does not load a profile, start the feed, search scenes or register a
game callback by itself.

1. Explicitly select a build-bound profile with an approved GameObject
   selector, HMD rule and personal HMD calibration. Review the pinned
   controller resolve output. Create an `HmdAttachmentProfile` with the running
   game and build identity, exact revisions, selector, reviewed output and
   a resolver for the same profile. Serialize writes with this Unity-thread
   host. A changed record must yield a different snapshot or a refusal.
2. Call `Enable(profile, poseHost)` on the Unity thread after explicit
   opt-in. It checks the reviewed profile before registering with the
   existing pose host. Show the candidate from `InspectTarget` under the full
   approved roots and confirm that exact handle before rendering.
3. At the synchronous draw, pass the current roots, exact feed generation
   and frame, game anchor, initialized origin, world scale and tilt policy to
   `TryRender`. It uses a matching fresh head pose received after approval.
   `TryGetPendingFrame` returns its identity for the host's downstream draw.
   Skip that draw if the frame has been superseded or the host missed its phase.
   Both eye draws can run in the one callback. The host uses the usual
   tracking composition with zero eye offset and the saved source-local
   calibration. The visual scope restores the pose and changed flag.
4. Supply the new approved roots after a scene change. Inspect and approve
   again, then wait for a fresh pose. A feed generation change also requires
   renewed approval. Disable and recreate approval if a pool silently
   repurposes the same wrappers.
5. Call `Disable` outside the draw on the Unity thread. Capture stops
   before unregistration. Keep the host and retry teardown if the feed
   reports Busy. Revocation or a resolver or draw fault retires approval and
   makes the subscription inert. Call `Disable` to release it. The saved
   profile remains available for explicit re-enable and confirmation.

The v1 feed supplies HMD poses in tracking metres before recentering.
The draw phase must follow the exact callback used. An OpenXR notification
issued after submission cannot modify the already submitted frame. Hand
poses, automatic game activation and game scheduling are outside
this host’s scope.

### Save startup activation and smoothing

After explicit user approval, persist the string returned by
`ProfileHmdVisualAttachment.EncodeStartupSettings(profile, enabled, retention)`
in the trusted host's own profile settings. At host startup, load that string
and call `EnableSavedStartup(profile, saved, poseHost)` on the Unity thread.
An absent or disabled preference leaves the host stopped. An edited or
different reviewed controller snapshot requires a new saved opt-in. The host
still requires a fresh live target approval and a subsequent tracking sample.

Retention is the fraction of the previous successfully drawn tracking pose
kept on the next draw. Zero disables smoothing. Values below one blend
position and use normalized shortest-arc quaternion interpolation before
applying the current anchor, tracking origin and saved attachment calibration.
The first draw after approval uses the raw pose. A changed tracking generation,
invalid sample, renewed approval, or disable clears the smoothing history.
Calibration preview uses the raw pose for the exact frame so filter lag
does not become part of the saved source-local offset.

Disable the live host on the Unity thread outside a draw. The synchronous draw
already restored its borrowed pose before disable can complete. Save a disabled
preference separately to keep the next host stopped. Personal calibration and
the saved attachment rule remain available. The offline profile runner uses
the same disposable settings and controller store across two fresh managed
processes to verify this lifecycle.

To keep a separate mount anchor and attachment target, use
`--selector-role attachment` on selector save/load and each `attachment`
command for this profile, including resolution and a calibration save.
Named selectors, rules and calibrations have separate revisions and storage
from the ordinary selector. Pass `"attachment"` as the final argument to
the explicit `HmdAttachmentProfile` or `RebindingVisualAttachment`
overload. A named snapshot must carry the expected role. Detach or removal
in the attachment role does not remove or authorize the mount.

`dotnet run --project tests/VisualAttachment` uses the managed ABI callback
with synthetic poses. Run `python -B tests/VisualAttachment/run_profile_host.py`
for the same flow with a disposable controller store, real saves, resolved
snapshots and removal-based revocation. The fixture is managed-only.

## Preview and save a new HMD calibration

After live target approval, let the author position a separate alignment
guide and supply its desired world pose to `PreviewCalibration` with the exact
pending feed frame and the same tracking origin and camera anchor as the
draw. The method computes the source-local offset from the composed head
pose. Display the selected target, saved and proposed offsets, and the desired
world pose. Preview only describes the proposed alignment. It does not move
the attachment, consume the frame or touch the store.

Call `CancelCalibration` to discard the preview, or pass the exact latest
preview to `ConfirmCalibration` after explicit confirmation. If the target,
scene, feed generation or saved profile changed, discard the preview and
renew approval. A confirmation consumes the token before calling the
trusted writer. Use the pins on its `Profile` and submit the command below
against the same isolated or approved profile store. Pass arguments as
individual values.

```text
UGEVR attachment save-calibration --storage-root STORE --game-id GAME --build-sha256 BUILD --selector-revision SELECTOR_REVISION --source Hmd --rule-revision RULE_REVISION --expected-revision CALIBRATION_REVISION --offset-world OFFSET_WORLD --rotation-xyzw ROTATION_XYZW
```

`OffsetWorld` and `RotationXyzw` on the preview supply invariant decimal
values for the last two arguments. The controller checks the selector, active
rule and expected calibration revision together under its writer lock.
Only report success to the host when the command succeeds. The save keeps the
rule and writes the next HMD calibration revision. If the writer's result
is uncertain, reread the store before another attempt.

Stop the retired host with `Disable`, resolve the new revision, and use a
fresh binding and live confirmation. The same procedure after relaunch
restores the saved alignment. Recenter changes the tracking origin. The
next draw composes the unchanged source-local calibration under that new
origin, with no store write. The disposable profile fixture checks both
relaunch and recenter with independent expected transforms. The trusted host
owns alignment-guide input, preview presentation, and draw scheduling.

## Reset one live session adjustment

`SetSessionOffset` accepts an explicitly approved temporary pose for the
currently confirmed target. The position and quaternion replace the saved
offset for that live attachment only. Like the saved calibration, the pose
uses source-local axes and game world units. It is applied only inside the
usual visual render scope. The host must use the complete current approved
roots and call on the Unity thread outside a draw.

| Action | Scope |
| --- | --- |
| Reset a session adjustment | Use the reviewed saved calibration again and keep the selected target attached. |
| Detach | Stop applying the live rule and discard its temporary adjustment and approvals. |
| `attachment remove` | Remove the selected saved rule revision. Keep independent personal calibrations. |

For a host with several live owners, call
`RebindingVisualAttachment.PreviewDetach` with the explicitly selected
owners and display the returned target selectors. The preview accepts at
most 32 distinct, attached targets on the calling Unity thread. Confirm
the displayed preview once with `Confirm()`. If any included owner is
busy or its exact approval has changed, none are detached. Use `Cancel()`
on the Unity thread to invalidate the pending preview while leaving all
attachments active. A newer valid preview that shares any owner supersedes
the entire older preview. Successful confirmation clears the included live
approvals and session adjustments without writing transforms or saved
records. Unrelated owners keep rendering.

To remove saved state as well, separately review and run
`attachment remove` for each intended selector role and current rule
revision. These are individual writes with independent results. Stop and
review the current record if a removal refuses. The selector and personal
calibrations remain available after removal, and rules in other selector
roles retain their own revisions.

Call `PreviewReset` and show the target, current session offset and saved offset
from its result. `Missing` means the target has no temporary adjustment.
On explicit confirmation, pass the exact preview to `ConfirmReset`.
`Complete` means the temporary offset was cleared. A later adjustment,
new preview, detach or target confirmation invalidates an older preview.
Confirming the same live target preserves its adjustment.
Confirmation rechecks both the exact live target and the pinned saved snapshot.
A changed or removed snapshot ends the current live approval. It remains
available for separate review through the controller if it was only changed.

Reset writes neither a transform nor the store, and it preserves the frame
watermark. The next eligible draw uses the saved calibration and restores the
then-current game pose. Other targets and calibration sources are outside its
scope. The stand-in checks are included in
`dotnet run --project tests/VisualAttachment -c Release`.
