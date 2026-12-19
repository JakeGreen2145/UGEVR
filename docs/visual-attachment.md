# Visual attachment

The [controlled Unity player](../diagnostics/UnityAttachment/README.md) verified placement, rotation and restoration with synthetic poses and a controller-selected mesh. It supplied the selector and offset directly. Production activation and render hooks remain open for #51. The host must own an explicitly enabled AuthoringBrowser on the Unity main thread. Resolve a GameObject selector under approved roots and construct a VisualAttachment for that handle and one source (Hmd, LeftAim, LeftGrip, RightAim or RightGrip). Keep independent calibration per selection and source. The RigidPose offset contains XYZ in game world units along source-local axes and a local quaternion for all three rotational degrees of freedom.

For each synchronous render scope, call TryRender with the current browser and approved roots, the exact handle separately approved for visual use, a nonnegative render frame ID, a VisualAttachmentSample and a draw callback. The tracking owner must authenticate validity, source, session and freshness before setting Trusted. Supply the matching frame ID and a Unity world pose with origin, recentering and units already applied. Never substitute another hand or aim for grip. World position is the source position plus the source-rotated offset. World rotation is source times offset.

Approval requires host knowledge that gameplay does not consume this transform, including via external references or callbacks. The code also requires a childless MeshRenderer object with only Transform and optional MeshFilter alongside it. Ancestors up to the approved hierarchy root must have only Transform and that root must have no parent. This excludes scripts, physics, cameras, animation owners and unknown components along the path. Browser validation scans only supplied roots. On replacement, scene change or respawn, resolve again and renew approval. Retire the browser when pooling reuses indistinguishable wrappers.

False means no draw or mutation occurred. The host may then render normally. After admission the callback must draw synchronously without gameplay, reparenting, hierarchy edits or other transform writers. For a synchronized pair, wrap both draws together. Local position, local rotation and the changed flag are restored before return, including on draw failure. Apply, draw and cleanup exceptions propagate. Do not retry the draw on exception. A destroyed transform cannot be restored and cleanup never follows a replacement. A failed cleanup setter raises `VisualRestorationException` with the original operation error and each independent cleanup error. A failed pose restore leaves the transform marked changed if the flag setter succeeds. Stop using the scope on such failures. To detach, stop invoking it.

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

## Checks and limits

Build with `dotnet build controller/UGEVR.Controller -c Release` and run `python -m unittest discover -s tests/Authoring` for offline controller checks. Run `dotnet run --project tests/VisualAttachment -c Release` for controlled checks with a Unity stand-in. The two net35 reference builds check API compatibility only. No player, GPU, tracking runtime, gameplay behavior or physical device is qualified here. Session wiring, game-state attachments, mounts and material controls remain separate work.
