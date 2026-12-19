# Controlled alternating-eye D3D11 validation

The exclusive Windows desktop run for [PR #246](https://github.com/JakeGreen2145/UGEVR/pull/246)
passed at e8f5f08d467423016ce0daa77fce95e568e13ad2. The runner exited
zero in 35.815 seconds. The Unity 2019.4.31f1 editor and both players
reported D3D11 and one supported Unlit/Color pass.

The retained evidence replay reports 2 sequential baseline presentations
and 13 opt-in presentations. The probe observed two eye renders from a
single sampled pose and gameplay state in each baseline frame. With
alternating-eye stereo selected, it observed one eye render per capture
frame with separate pose and render-return timestamps, stable selected-eye
pixels when the other eye updated, and matched moving geometry. The
run also exercised selection, resize, a render callback mutation, camera
and scene replacement, a skipped frame, disable, and re-enable.

The validator removed the disposable project, confirmed a clean checkout
and zero remaining owned processes, and closed the lease. The run covered
the controlled desktop only. Headset presentation, GPU completion timing,
temporal effects, and efficiency remain unmeasured. The original failed
baseline and unrun opt-in case are recorded in the [runbook](README.md#controlled-baseline-refusal-at-70c6a97).

The retained evidence directory is named
unity-alternating-8d4789fd464e4860a3e78213af5c26c2. Its hash manifest
pins the staged inputs, serialized scene and material, and player binaries.
The matched queue record is alternating-eyes-e8f5f08.

| Artifact | SHA-256 |
| --- | --- |
| queue-receipt.json | e1edc4c01632e0a8bca93382467ae1348d9cdf34212ae30449702240903ead85 |
| hashes.json | 15f83ad280751f41a4984273639961646d07c32865799675529922ee09e021c4 |
| editor.log | 2ac74dc353587ff6dc987e3c642cf106abfa71a4773a5a46b06cda7a81a504bb |
| baseline/player.log | fd4f320fa502f4a6f71ead8560c7adbf5437d368c6ad2830c1c98e16a8d4358f |
| opt-in/player.log | 70ef4b197a6c31e715c9e8cd957fe2628b2982724fe44266e544f8f7b21d93ce |
