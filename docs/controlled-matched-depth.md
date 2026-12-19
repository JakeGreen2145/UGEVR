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

## Controlled evidence refusal at 68127f7

The single controlled attempt reached the offline evidence reader after
both Unity processes exited. The player log records the expected D3D11
WARP device `1414:008c` and the three-pair pass marker. Both marker lines
carry one trailing ASCII space. The exact device-record expression
refused the first line, so the runner produced no accepted result JSON.
The queue recorded failure and released the lease after cleanup. No
runtime process remained and the checkout was clean.

The unmodified logs are in
`evidence/matched-depth-e0ec893e5cd74ccf880d30e817284cfe`. The log
creation-to-final-write interval was approximately 25.86 s.
The refusal and cleanup record is
`X:\matched-depth-68127f7\postflight.json`.

| Artifact | SHA-256 |
| --- | --- |
| editor.log | `59ecd226e2bae0b8fbdb8e53d2f31a39181f94a9772b5ad08c051ea562607152` |
| player.log | `2a10344f9c5ef6119e6cb7f24504f57098d0f18d92a810a24830d6feb2e25707` |
| MatchedDepth.exe | `be9c632b21bc8e0b9d069323f32982623740f0b96481dd4d111aa1963c573762` |

## Packaged OpenXR depth refusal at 4d57148

A separate controlled OpenXR attempt used the exact 4d57148 harness
and package. Both Unity engine revisions matched bd5abf232a62. The
D3D11 editor used the RTX 3080, and the player selected WARP
1414:008c. Both reported one supported Unlit/Color pass.

The player exited 1 in a 33.69 s observation. The first host failure
was xrEndFrame at tick 2 with WriteFailed, result -1, and instance
restart refused. The depth destruction was unconfirmed. The cleanup
record returned -1 for color and session, and zero for space and
instance. Process exit was verified with no remaining runtime process.
Native drain and the eight-pair depth gate remain unverified.

The matched-depth failure reader reproduced the refusal from the pinned
log. The queue recorded failure after process cleanup. The earlier
capture-only evidence remains a separate attempt.

Evidence is retained in evidence/unity-openxr-2cc96d3edede48058a9895e17ecec7f4.
The archive, replay and cleanup summary are in X:\openxr-depth-4d57148.

| Artifact | SHA-256 |
| --- | --- |
| package.zip | cb68e2ca8b1d84e0f939e6bc88b004c2402de26f8d9fbdf05b17c0dfcfd6738d |
| result.json | c5a8d4417d97a31ad6c9f48a89c7979a9f93047bc66690ed952226c123c9c9b0 |
| player.log | 633d31f3d31fceab4ec53f06121e4dfe393cc759dbcb4e9adb7ee04f4a89ff70 |
| replay.json | 4b6f205008cc25b8ec55b7ca5b021d457e190a0a84caa2a0d4ccb1e498e5b8ae |
