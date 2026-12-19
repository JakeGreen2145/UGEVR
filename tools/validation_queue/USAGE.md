# Desktop validation queue

Use Python 3.10+ and Git. Run the CLI from any UGEVR checkout that contains
this tool. On Windows, every worker under the desktop account uses
`%LOCALAPPDATA%\UGEVR\validation-queue\queue.json` by default. On other
platforms the fallback is `~/.local/state/UGEVR/validation-queue/queue.json`.
Use `--queue <absolute-path>` before the command for an isolated test queue
or a single coordinator-designated desktop path. Use the default registry
for production unless the coordinator designates a replacement shared
path. Locks are scoped to a registry, so an alternate path has its own
lease. Runtime ownership depends on all participants sharing one registry.

The file is a versioned JSON registry with `requests`, `gates` and a single
`lease`. A persistent sidecar file holds a short OS lock for each CLI
transaction. Under the lock, writes flush a temporary file on the same
volume and replace the registry atomically. A CLI crash releases the OS
lock. A recorded runtime lease survives both crashes and restarts. Keep the
registry and its sidecar on local disk, and use the CLI for mutations.
Limit registry write access to the trusted desktop account. The CLI
assumes trusted coordinator and worker roles under that account and does
not authenticate the actor behind an attestation. Protect registry and
claim output because they contain active lease tokens. List and inspect
omit the token.

## Review and validation handoffs

1. The author opens the PR and requests review directly. Include the full commit SHA, focused test results and any runtime needs. Send fixes back to the same reviewer.
2. The reviewer sends findings and the exact approved SHA directly to the author. Copy the coordinator on merge readiness or escalate unresolved blockers. Approval alone does not authorize a launch.
3. The author sends the approved request and runbook directly to the queue operator. The operator verifies evidence for each prerequisite, retires superseded requests and tells the author and validator the request ID and any remaining gates.
4. The sole runtime validator claims authorized work, records the outcome and sends the result and evidence directly to the author and queue operator. Send evidence PRs to an independent reviewer.

Use the shared CLI for state changes. Thread messages carry notifications. The coordinator handles integration, priorities, gameplay attestations and exceptional recovery. A failed run needs a new decision before retry.

## Coordinator setup

From the repository root in PowerShell:

```powershell
$q = 'tools/validation_queue/validation_queue.py'
$s = 'tools/validation_queue/seeds'
python $q init
python $q import-history "$s/hosted-il2cpp-history.json"
python $q import-history "$s/d3d12-v5-failed-history.json"
python $q enqueue "$s/d3d12-v5-blocked.json"
python $q list
```

These commands only register data. Initialization is idempotent. Repeating
the same request ID and payload returns `created: false`. Reusing that ID
with different content fails. Use a fresh ID for a new reviewed SHA and
`retire OLD_ID --reason "Superseded by NEW_ID"` for the queued request it
replaces. Old requests and attempt history remain visible. The hosted seed
is a historical pass with zero claims and the original artifact references.
History payloads declare an `outcome` of `passed` or `failed`. The original
hosted IL2CPP seed remains accepted without that field. Historical imports
preserve archived Windows paths and evidence-note URLs even when the
archive volume is unavailable. `recorded_at` is the import timestamp. The
failed D3D12 observation remains failed and cannot satisfy dependencies.
Historical failures are immutable. Enqueue a fresh ID for a new trial.
The separate D3D12 request seed remains blocked pending both exact-SHA gates.

Use the D3D12 seed as a request example. The [JSON Schema](schema.json)
describes enqueue, historical import and result payloads. The CLI checks
cross-field rules, live evidence paths and state transitions. A request
declares an ID, title, exact lowercase 40-character commit, kind, software
runtime target, estimated seconds (positive integer or `null`), priority,
prerequisites and acceptance criteria. Use one gameplay request per title
and pinned software route.

A request prerequisite requires a passing result for its named queue ID
and SHA. A gate prerequisite requires an explicit verification for its
gate ID and SHA. After reviewing the retained evidence, record a gate with
`verify-gate GATE --commit SHA --evidence ABSOLUTE_PATH`. The argument can be
repeated for additional artifacts. Revocation uses
`revoke-gate GATE --commit SHA --reason REASON`. The CLI records local
attestations. The queue operator verifies external review and artifact contents
before attesting.

## Worker flow

1. Run `next` to see the highest-priority eligible request, with ties
   resolved by creation time and then ID. The output includes block reasons
   for queued items. Run `inspect ID` for one request or `list` for the
   registry and active lease. Supply `--repo CHECKOUT` to `next` or `list`
   to filter readiness against a checkout.
