# Saved renderer visibility across separate passes

This private fixture source exercises the [saved eye-color renderer rule](../../docs/renderer-scope.md#save-eye-color-visibility-for-an-explicit-profile-host)
on a Built-in D3D11 Mono scene. No launcher or automatic Unity callback is
included. The implementation has offline source and replay checks only.

## Controlled host boundary

A future separately authorized disposable host would create an empty scene
named `Visibility`, disable automatic cameras, and supply the built-in
`Unlit/Color` and `Standard` shaders as retained references. The project
must use Gamma color space and a fixed Built-in D3D11 configuration. Call
`VisibilityPassProbe.Run` once on the Unity thread with a new empty
capture directory, the shader references and the game/build identity of
the disposable profile. The scene and resources live until disposable
process teardown.

Before invocation, stage the real controller in a private pinned deployment
and save one profile visibility rule from a renderer selector for scene
`Visibility`, path `["Rig", "Body/Inner"]` and the built player's exact
assembly-qualified `MeshRenderer` type. Pin it to the built player hash.
The load delegate must load the real saved record each time. The unsave
delegate must use the expected visibility revision in the same isolated
store. The fixture re-creates the approved root in the same scene and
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

## Offline replay

```powershell
python -B -m unittest diagnostics.UnityRendererVisibility.test_replay
python -B diagnostics/UnityRendererVisibility/replay.py PATH_TO_RETAINED_CAPTURES
```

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

Replay checks image data and ordering. A future run also needs separately
verified source, profile, shader and binary pins, capture hashes and cleanup
evidence. No live run or deployment is requested by this source.

This fixture excludes engine paths with shadow or additional work inseparable
from the eye-color draw. It does not qualify those paths, other rendering
pipelines or shipped games.
