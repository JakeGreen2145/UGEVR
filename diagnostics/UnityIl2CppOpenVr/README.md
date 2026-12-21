# IL2CPP D3D11 OpenVR stereo fixture

The Win64 fixture tests Unity 2019.4.31f1 on a private unityvrtest
simulator with stationary parallel eyes, 64 mm spacing and no simulated
hands. Each build selects exactly one rendering pipeline.

| Pipeline | Editor entry point | Observed source | Submitted pairs | Accepted frames |
| --- | --- | --- | ---: | --- |
| Built-in | BuildOpenVrIl2Cpp.Build | 45f8178a | 9 | 5 and 9 |
| URP 7.7.1 | BuildOpenVrUniversal.Build | bcab328d | 9 | 5 and 9 |
| HDRP 7.7.1 | BuildOpenVrHighDefinition.Build | bcab328d | 7 | 4 and 7 |

These are historical RTX 3080 observations. Built-in ran on an ancestor
of the SRP revision. They give no credit to a new build, a retail game,
a physical headset, OpenXR or D3D12.

## Replay retained evidence

From the repository root, supply each original audit directory and the
SHA-256 of its receipt.json retained independently at qualification time.
Keep the original project, player, editor log and private server log
available at the recorded paths. Replay checks the original process and
Job receipts, pre-launch driver inventory, final server stream, loaded
modules, submitted frames and compact stereo measurements. It does not
start a player or runtime.

```powershell
python -B -m diagnostics.compatibility_matrix `
  --il2cpp-stack Built-in $builtinAudit $builtinReceiptSha `
  --il2cpp-stack URP $urpAudit $urpReceiptSha `
  --il2cpp-stack HDRP $hdrpAudit $hdrpReceiptSha
