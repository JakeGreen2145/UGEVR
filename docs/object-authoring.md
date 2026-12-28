# Read-only Unity object authoring

## Select a camera object from the desktop

Add `--snapshot-camera true` to a controller launch with an explicit game profile or preset. The injector attempts one read on the Unity main thread when it first selects a camera, before borrowing it for the eye pair. Only that camera GameObject and its descendants are included. This can select a menu camera. It does not search parents, siblings or other scene roots.

The private session file `camera-objects.yaml` contains object names and component types. The injector never overwrites it. If it is absent, check the plugin log for `CAMERA_SNAPSHOT`. This optional diagnostic can stall that frame and must be excluded from normal performance comparisons. The controller clears inherited snapshot requests. Launches without the flag leave this feature off.

Use the matching game ID and executable hash from the launch receipt. The example assumes this is the first selection for that game and build. For replacements, use the revision from `selector load`.

```powershell
$build = (Get-FileHash 'C:\Games\Example.exe' -Algorithm SHA256).Hash.ToLowerInvariant()
UGEVR.Frontend select-object --snapshot C:\Sessions\example\camera-objects.yaml --game-id steam:383870 --build-sha256 $build --storage-root C:\Profiles --expected-revision 0
```

Use `--filter TEXT` to narrow the list. Type N for the next page. Choose a unique displayed row number and confirm with the exact SAVE phrase. Enter cancels. Rows with identical selectors remain ambiguous even when filtered. A save records a structural selection only. Every live use still requires fresh resolution in the approved scope and separate approval for any mutation.

The snapshot uses flow-style YAML with JSON arrays. The first row contains the tag `ugevr-objects-v1`, game ID and build SHA-256. Each following row contains scene name, component type (empty for a GameObject) and the literal path segments. Export refuses a partial scan or output over 2 MiB. A snapshot cannot authenticate its origin or establish live uniqueness. The console and launch environment have controlled offline tests. The camera snapshot launch itself still needs live validation.

## Host integration

Capture the actual Unity main Thread in a trusted Unity callback. After an explicit user opt-in, create one browser for the session. The host supplies the thread because this boundary cannot independently identify Unity's thread. Schedule synchronous calls there, outside temporary camera borrowing. Discard the browser on opt-out and create a new one for a new session.

```csharp
var browser = new AuthoringBrowser(unityMainThread, explicitlyEnabled: true);
AuthoringSelector[] rows;
if (browser.Browse(approvedRoots, out rows) == AuthoringStatus.Complete)
{
    // Present rows for selection. Never choose the first match automatically.
}
AuthoringHandle handle;
if (browser.Resolve(approvedRoots, savedSelector, out handle) == AuthoringStatus.Unique)
{
    // Recheck on each later use with the current approved scope.
    var status = browser.Validate(approvedRoots, handle);
}
```

Supply a stable array of approved GameObjects for each call, including every relevant root in the intended scope. Each root starts its own path. Descendants include inactive children. No parent, global registry or other scene is searched. Repeated roots can produce ambiguity. A GameObject row has a null ComponentType. Component rows identify cameras and game-specific player scripts by type. The host must supply player semantics. Reads use scene validity, load state and name, object name, transforms, attached components, Unity null checks and CLR type identity. No script property inspection, method invocation, value editing or tracing is provided.

## Inspect a pointed object in VR

On a supported controlled-panel route, a trusted host can pass its exact laser hit
and explicitly approved roots to `injector.OpenControlledAuthoringDetails(reader,
browser, approvedRoots, pointedObject, out details)` on the Unity thread. The
host owns the trigger edge and the exclusive panel pointer. The injector does
not discover a game pointer or cast across unapproved scene roots. See
[controlled panel input](recenter-panel.md) for the route, focus and ownership
requirements.

The Details panel shows the captured scene, literal path segments, component
types and structural binding limits. It pages through the identity and a bounded
component summary. The bitmap font renders uppercase and substitutes unsupported
glyphs. The returned snapshot retains exact names and component type strings.
Its revision is a sequence within this browser instance, not a saved selector,
script or gameplay binding revision. Opening this read-only view grants no
component execution or editing capability.
## Inspect the selected camera