2. Check out the exact request commit in the validation worktree and run
   `claim --id ID --repo CHECKOUT --worker NAME`. Without `--id`, claim
   selects the highest-priority eligible request for that checkout. The
   CLI checks actual Git HEAD and refuses staged or tracked modifications.
   Use fresh build inputs. The Git check cannot detect untracked, ignored
   or transient inputs.
   Store the returned token. A zero exit can also return `claimed: false`
   with machine-readable block reasons. The worker may start the reviewed
   run only after receiving `claimed: true`. One lease covers all validation
   kinds. Physical requests always report `physical_deferred`.
3. Run the separately reviewed project procedure on the authorized
   validation desktop. Retain evidence through runtime shutdown,
   restoration and cleanup. Queue data has no executable command field.
4. Run `complete ID --token TOKEN --result RESULT.json` for a pass or
   `fail ID --token TOKEN --result RESULT.json` for failure after cleanup.
   The result requires `summary` and an `evidence_paths` array of existing
   absolute artifacts. The CLI fills in status, source and timestamp.
   Completion checks the same checkout and SHA again and rechecks gates.
   Failure can record a stale run and release its lease after cleanup.

Each gameplay pass also requires a `profiles` object keyed by `quest3`,
`quest2`, `quest3s`, `index` and `frame`. Each entry gives a distinct
`run_id`, `status: "passed"`, `save_isolation_verified: true` and a distinct
absolute `replay_receipt` path. The exact-SHA `save-isolation` gate comes before
claim. Use pinned disposable saves and stop on isolation or restoration
failure.

Each profile also carries `driver_isolation`, copied from the
`driverIsolation` field of that run's retained replay JSON. It binds the
gameplay `run_id` and `profile` to a private `session` (the `openvr-...`
directory name), `server_pid`, absolute `config`, `runtime`, `driver` and
`server_log` paths, and the lowercase `server_log_sha256`. Use the recorded
runner identity and the full retained server log through graceful exit.
The coordinator checks the run-to-session association against the original
runner receipts. A separate session and log are required for each run.

Before accepting a gameplay pass, the coordinator verifies that the
distribution and all five replay receipts match the request commit, game,
settings, route and headset manifest. Each receipt must demonstrate save
restoration for its own run. Retain the output from the existing
`diagnostics.replay_smoke` matrix replay as a local JSON file. The
coordinator records the attestation using the original request payload,
worker result payload, absolute matrix path and retained smoke evidence
root. For a live claim, take
the running attempt number from the lease in `list`.

```powershell
python $q attest-gameplay REQUEST.json --result RESULT.json --matrix ABSOLUTE_MATRIX.json --smoke-evidence-root ABSOLUTE_EVIDENCE_DIR --attempt NUMBER
```

For a historical pass, use `--historical` in place of `--attempt NUMBER`
before importing the archive. Historical attestations apply only to that
archive. A retry needs five fresh runs, new receipts and an attestation
for the current attempt. A rejected completion retains the active lease.

The CLI matches the matrix's profile/run mapping and verifies successful
replay and save restoration for every profile. It compares each session
binding with the retained replay and independently verifies it from the
original smoke evidence using `diagnostics.smoke_inventory`. That verifier
binds retained launch and stop identity to the gameplay client's connection
in the same private server log and checks the full driver inventory. An
unrelated session, extra driver or missing receipt refuses admission.

Completion and historical gameplay pass import require the matching
attestation and recheck replay, matrix, session receipts and server log digests. Dependency
checks also require this evidence. Older replay stays available for
diagnosis. A legacy gameplay pass without driver proof cannot satisfy a
dependency.

## Interrupted work

A lease has no timer. Inspect the active lease with `list`. After
independently confirming the old worker has stopped, runtimes are closed
and saves are restored, the coordinator can run
`recover ID --attempt NUMBER --cleanup-confirmed --reason REASON`.
Use the current lease's `attempt` number. Add `--evidence PATH` for each
retained artifact. Recovery records an interruption and releases the lease
even if the original token was lost. Keep a lease in place if runtime
ownership or cleanup is uncertain. Failed and interrupted requests remain
terminal until explicitly requeued with `retry ID --reason REASON`.
Each new claim appends an attempt.

Commands emit JSON to stdout. CLI usage errors use argparse's stderr output.
Queue errors emit `{"error": "..."}` and exit 1. An empty selection emits
`{"item": null, "blocked": [...]}` and exits 0. The queue runs no validation,
schedules no jobs and launches no runtime.

Run the offline suite from the repository root with
`python -B -m unittest discover -s tools/validation_queue -v`. It uses
disposable paths and temporary Git repositories.
