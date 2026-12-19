# Save and unsave a typed probe anchor reference

A controlled Unity host can bind one MeshRenderer's probe anchor to a built-in
Transform. This changes where Unity samples light or reflection probes for
that renderer. The two selections are literal scene paths. The file contains
no Unity objects, addresses, runtime IDs, caller-supplied member names, or
arbitrary property values. [Unity probe anchor](https://docs.unity.cn/2019.3/Documentation/ScriptReference/Renderer-probeAnchor.html)

Export an [approved browser snapshot](object-authoring.md) and select a
MeshRenderer and a Transform from the same scene. Use the exact game ID and
build SHA-256 from the reviewed host. Save this version 1 YAML proposal as
`probe-anchor.yaml`, replacing the example identity and paths. Each path
starts at an explicitly approved root. A slash inside a quoted segment is
part of its name.

```yaml
schema_version: "1"
kind: "mesh_probe_anchor"
game_id: "steam:383870"
build_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
revision: "0"
scene_name: "Room"
renderer_path_count: "2"
renderer_path_0: "Rig"
renderer_path_1: "Lantern"
anchor_path_count: "2"
anchor_path_0: "Rig"
anchor_path_1: "Anchor/Left"
```

```powershell
$identity = @('--storage-root', $root, '--game-id', $game, '--build-sha256', $build)
UGEVR selector reference save @identity --input probe-anchor.yaml
UGEVR selector reference load @identity
UGEVR selector reference unsave @identity --expected-revision 1
```

The initial save expects revision zero and returns revision one. To edit, use
the current revision in the proposal. Unsave requires the current saved
revision and leaves a higher revision with `removed: "true"`. To save again,
use that revision in a new full proposal. Stale writes and wrong game or build
identity refuse. Each exact game and build has one probe-anchor record under
`personal/references/<build>/mesh-probe-anchor.yaml`. Ordinary target
selectors, visual attachment rules, and calibration have separate storage.

The CLI writes the record offline. It cannot see either Unity object. The
controlled host loads the current mapping, decodes it with
`AuthoringReferenceRecord.Read`, and uses `AuthoringReferenceEdit` on the
Unity thread with the current game, running build hash, and a reader for that
same store. Explicitly enable it only when the host supports the typed Unity
member. Call `Preview` under the full approved roots. Report the result to
the author. `WrongType` means a path had one object but lacked the exact
component. `Missing`, `Ambiguous`, `Destroyed`, and `StaleIdentity` describe
refusals without a member write.

Display both selectors and the fixed member name before seeking approval.
Pass the exact preview to `Apply` only after approval, at the host's
synchronized Unity phase. Both handles and the current saved record are
checked again. An approval can execute once. The host serializes profile
edits and other writers across this synchronous operation. Reloading a
record or recreating a scene requires fresh preview and approval.

Unsave removes the saved intent for future applies. It does not write to
Unity or restore a live edit. If an edit is currently owned, call the separate
`Restore` operation with its original approval. Restore only writes when
the same renderer still holds the applied anchor. Retire the authoring session
on transitions that reuse indistinguishable object wrappers.

## Offline checks

Run `dotnet run --project tests/AuthoringOperations` for typed resolution,
wrong-type, duplicate, destroyed, stale scene, changed record, and guarded
restoration cases. Build the Release controller and run
`python -B -m unittest discover -s tests/Authoring -p test_references.py`
for isolated save, load, unsave, and revision conflicts. The host is opt-in.
These checks do not exercise a player or qualify probe rendering.