Browsing lists camera component types. To compare candidate cameras before
choosing one, resolve a camera row in the complete approved scope and call
`browser.InspectCamera(approvedRoots, handle, out var info)` on the browser's
Unity thread. On `Complete`, present the selector, component-enabled and
object-active flags, orthographic flag, depth and layer culling mask. The two
flags can differ for an enabled component on an inactive object. These are
observations of one camera, independent of whether it actually renders a
frame or is the gameplay camera.

Inspection takes the exact handle from the opted-in browser. A replacement
requires a fresh resolution and a new inspection. Duplicate object paths
remain ambiguous even when only one holds a camera. Non-camera handles
return `UnsupportedComponent`. All refusals, including a scope overflow or
engine read failure, return no observation. The bounded browser validates
the handle and the object path before reading the fixed, built-in Unity
properties. The observation contains no live component and grants no edit
approval. It does not change the desktop export schema or inspect scripts.

## Export the selected component's field declarations

For type investigation, resolve a component row and call
`browser.ExportComponentFields(approvedRoots, handle, explicitlyEnabled: true, out var yaml)`
on the Unity thread after the author opts into metadata export. The component
and its owner must still be unique and match the original handle. A
GameObject selection, ambiguity, replacement or destroyed component returns
no export. Write or display the result only after `Complete`. The browser
does not write files.

The first flow-style YAML row contains `ugevr-component-fields-v1`, the scene
name, the exact component type and literal path segments. Each subsequent
row contains a declared public instance field name and its assembly-qualified
type. Rows are sorted ordinally by their encoded text. Private, inherited
and static fields, properties, methods, attributes and field values are
outside this export. No game getter or method runs. An empty field list can
reflect stripping and does not prove absence of fields in the source.

The export accepts at most 64 field declarations, reuses the browser's
512-code-unit text limit, and caps the escaped output at 128 KiB. CLR
reflection returns one field array before the count check. An overflow or
unavailable metadata returns no partial rows. This path targets Mono with
available CLR metadata. It does not provide automatic event hooks or
IL2CPP/AOT coverage.

## Trace clicks on one selected uGUI button

For a Mono host with uGUI, compile
[`AuthoringButtonTrace.cs`](../adapters/UguiPointer/AuthoringButtonTrace.cs)
in the same assembly as the authoring browser and reference the host's
`UnityEngine.UI`. This optional source has no automatic installation.
Resolve a unique `Button` component, obtain explicit approval for that
button and trace duration, then call
`browser.StartButtonTrace(approvedRoots, handle, capacity, explicitlyEnabled: true, out var trace)`
on the actual Unity thread. The capacity is 1 to 128.

The trace listens to the button's existing public `onClick` instance.
Pointer, submit and direct invocation can all reach this event. A sample
does not identify which path caused it. The listener never invokes the
event, inspects its other listeners or polls component properties for event
data. `Read` copies the first accepted elapsed monotonic ticks and the
saturating dropped-event count. `AuthoringButtonTrace.TicksPerSecond`
provides the conversion to seconds. Later clicks cannot overwrite earlier
samples. Each callback and read rechecks the exact button and its owner
using the bounded browser, so this is for short diagnostic sessions.

The trace uses the approved roots supplied at start. Stop it before changing
scope, replacing the button event instance, unloading the host, or revoking
approval. Read any samples you want to keep before calling `Stop` on the
Unity thread. Stale, destroyed or ambiguous ownership ends capture and
removes only the trace listener. It never follows a replacement. If removal
fails, capture stays stopped and `NeedsCleanup` indicates that the host
must retain the token and finish removal. A failed start can return that
cleanup token if a partial subscription could not be removed.

## Saving and rediscovering a selection

The offline controller stores one explicitly selected row per game and build under `games/<game-id digest>/personal/selectors/<build-sha256>.yaml` in the specified profile store. It does not change profile settings, launch a player or grant permission to edit objects. The author supplies the approved row and build identity. The controller cannot verify the live scope, uniqueness or installed build.

Use `selector save --selector-role attachment` or `--selector-role mount`
when an attachment and a camera mount need different targets for the same
game and build. Use the same flag on `selector load`. Each role has its own
file and revision under `personal/selectors/<role>/<build>.yaml`. The
controller adds a `selector_role` field to the saved record. A revision in
one role cannot authorize an edit in another. The ordinary selector and
desktop selection workflow still use the original default file when the
flag is omitted. The role selects a stored record; live approval follows
fresh resolution in the appropriate scope.

