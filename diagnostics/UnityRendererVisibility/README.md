# Saved renderer visibility across separate passes

This private fixture exercises the [saved eye-color renderer rule](../../docs/renderer-scope.md#save-eye-color-visibility-for-an-explicit-profile-host)
on a disposable Built-in D3D11 Mono scene. Default invocation checks managed
references, the isolated controller profile and synthetic replay offline.
The editor and player paths are opt-in and have not been run.

## Controlled host boundary

The editor builder creates an empty scene named `Visibility` and supplies
the built-in `Unlit/Color` and `Standard` shaders as serialized references.
The project uses Gamma color space and Built-in D3D11. The disposable
player host calls `VisibilityPassProbe.Run` once on the Unity thread
with an empty capture directory and the reviewed game/build identity.
The scene and resources live until disposable process teardown. The
generated scene is the only route with a startup callback.

Before the player invocation, the runner builds and pins the real controller
in the temporary workspace and saves a profile visibility rule from a renderer selector for scene
`Visibility`, path `["Rig", "Body/Inner"]` and the built player's exact
assembly-qualified `MeshRenderer` type. The profile is bound to the actual
player assembly hash. The load delegate reads the controller record on every
check, and unsave uses the expected revision in the same isolated store.
The player holds verified read-share-only controller file handles across
each call. The fixture re-creates the approved root in the same scene and
starts a new explicit host. It does not launch a second process or
exercise scene-unload scheduling.

The eye pair is captured in one color-only borrow. The fixture owns the only
light and disables it before entering the borrow. Its state is restored in
`finally`, including after an incomplete eye pair. Each capture asserts
the expected light state before it renders. Both eyes have distinct clear
colors and projections. An ordinary lit camera observes a shadow
cast onto a ground receiver after restoration. A separate camera captures
object IDs with the fixture's unlit shader. The baseline, caster-off
sensitivity control and recovered shadow are separate captures. Non-color
paths refuse a nested borrow, and the fixture explicitly defers them until
restoration. An intentional draw exception leaves only the first eye in the
fault pair. Reload, stale approval and unsave are checked before ordinary
fallback draws. The player would also check enabled state, material reference
and shadow mode after restoration.

## Commands and routing scope

```powershell
python -B diagnostics/UnityRendererVisibility/run_fixture.py
python -B -m unittest diagnostics.UnityRendererVisibility.test_replay diagnostics.UnityRendererVisibility.test_run_fixture
python -B diagnostics/UnityRendererVisibility/replay.py PATH_TO_RETAINED_CAPTURES
python -B diagnostics/UnityRendererVisibility/run_fixture.py --replay PATH_TO_RETAINED_EVIDENCE
```

The pixel replay checks the images and ordered capture markers. The full
replay also verifies recorded source and binary pin inventory, captured file
hashes, controller context and the saved/unsaved profile records. Neither
command launches Unity or rewrites evidence. Synthetic receipt inputs test
replay independently of the actual player.

For a separately authorized exclusive validator only:

```powershell
python -B diagnostics/UnityRendererVisibility/run_fixture.py --build-player --evidence PATH_TO_NEW_BUILD_EVIDENCE
python -B diagnostics/UnityRendererVisibility/run_fixture.py --run-player --evidence PATH_TO_NEW_RUN_EVIDENCE
```

`--build-player` verifies one private editor build without starting a player.
`--run-player` builds and runs the player once, checks the full candidate
receipt while the workspace still exists, then cleans up and publishes
the success receipt by atomic rename. It does not consume
outputs from a separate editor command. The editor limit is 240 seconds,
the player limit is 60 seconds, and direct in-player controller calls have
a 10-second limit. A failed invocation stops the workflow and retains the
workspace without a success receipt. This includes a zero-exit player whose
completion marker or retained evidence fails verification. The runner checks known competing process names and command
lines referring to its workspace before launch and before successful
cleanup. Those checks and direct-child timeout handling do not establish
descendant cleanup in a failed run. Cleanup and lease decisions remain
with the exclusive validator.

The verifier expects the exact ordered status and image markers and a closed
inventory of 160×120 bottom-up RGB24 files. Eye checks compare the baseline
with only the chosen body rectangle cleared and check independent camera
identity and sibling pixels. The receiver check requires a selected shadow
and a measurable brightness increase when its caster is turned off. The
separate lit-control patch must remain unchanged. Post-color and post-fault
shadow and ID captures must equal their corresponding baselines. Synthetic
tests exercise missing captures, swapped eyes, sibling changes, failed
shadow sensitivity, changed additional output, and an incorrectly accepted
fault pair. Synthetic success does not establish Unity output.

Stage and classify these routes separately. The default command and both
replays are repository-only. The opt-in editor build uses the Unity editor,
and the opt-in player uses desktop D3D11. A future run also needs
independently verified source, profile, shader and binary pins, capture hashes
and cleanup evidence. No live run or deployment is authorized by this source.

This fixture excludes engine paths with shadow or additional work inseparable
from the eye-color draw. It does not qualify those paths, other rendering
pipelines or shipped games.
