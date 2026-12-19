# Direct camera snapshot to desktop selection (#50)

Run `python -B diagnostics/UnityCameraSelection/probe.py` with the Windows
Unity 2019.4.31f1 editor, Python and .NET 10. It builds the Release desktop
tools and checks the Unity compilation and frontend flow with synthetic
rows. Only the exclusive player worker should add `--run-player`.
The runner uses a temporary assigned game ID and an isolated selector
store. It stages the production AuthoringBrowser and removes only the
unsupported nullable directive from the staged AuthoringSelector.

One controlled Built-in D3D11 player calls AuthoringBrowser.Snapshot
directly on the Unity main thread. It supplies one camera root and the
SHA-256 of Assembly-CSharp.dll. An unrelated subtree must be absent.
An inactive child named Lens/A must retain its slash as a literal path
segment. The second snapshot adds another child with the same name and
component type. No injected launch occurs. This leaves injector activation,
camera choice, automatic scheduling and publication in a game untested.

After player exit the runner pipes a cancellation and an explicit SAVE
confirmation to the real select-object command, then runs controller
selector load. A duplicate attempt uses the current revision so a stale
write cannot mask ambiguity. It must exit 2 before confirmation and leave
the loaded selector byte-identical. All generated profiles are disposable.

## Recorded check

Run `unity-selection-7a1bf0c27eb74881a8530969cf77f941` used the camera
selection code from 3abed25 on main 575e2b3. Unity built in 18.298 s and
ran in 5.426 s with exit 0. The unique snapshot contained six rows.
Confirmation of MeshRenderer row 6 saved revision 1. The duplicate
snapshot marked rows 6 and 9 ambiguous. Reload preserved revision 1.

- Player assembly SHA-256 `1679d6f069643464b4c61ed2c47fb7de2a7f684421e9e4290ddc70df30b6b804`
- Unique snapshot SHA-256 `c5692f7a739fff1fe112c34ec449e40e067507a66a2559caa526cdaa6fa123ae`
- Duplicate snapshot SHA-256 `0f683e8591734e827b829bb94af944ce6c88e8893b2d4928fb323ce5723f9b80`

Use `--replay <evidence-folder>` to rerun desktop selection on the two
retained snapshots without Unity. The desktop flow took 0.620 s with tools
already built. Replay verifies snapshot hashes, player receipts and saved
selector fields. The sameTools field compares current frontend and
controller binaries to the recorded hashes. Logs, CLI transcripts, load
responses and source fingerprints remain in the local evidence folder.