Create a separate UTF-8 input file such as `selection.yaml`. Replace the example identity in both the file and commands. Version 1 uses a flat YAML mapping with double-quoted JSON strings for every value. Include every field, with consecutive zero-based path keys. Use an empty component string for a GameObject.

```yaml
schema_version: "1"
game_id: "steam:383870"
build_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
revision: "0"
scene_name: "Map"
path_count: "2"
path_0: "World"
path_1: "A/B"
component_type: ""
```

```powershell
$identity = @('--storage-root', 'C:\Profiles', '--game-id', 'steam:383870', '--build-sha256', ('a' * 64))
UGEVR selector save @identity --input selection.yaml
UGEVR selector load @identity
```

Both commands print the validated mapping. Start with revision zero for an absent file. For replacement, edit a copy of the loaded mapping and keep its revision. Save checks the current revision under a writer lock, increments it and publishes atomically. Missing selections on load, stale saves, mismatched identities, malformed files and unsupported fields return exit code 2. Save refuses to overwrite invalid stored data. Input and encoded output must each fit 64 KiB, including Unicode escapes.

For a trusted host, map `scene_name`, the ordered path strings and `component_type` (empty becomes null) to `new AuthoringSelector(sceneName, path, componentType)`. Path segments are literal names starting at the approved root. For components retain the exact assembly-qualified type string from Browse. Matching is case-sensitive and covers the entire tuple. Renames or assembly version changes can require reselection. The selector constructor rejects malformed or oversized input. No instance ID, runtime scene handle, address or sibling order is saved.

Resolve scans the entire supplied scope before issuing a handle. Missing and Ambiguous both return no handle. Validate checks the issuing browser, Unity destruction, current uniqueness, managed wrapper identity for root and target, and runtime scene identity. Stale covers moved, replaced and out-of-scope selections. Destroyed indicates an observed destroyed wrapper or null root. Supply newly approved roots after scene recreation or respawn and explicitly Resolve again. A handle cannot follow a replacement. If a pool repurposes the same live wrappers with identical metadata between observations, the host must retire the browser at that lifetime boundary. A structural selector alone cannot detect that change.

### Inspect a Transform or socket

With an enabled browser on the Unity thread, resolve the GameObject or its exact
built-in Transform component, then pass the handle and approved roots to
`InspectTransform`. A socket or bone is a Transform explicitly selected in
that hierarchy. A complete observation contains the selector, local and world
positions in Unity units, and local and world rotation quaternions. It is a copy
of the pose at inspection time. It grants no edit or attachment authority.

The inspector checks the exact target and, for a typed Transform, its unique
structural owner before reading pose fields. Moved, removed, ambiguous or
replaced targets need a fresh selection. The managed camera fixture checks
local and world observations against independent values as a parent moves
and rotates around different axes.

### Select a nearby object

An explicitly enabled Unity-thread host can call `AuthoringBrowser.ResolveNearby`
with its approved roots, the protected player root, a world-space center and a
positive radius in game units. It checks active object pivots inside that sphere.
Pass an exact assembly-qualified component type to narrow candidates, or null
to consider any active object. The player root and its descendants are excluded.
An overlapping approved root that would expose that subtree or one of its
ancestors causes refusal.

A unique result is a GameObject candidate. Display its selector and require
explicit approval before using the usual attachment path. Multiple nearby
matches or a duplicate selector elsewhere in the approved scope return
`Ambiguous` with no handle; narrow the query or resolve the hierarchy ambiguity.
The query uses bounded hierarchy traversal and explicit Unity fields. It does
not install a gameplay hook or require a physics query. The managed fixture
checks the spatial filter, stale replacement and scoped visual restoration
while leaving the player subtree untouched.

For collider geometry, call `PreviewNearbyCollider` instead. This checks for
sphere overlap using the closest point of an enabled, non-trigger BoxCollider,
SphereCollider or CapsuleCollider on an active object. It can find a surface
within reach even when the object's pivot is farther away. It uses the same
approved roots, protected player subtree and optional component filter. The
managed fixture supplies controlled closest points and does not exercise a
Unity physics scene.

Show the returned selector, then pass the exact preview and current approved
roots to `ConfirmNearbyCollider`. Confirmation is single-use and reruns the
bounded query. A moved-out surface, a second candidate, or a replacement
collider requires a new preview. Only successful confirmation returns an
object handle. Use its normal stale-handle validation when applying a later
visual operation.

