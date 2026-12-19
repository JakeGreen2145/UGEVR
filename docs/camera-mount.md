# Opt-in object and bone camera mount

A controlled Unity host can compose a stereo viewpoint from a reviewed GameObject
or built-in Transform selector. A bone is a Transform explicitly selected under
the host's approved hierarchy. The mount reads the target's world position and
rotation on the Unity thread. It returns eye poses for the host to consume.
The default camera route requires no mount and continues to use its usual anchor.

## Author and review a saved mount

1. Export an opt-in browser snapshot under approved roots. Review the object or
   Transform and save the exact selection using the
   [object authoring workflow](object-authoring.md).
2. Run `UGEVR selector load --storage-root ROOT --game-id GAME --build-sha256 BUILD`.
   Review the exact build, scene, literal path, component and selector revision.
   The host supplies the running game ID and independently verified build SHA-256.
3. Save the mount with the matching selector revision. A new mount uses
   expected revision zero. For an update, load the saved mount and supply
   its current revision. For a bone, retain the exact assembly-qualified
   Transform type from the snapshot.

```text
UGEVR selector mount save --storage-root ROOT --game-id GAME --build-sha256 BUILD --selector-revision 3 --expected-revision 0 --offset-world 0,1.6,0.1 --rotation-xyzw 0,0,0,1
UGEVR selector mount load --storage-root ROOT --game-id GAME --build-sha256 BUILD
UGEVR selector mount unsave --storage-root ROOT --game-id GAME --build-sha256 BUILD --expected-revision 1
```

The controller copies the selected target while holding the selector writer
lease. It keeps one mount record per game and build under
`personal/mounts/<build>.yaml`. Its active output has the same version 1
format as an explicitly authored mount file in a trusted host's own storage.

To keep this mount independent of an attachment selector, add
`--selector-role mount` to the selector save/load and each
`selector mount` command. The role uses its own selector and saved mount
records under `personal/selectors/mount/` and `personal/mounts/mount/`.
Pass `"mount"` as the final argument to the explicit `CameraMount` overload
and use role-scoped readers. The runtime checks the role in both mappings.
Changing or removing that mount leaves the attachment and ordinary selectors
untouched. Existing calls without the role continue to use the default files.

```yaml
schema_version: "1"
kind: "camera_mount"
game_id: "steam:383870"
build_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
selector_revision: "3"
revision: "1"
scene_name: "Example"
path_count: "2"
path_0: "Rig"
path_1: "ViewAnchor"
component_type: ""
offset_world: "0,1.6,0.1"
rotation_xyzw: "0,0,0,1"
```

Offset XYZ uses game world units along the selected Transform's local axes.
The quaternion uses X,Y,Z,W order and must be unit length within the squared
length tolerance of 0.000001. This is a rigid calibration. Parent animation
affects the selected Transform's observed world pose. The calibration offset
rotates with that pose and does not inherit hierarchy scale. This record is
separate from hand attachments and from the personal camera preset.

## Attach, compose and detach

Construct `CameraMount` explicitly with the reviewed mappings, their expected
revisions, and current readers for that selector and mount record. Decode the
controller's string mapping and the saved mount with the host's trusted
protocol reader. Treat absent records and `removed: "true"` as unavailable
and return null from the current mount reader. A reloaded host starts
without approval even if the saved record is identical. The host owns the paths and
serializes edits with each synchronous composition. Keep Unity access on the
supplied main thread at a phase where the anchor animation and tracking sample
are complete.

Call `ResolveTarget` against the full approved roots. Approve the exact returned
handle before calling `TryAttach`. For each stereo frame, supply the matching
frame IDs and trusted head and eye calibration from the same sample. Both eyes
use the same observed anchor, local mount calibration, tracking origin, camera
preset, world scale and retain-game-tilt setting. `TryComposeStereo` publishes
both poses or neither. Its frame watermark rejects repeated and older admitted
frames. The host may continue its ordinary camera route when the mount refuses.
Apply a successful pair only within the host's usual scoped render path.

## Render with an approved camera

`TryRenderStereo` is an explicit render-only option for controlled hosts that
own a dedicated disabled camera. Separately resolve and approve the exact
Camera component through a browser scoped to that camera's approved roots.
Use a childless camera object with only its Camera and Transform. The camera
cannot also be the mount anchor. The host owns the eye targets, projection,
and synchronous draw callback. It must serialize camera work and keep
gameplay updates outside the draw.

Supply the approved anchor roots, camera browser, camera roots and exact
camera approval together with the same trusted sample used for
`TryComposeStereo`. The callback receives the approved camera and eye index
(zero then one). Both eyes use one sampled mount pose. Each temporary camera
pose uses the existing guarded local restoration before the next eye or
return. The mount never writes to the anchor. Restore leaves a conflicting
camera pose untouched and reports a cleanup failure, preserving a draw
exception if both fail.

False means no draw ran. Once any draw has run, an invalidated anchor or camera
throws and the host must discard the incomplete pair. A replaced object needs
fresh approval. A render or restoration exception clears live mount approval
and consumes the frame. Review the new live scope before trying again with a
fresh frame. The saved mount and calibration remain available.

Detach as part of an explicit route transition or whenever the mount should
stop contributing poses. Detach clears the live approval and needs no cleanup
writes to the target. Resolve and renew approval after scene replacement,
destroyed targets, or ambiguity. Unsave the controller mount separately
with its current revision. Unsave preserves the selector and personal
camera settings and leaves a higher revision with `removed: "true"`. The next
fresh composition retires the old host. Saving again requires that revision.
For an explicitly authored file outside the controller store, removal is
owned by the host that supplied the file path.
Changing the saved selector, rule or calibration also retires the host. Enable
a new host only after reviewing the new selection and mount.

## Offline evidence

Run `python -B tests/CameraMount/run.py`. This builds into disposable paths,
exports a browser snapshot against a Unity stand-in, saves and reloads the
selection through the real controller, and loads the authored mount record.
The persistence fixture also saves through the mount CLI, starts a fresh
managed host process with the same disposable store, and verifies relaunched
composition and fresh approval after scene replacement or respawn. It checks
missing and ambiguous paths, unsupported component types, and unsave without
removing the selection.

Run `python -B tests/CameraMount/run.py --selector-roles-only` for the standalone
named-role lifecycle fixture. The disposable controller store and fresh managed
host verify independent mount and attachment approvals. For each role the
fixture exercises missing and ambiguous paths, refuses approval from before
respawn, and resumes only after fresh approval while the other role stays
active. It also replaces both roots in one scene transition, rejects both old
approvals even while the wrappers survive, and renews the attachment and
mount separately while preserving their saved revisions. It checks saved
rule removal and selector isolation. The same
lifecycle runs in the full suite. These are managed stand-in scenarios.
The fixture checks independent positions and axes for both composed and
temporarily applied eye poses as the parent moves and turns about two axes.
The managed bone fixture starts from a third-person chase pose with a
scripted shake offset. The approved bone and head sample supply the
first-person eye views. Changing chase shake leaves the eye views unchanged,
while moving the head shifts both eyes. Each draw restores the current
shaken chase pose, including when the first eye throws.
It also checks stale camera and anchor approvals, partial camera setter and
draw failures, preserved foreign writes, and camera restoration.
The composition checks cover duplicate and stale tracking,
invalid eye input, destroyed and ambiguous anchors, scene and target
replacement, detach, saved removal, and selector and calibration changes.

On Windows, add `--unity-managed "PATH/Editor/Data/Managed"` to compile against
the Unity 2019.4 references. This is an opt-in composition boundary. Production
injector and camera-owner integration and live gameplay behavior need separate
validation.
