# Controlled Unity visual attachment (#50 and #51)

On Windows with Unity 2019.4.31f1, .NET 10 and Python 3, run
`python -B diagnostics/UnityAttachment/probe.py` from the repository root
for reference compilation, a temporary controller save/load and image
controls. Only the exclusive player worker should add `--run-player`.
This builds a fresh standalone Built-in D3D11 Mono scene and launches once.
The project and temporary selector store are removed. The printed evidence
folder retains the proposal, save and load responses, transfer, logs,
source and binary hashes, timings and bottom-up RGB24 images.
Use `--replay <folder>` to verify them without launching Unity. Replay
checks the recorded identities and pixels. It cannot reconstruct deleted
binaries or authenticate an untrusted receipt.

The fixture deliberately selects a GameObject path in the known scene.
The actual controller saves revision zero under a dedicated assigned ID and
the SHA-256 of the player's Assembly-CSharp.dll. Load must return revision
one with identical identity and path. A four-line transfer carries only
the validated scene, two literal path segments and revision into the player.
The fixed schema requires an empty component type. The Unity compiler
predates nullable annotations, so staging removes only the leading
`#nullable disable` line from AuthoringSelector.cs. Both hashes are recorded.

The production browser resolves Approved/Marker on the Unity thread under
one explicitly supplied root. The translated root contains a MeshFilter
and MeshRenderer leaf with a nonidentity local transform. A disabled
orthographic camera renders synchronously into a 320 by 240 ARGB32 target
at 40 pixels per world unit. The synthetic right-grip samples are supplied
by the fixture. A half-unit local X offset rotates with the pose.

| Capture | World center | Green pixels (x, y, width, height) |
| --- | --- | --- |
| Before, both restored images and replacement | (0, 0) | 140, 110, 40, 20 |
| Grip at (-2, -1), identity rotation | (-1.5, -1) | 80, 70, 40, 20 |
| Grip at (1.5, 1), 90 degrees about Z | (1.5, 1.5) | 210, 160, 20, 40 |

The player checks local position, rotation and both initial hasChanged
states, including restoration after a thrown callback. An identical
second leaf must make resolution ambiguous. Renaming and disabling the
original leaves a unique replacement but invalidates the old handle.
Neither the stale nor newly resolved handle can draw through the original
attachment. The replacement must retain its own transform.

## Observation

Run `unity-attachment-3c0951ea471045ba8e4666eec671dd5c` used main
`33ee88a` with the reviewed `b7e99a1` attachment. Build took 20.332 s,
player 6.373 s, exit 0. All six whole images matched exactly. In-process
replay took about 3 ms. Disposable copies with altered selection, transfer,
restoration, ambiguity, replacement or motion pixels failed replay.

- Assembly-CSharp.dll SHA-256 `978fe01666fc4c135747867398c98437dc3b7e178e463a139a6655c1d974c749`
- VisualAttachment.cs SHA-256 `2f8775214301af64c5bac84fa815ecf85750d236b52111268f32e113e7574944`
- UGEVR.Controller.dll SHA-256 `7bd0e90e035ca4f5e71dbe2e9e004f3139f7742ad1b942f781cd0970006c4860`

This establishes the controlled selector and synchronous render boundary.
In-game activation, tracking, live browser UI, calibration persistence,
stereo submission and hardware behavior remain separate.

## Stored attachment fixture v1

Run `python -B diagnostics/UnityAttachment/stored_probe.py` from the repository
root. The default command compiles against the Unity 2019.4.31f1 references
and builds the Release controller into a private deployment with isolated
build artifacts. It uses that deployment to save and review a selector, saves a RightGrip
rule and distinct RightGrip and RightAim calibrations, then passes the real
pinned resolve response to the host running against the Unity stand-in.

Only the exclusive player validator may add `--run-player`. That opt-in
builds a disposable Unity 2019.4.31f1 Built-in D3D11 Mono player, binds the
selector to the built Assembly-CSharp.dll hash, and runs one controlled scene
with explicit synthetic world poses. The player re-runs the pinned controller
resolve immediately before each admitted render. All writes use the dedicated
temporary fixture store. Each player invocation of the controller verifies
the deployment hashes and holds the files open read-only with Windows sharing
restricted to readers until the process exits. The offline check replaces
the DLL and dependency manifest in turn and verifies refusal before rendering.

