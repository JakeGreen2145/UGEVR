# Controlled Built-in D3D11 matched depth

The opt-in diagnostic capture uses two dedicated, disabled forward cameras with
single-sample linear ARGB32 targets. Each camera renders once per pair. The
capture copies its Built-in opaque depth texture at AfterDepthTexture and
reads final color after render, including image effects. Successful pairs carry
a Unity frame, caller frame and resource generation, eye camera IDs,
view/projection matrices, clip planes, extent, device Z convention, and units
per meter. Both arrays use Unity readback order, starting at the lower left.

Depth is available where Unity's opaque depth pass covers the geometry. Color
from transparency or spatial image effects can diverge from opaque depth. The
fixture uses opaque geometry and an image effect that preserves pixel position.
The metric value measures distance along the camera's forward axis. Asymmetric
perspective is supported with the standard depth mapping. Runtime depth
submission and production injector wiring are outside this capture route.

## Offline checks

Run dotnet run --project tests/MatchedDepth for forward and reversed Z,
conversion endpoints, scale, malformed inputs and stale identity rejection.
Run scripts/Test-UnityMatchedDepthEvidence.ps1 for receipt controls covering
wrong editor version, wrong player revision, and wrong or ambiguous device.

## Exclusive controlled validation

Use a clean, reviewed worktree, Unity 2019.4.31f1 with Windows Mono build
support, and the exclusive validation slot. Allow 320 seconds. The script
builds a disposable fixture and verifies the editor's engine record before
launching the player. Both engine records must show 2019.4.31f1
(bd5abf232a62). The player checks its selected D3D11 device via SystemInfo
before rendering the chart. The receipt retains the observed engine and
device identities along with player and build logs. The fixture has no XR
runtime dependency.

    powershell -NoProfile -File scripts/Test-UnityMatchedDepth.ps1 -ExpectedCommit <reviewed-full-sha>

Require script exit zero and result.json in the attempt directory under
evidence/matched-depth-*. The player checks both asymmetric eyes against
analytic pixel rays, including color and reversed-Z depth in the interior of
two independent geometry targets, near and far clipping, clear depth, scale,
extent changes, stale frame and generation rejection, and restoration after a
render callback invalidates the second eye. Retain the editor and player logs,
result JSON, exact commit and player hash. Record behavior for this fixture.
