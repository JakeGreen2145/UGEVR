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