| Image | Expected green rectangle (x, y, width, height) |
| --- | --- |
| Before, restored images and replacement | 140, 110, 40, 20 |
| First source pose with stored translation and quarter turn | 90, 60, 20, 40 |
| Rotated source with the same stored calibration | 200, 170, 40, 20 |

The player also checks XYZ and quaternion composition with rotations around
different axes, repeated and stale frames, duplicate targets, a moved scene
root, renewed approval of a replacement, restoration after a draw exception,
and refusals after a real rule edit and removal. The fixture asserts local
pose and the changed flag after cleanup. Run
`python -B diagnostics/UnityAttachment/stored_probe.py --replay <evidence-folder>`
to check the retained controller output, player markers and exact RGB images.
Player and graphics results require a successful authorized run.

## Stored attachment reset fixture v2

Compile and check the version 2 fixture offline with:

```powershell
python -B diagnostics/UnityAttachment/stored_probe.py --reset-v2
python -B -m unittest discover -s diagnostics/UnityAttachment -p test_stored_replay.py
```

Version 2 keeps the six version 1 captures and adds a reset sequence after
scene replacement, while the reviewed rule and both personal calibrations
are still current. It confirms a new live handle, previews a reset, and
changes the temporary offset. Confirmation of the old preview must refuse.
The temporary draw then shows that the later adjustment is still active.
After a fresh preview, the fixture changes the ordinary local pose and
confirms reset. The next frame uses the saved calibration. Reusing the
temporary frame refuses, and neither reset nor draw cleanup overwrites the
ordinary pose. The fixture also verifies cleanup after a subsequent throwing
draw and re-reads the pinned stored rule and independent aim calibration.

The camera is 320 by 240 with 40 pixels per world unit. The RGB24 oracle
compares the complete bottom-up image to these green rectangles on black.

| Capture | World center (x, y) | Green rectangle (x, y, width, height) |
| --- | --- | --- |
| `reset-adjusted` after stale reset refusal | (0, 1) | 140, 150, 40, 20 |
| `reset-baseline` after the ordinary pose edit | (0.75, -0.5) | 170, 90, 40, 20 |
| `reset-saved` after confirmed reset | (1, 0.75) | 190, 130, 20, 40 |
| `reset-restored` after the saved-calibration draw | (0.75, -0.5) | 170, 90, 40, 20 |
| `reset-fault-restored` after a throwing draw | (0.75, -0.5) | 170, 90, 40, 20 |

For the exclusive validator, after separate one-run authorization and
preflight, the command is
`python -B diagnostics/UnityAttachment/stored_probe.py --reset-v2 --run-player`.
Use the same version-agnostic `--replay <evidence-folder>` command afterward.
The receipt schema selects the image set and marker sequence. Version 2
requires all eleven images, the ordered reset markers, and matching
post-reset controller records. Version 1 still expects six images. The
original #239 run remains recorded as failed, and #324's retained replay
still describes the version 1 evidence only. No version 2 player run is
claimed by the offline checks.
## Cooperative detach and material ownership proposal

`AttachmentOwnershipProbe.Run` accepts an explicitly staged scene and has no
startup hook. Supply three distinct mesh-only leaves under approved roots,
three reviewed HMD attachment bindings with zero offsets, and existing
color-capable materials. Initially both material slots on each renderer
reference the same shared asset. The first two objects are the detach and
material targets. The third is the unrelated control.

The probe checks the applied world pose and restored local pose, confirms a
two-owner detach, and verifies that only the third draw remains active.
It then borrows one material slot on each selected renderer and makes an
intervening edit to an unowned slot. A partial draw fault must restore both
borrowed slots. A separate draw synchronously destroys the second selected
object and throws. The first renderer must restore, the destroyed renderer's
cleanup failure and original draw fault must both be reported, and the failed
material scope must refuse another draw. Asset colors and the control slots
must stay unchanged.

For managed stand-in observations, capture clean command stdout and run
`python -B tests/VisualAttachment/ownership_replay.py TRACE`. The standalone
reader requires six ordered observations and checks the draw masks, restored
slot counts, edit and control preservation, fault and retirement markers.
Run its negative controls with
`python -B -m unittest discover -s tests/VisualAttachment -p test_ownership_replay.py`.

A future disposable Unity host must supply exact scene objects and reviewed
bindings and use a synchronous destruction callback only on the staged
disposable target. Pin the build, source, scene inputs and retained trace,
require numeric zero exits and verify cleanup independently. The probe and
reader exercise scene state, without pixel evidence or a player launcher.
The managed stand-in provides no Unity destruction or player result.