Each collider query replaces the pending preview, including a query that
finds nothing. Call `CancelNearbyCollider` with the pending preview when the
host dismisses selection or changes scene. Old previews can neither confirm
nor cancel a newer result. Cancellation leaves previously confirmed object
handles subject to their usual lifetime and scope checks.

### Point and mount in a Mono session

Run `UGEVR live editor-enable --session-dir PATH --expected-run-id GUID`
while the Mono injector is rendering with OpenVR or OpenXR D3D11. The
OpenXR D3D12 host has no controller-action transport. Use the same
session arguments with the other `editor-*` commands. The editor uses the
active scene or the roots supplied by a registered authoring host.
It excludes the camera's player hierarchy, the injector hierarchy and hidden
helpers. The laser reaches up to 12 metres and checks up to 256 roots and
4,096 hierarchy entries.

- Choose an anchor with `editor-world`, `editor-left`, `editor-right` or
  `editor-head`. The right controller operates the laser, except for
  `editor-right`, which uses the left controller.
- Use `editor-translate`, `editor-rotate` or `editor-scale` to choose a tool.
  Aim at the target, hold grip, and move or turn the controller. In scale
  mode, work along the controller's forward axis. Release grip to commit.
- Press the trigger to select and pin the laser hit. `editor-pin` and
  `editor-unpin` act on the selection. `editor-clear-pins` empties the list.
  Pinning the same object twice uses one of the 16 slots.
- Use the application menu button, OpenXR primary or `editor-cancel` to discard
  a grab. `editor-status` reports the selected path and mounted object.
  `editor-disable` clears the session mount and removes the laser and axes.

The editor selects enabled renderer bounds and Canvas rectangles. A mount
is limited to a visual-only mesh or a root Canvas with supported built-in
UI components. The mount applies during stereo rendering, and the original
Unity transform is restored afterward. Each session holds one mount. It
expires when VR stops or the selected camera or scene changes.

### Export context and eye views

Use the same `UGEVR live` session arguments. Files stay under
`<session-dir>/agent-context/` and can include scene names and visible game
content. Treat them as local session data.

- `context-snapshot` updates `context.json`. Selection and pin changes also
  refresh it. Periodic updates run every two seconds while editing, while
  objects are pinned, during capture and for 30 seconds after a request.
- Write `scene-query-request.json` before `scene-query`. For example,
  `{"request_id":"1","name_contains":"gun","component_contains":"Renderer","radius_meters":4}`.
  Read the matching `request_id` in `scene-query-result.json`. A query visits
  up to 4,096 transforms and returns up to 100 objects. Use a returned
  `selector` as `inspect_selector` for more detail. The nearby list contains
  up to 48 active objects within 12 metres of the selection or camera.
- `capture-eyes` queues a submitted stereo pair. Wait for
  `captures/<id>/receipt.json` before opening `eye-0.png` and `eye-1.png`.
- `record-start` optionally reads `record-request.json`. Defaults are
  `{"max_seconds":5,"target_fps":4,"max_width":512,"stereo":true}`.
  Duration and sample rate each range from 1 to 10, width from 256 to 1,024.
  Set `stereo` to false for the left eye only. Clips need asynchronous GPU
  readback. Busy frames are skipped. Recording ends at the deadline, at 40
  frames or on `record-stop`. Wait for `recordings/<id>/manifest.json` to
  confirm which frames were written.
- The local overlay can atomically publish one action in `quick-action.json`,
  for example `{"action":"capture-eyes"}`. The injector consumes it once.
  Use `pick` to select and pin a laser hit, or an editor or capture operation.

## Limits and evidence

Each call accepts 1 to 32 roots, at most 512 object visits, 32 path segments, 2,048 attached components total and 512 UTF-16 code units per name or type. Unity returns all components of one object in a single array. The processing limit applies after that allocation. Overflows discard the whole scan. Missing scripts, invalid or unloaded scenes, unavailable metadata and engine read exceptions refuse discovery with Unavailable. No stripped or IL2CPP/AOT support is assumed.

Run `dotnet run --project tests/Authoring -c Release` for controlled checks against the small Unity stand-in. Build the controller with `dotnet build controller/UGEVR.Controller -c Release` and run `python tests/Authoring/test_selectors.py` for offline persistence checks. The regular Release managed build against each game's Managed directory checks API availability.