```

Repeat `--stack RUN_DIR PACKAGE_DIR` to include original Mono runs in the
same report. Packaged Injector candidate comparisons only use Mono runs.
A missing input leaves its cell unverified. A failed replay stops the
report. To inspect a single run use the same pipeline name and digest.

```powershell
python -B -m diagnostics.il2cpp_openvr_stack_evidence replay $audit $receiptSha --pipeline $pipeline
```

## Prepare a fresh build

Use a clean checkout, private X: project, temp and cache paths, and a
fresh audit directory for each build. Run preparation from the repository
root. Set `$editor` to the pinned x64 IL2CPP editor and `$pipeline` to
one of the three names above. For SRP, first inspect the local cache with
`python -B diagnostics/UnityIl2CppOpenVr/srp_inputs.py $cache $pipeline`.
Retain and independently check the JSON report as `$approved`.

```powershell
./diagnostics/UnityIl2CppOpenVr/Prepare.ps1 -OutputDirectory $project -EditorPath $editor -SdkVersion 10.0.16299.0
if ($pipeline -in 'URP','HDRP') {
    python -B diagnostics/UnityIl2CppOpenVr/srp_inputs.py $cache $pipeline --project $project --approved $approved
    if ($LASTEXITCODE) { throw 'Package staging failed' }
}
```

The GPU owner runs the editor in an exclusive Windows Job from the project
directory with a 1,800 second root deadline and 630 seconds for natural
drain. Use the entry point from the table and these arguments.

```text
-batchmode -force-d3d11 -quit -projectPath <project> -buildTarget Win64 -executeMethod <entry> -logFile <project>/editor.log
```

After a successful build and clean Job exit, retain the original
build-job.json and seal the package from the repository root.

```powershell
python -B -m diagnostics.il2cpp_openvr_stack_evidence package $project "$buildAudit/package.json"
```

## Live capture

Follow the [single Scene workflow](SingleScene.md) for launch, cleanup and the final receipt.
The exclusive GPU owner verifies the sole simulator provider in the
original server log before starting Il2CppOpenVr.exe. The original
connection must match the reviewed executable and AppKey
`system.generated.il2cppopenvr.exe`. The player uses a separate 90/15
second Job and a fresh audit directory. Preserve the original prefix,
process identities, private runtime configuration and shutdown evidence.
Keep submitted textures alive across both generations until OpenVR
shutdown. Verify desktop restoration and the final empty Jobs.

Only after writers have stopped, decode the original images with the
fixture's compact function, seal the measurements and original hashes,
then immediately remove the owned bitmaps through the guarded runner.
The decoder itself never deletes captures. Retain refusal evidence on
failure. SRP audits also require exact copies of srp-stage.json and
packages-lock.json before sealing the receipt.

## GPU copy bracket

The first frame-coded capture had the right pixels but the compositor
timing index advanced around every pair of synchronous mirror readbacks.
Acquire and retain both mirror views and create both staging textures
before reading the opening index. Queue both copies on Unity's original
D3D11 immediate context, end one event query and flush. Only an observed
query completion allows the closing, focused compositor timing readback to
qualify. Map and convert the immutable staging pixels after that readback,
with nonblocking Map. Source texture rechecks and independent per-eye replay
still apply.

A query deadline refuses the capture and retains both views, staging
textures, context and original query. Only the original render thread may
reconcile observed completion. If its bounded reconciliation cannot prove
completion, the fixture holds custody and cannot drain as a successful run.

## Bounded compositor stream

The early fixed-target fixture could hold frame 3 while the compositor
repeated frame 1. The streamed fixture keeps supplying new pairs after a
refused candidate. Each generation starts with two scored decoys, then
tries at most ten fresh candidates. The native render-thread WaitGetPoses
after a submit hands off that real runtime frame. The next measured pair
uses its exact returned pose once, instead of making a second WaitGetPoses
call before submitting. The log distinguishes an originally waited pose,
an adopted handoff pose and the compositor index sampled at each submit.

The candidate encoding is unique across the bounded run. Green selects
the band, the high eye channel selects the lane, and the low eye channel
selects the generation. Only the current requested candidate may be
captured, once, on a fresh completed presentation. A refusal can advance
the stream, but cannot become a positive sample or repeat a timing index.
Both copies still complete inside one focused timing-index bracket. The
filename includes the actual generation and scored frame. Replay requires
both exact source/candidate codes, the actual submitted-pair ledger,
and the same original white-marker and signed-disparity observations.


The paced stream leaves every submitted pair unchanged for at least
22 ms before asking for the next WaitGetPoses. It can hand off when a
fresh focused presentation appears, or use a bounded fallback after
66 ms if a wait is needed to advance the runtime. After acknowledgment,
each scored candidate has a 125 ms bounded opportunity to qualify for a
native probe. Native probe acceptance still requires two completed GPU
copies within one fresh focused timing index and the exact submitted eye
identities.

The player records the raw focus PID, renderer PID, timing validity,
index, presentation count, render availability, grid alpha and fade
alpha at submit observation, handoff request and final acknowledgment
assessment. Replay derives the gate from these original fields. It can
distinguish missing focus, fade, unavailable timing, an unchanged
index, and zero presentations. These are scheduling observations. The
native GPU bracket and independent pixel replay remain the evidence for
what the compositor mirrors contained.

## URP and HDRP package checks

Use srp_inputs.py to inspect the X: cache and retain independently reviewed
7.7.1 package-tree hashes. Prepare creates the private project first.
Run srp_inputs.py <cache> URP --project <project> --approved <exact JSON>,
or select HDRP and its own input report. The tool verifies the complete
closure, creates a private copy and replaces only the private project
manifest. It does not start the package manager, editor, runtime or player.
Inspect srp-stage.json and x64 reference receipts before either editor build.
Use BuildOpenVrUniversal.Build or BuildOpenVrHighDefinition.Build in a
separate root, with the authored D3D11 editor flags above. Require the
actual original lock and exact selected local package source before and
after BuildPlayer. Keep the shared X: UPM cache read-only.

The player binds the actual pipeline asset type and exact assembly. The
per-eye camera settings are authored and typed by pipeline; URP uses a
feature-free base camera and HDRP disables temporal AA and dynamic
resolution on each separate private camera. Both eyes must independently
run one ordered begin/end sequence. A foreign callback, missing callback or
camera/target/projection change aborts before native submission. The
pre-existing Built-in replay remains strict. The replay checks both the selected pipeline and the original callback order.

Use an explicit `--pipeline URP` or `--pipeline HDRP` for replay.
The separately pinned SRP stage and package lock join the original
pre-build, native-success, managed-success and post-build editor rows.
HDRP requires the direct builtin JSONSerialize module. Both scored eyes
carry the exact native frame and one common Unity frame in their ordered
callback records. These records precede the paced native submit and do
not substitute for either compositor mirror.

## Retained qualification provenance

These original Unity 2019.4.31f1 Win64 IL2CPP runs used D3D11 and a
private OpenVR runtime with the sole unityvrtest provider. They replay
two paired compositor captures with signed disparity and distinct
ownership generations. Use the independently retained digest of each
original receipt as the replay argument.

| Pipeline | Original source | Receipt SHA-256 |
| --- | --- | --- |
| Built-in paced player | `45f8178ac71a361b56d1a1f00a0c84176c81a2a1` | `f106e386764ff88eb2141d74652e4e192130513219aeb7d5d0f523d6fcb94dee` |
| URP 7.7.1 | `bcab328d011fea5fd4e06b6b3294e807948e7179` | `fb2232d22fc315c230cfbd3c169c96aa9175f644359ecc1a8f0753039e65a12b` |
| HDRP 7.7.1 | `bcab328d011fea5fd4e06b6b3294e807948e7179` | `489821e1502b6e25a7d9670c39a00127745a2aafaada763bc047a515a9e0397bf` |
| Built-in with portable Scene custody and cleanup | `4d69bf9db75bae0bb5e97109ffdfa655fb72ce78` | `ffc2648026373d5b2648cae2bca76436dea2995eea709ca70c1be9af5eb67ba4` |

The original package, editor and player Job records, runtime identities and
compact eye evidence remain part of each receipt's scope. Preserve the exact
Unity installation, MSVC and Windows SDK pins from the original stage input.
The SRP runs also require their approved local package closures, phased editor
logs and original locks. Use [the portable single-Scene procedure](SingleScene.md)
for independent runtime custody and capture cleanup.

Run the verifier tests and portable tools offline from the repository root.

```powershell
python -B -m unittest tests.test_compatibility_matrix tests.test_il2cpp_openvr_stack_evidence
python -B -m unittest discover -s diagnostics/UnityIl2CppOpenVr
python -B -m diagnostics.il2cpp_openvr_stack_evidence replay $audit $receiptSha --pipeline Built-in
```

The portable discovery suite can use a retained original as described in
SingleScene.md. These qualification receipts cover the authored simulator
fixtures and their original commits. Installed-title, D3D12, OpenXR and
physical headset qualification require separate evidence.
