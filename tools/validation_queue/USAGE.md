# Desktop validation queue

Use Python 3.10+ and Git. Invoke the protected checkout's CLI by absolute
path from any worker checkout. On Windows the shared registry is
`%LOCALAPPDATA%\UGEVR\validation-queue\queue.json`. Elsewhere it defaults
to `~/.local/state/UGEVR/validation-queue/queue.json`. Use `--queue` only
for isolated offline tests. Alternate registries carry no desktop authority.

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

Follow [PR readiness and validation](../../docs/agents/pr-validation.md) for review and merge gates.

Authors run applicable portable checks and obtain independent code review.
The queue accepts only reviewed GPU, singleton or shared-resource tests from
the trusted catalog. For mixed work, submit only the exclusive test. Keep
unfinished inputs and held scope outside new submissions.

1. Owners use `validation_queue.py submit <file>` with a JSON object containing
   `request` and `preparation`. Supply the exact SHA, verified prerequisites
   and immutable artifact pins. Submission returns an inbox digest and does
   not create a queue request or lease.
2. The trusted dispatcher reads the original authenticated assignment, independent
   review and one-attempt approval in T3, and checks current revocations. Pin
   each source as `thread_id`, `item_id`, `message_id`, `recipient_thread_id`,
   `updated_at` and `message_sha256` (exact UTF-8 text). The reviewed admission
   JSON resides in `admission/` beside the registry. Its `policy.json` pins the trusted
   `base` and `catalog_sha256`. An `<id>.json` record pins `subject`,
   `plan_sha256`, `test_id`, `request_sha256`, `preparation_sha256`,
   `attempt`, `issued_at`, `expires_at`, `author`, `reviewer` and
   `review_sha256`, `assignment_source`, `review_source` and `approval_source`.
   `review_sha256` is the canonical SHA-256 of `actor` set to the reviewer,
   `decision` set to `approved`, and `plan_sha256` set to the exact plan digest.
   The original review source separately pins its exact message bytes.
   The file is an untrusted transport. The dispatcher gets the canonical
   admission digest from the authenticated decision channel, independently
   rechecks those original sources and current revocations, then uses
   `admit <id> --submission-sha256 <inbox-digest> --admission-sha256 <trusted-digest> --authority-checked-at <UTC-time>`.
   An identical queued request with zero attempts can be enrolled at its existing ID.
   The CLI checks the raw Git diff with replacement refs disabled and refuses
   changed symlinks, gitlinks and unsupported file modes.
   Worker submissions cannot choose the authority location or test classification.
3. After rechecking conflicts, exact inputs and current original authority, the
   sole validator uses `claim --id <id> --jit-confirmed --admission-sha256 <trusted-digest> --authority-checked-at <UTC-time> --repo <checkout> --worker <name>`.
   Both authority observations must follow grant issuance and be within two
   minutes of the operation. The claim requires a new observation after admission.
   The CLI rechecks authority and artifact digests under the shared lock.
   Preserve first divergence, result, replay and cleanup. Keep the token local.
   A submitted ID permits one attempt.

The trusted dispatcher owns the original-source and revocation checks. The
local CLI cannot authenticate T3 messages or distinguish users on a shared OS
account. A digest printed by a worker or read from the inbox has no authority.
Use the separately trusted dispatcher and protected deployment as the execution
boundary. Without those checks, keep the job unclaimed.

Keep the [simulator safeguards](../../docs/software-status.md#headset-coverage), title and save
constraints, and exact exceptions. Finish or recover an active lease under its
original scope. Revocation blocks a fresh claim and requires safe owned cleanup
if a run is active. The legacy examples below require an isolated offline queue
when they use `enqueue` or `retry`.

## Simulator boot proof on a merged release

The protected dispatcher can admit one `isolated-boot-<first seven SHA characters>`
request with kind `simulated` for an exact merge on the first-parent history
of its pinned main base. This subject has only `scope` set to
`isolated-boot-release`, `base`, `head` and `tree`. The head is the merged
commit to test and the tree is its independently reviewed Git tree. The
catalog's `isolated-boot` singleton remains held for ordinary routing.

Use the same authenticated admission and claim flow above, with
`test_id` set to `isolated-boot` and the assigned `dispatcher` and
`validator` added to the authorization. Both roles must be distinct from
each other, the author and the reviewer. The independent approval source
must explicitly grant this isolated one-attempt exception. The dispatcher
authenticates the assignment, review and approval as separate original
records. It checks current revocations and provides the exact authority
digest and fresh check time for admission. The assigned validator repeats
the original checks before claim and supplies its assigned identity as
`--worker`. A revoked grant or gate blocks a new claim.

The reviewed plan digest hashes canonical JSON containing `subject`,
`catalog_sha256`, `test_id`, `resource` set to `singleton`, `command`,
`request_sha256` and `preparation_sha256`. Require the three gate prerequisites
`steamvr-hold-release`, `runtime-authorization` and `boot-fixture` at
the exact merged commit. The preparation names the author as owner,
`boot-fixture` as its only staging gate, and the following command as its
only command. Pin all inputs and check them again before claim.

~~~powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Invoke-IsolatedBootCheck.ps1
~~~

See the [isolated boot runbook](../../docs/isolated-boot-check.md) for the
simulator, no-sweep and owned graceful shutdown checks. The exception
ends with the attempt. Probes, panels, gameplay and retries remain
outside its scope. Preserve the initial refusal and keep the lease if
cleanup is uncertain.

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

## Offline preparation

Record reusable private inputs with `record-preparation ID PREPARATION.json`.
This records an owner, exact commit, reviewed command text, immutable input
digests and expiry independently of the request payload. It leaves all review,
authorization and fixture gates in place. Commands are for the operator to
read in the reviewed runbook. The queue never executes command text from a
preparation.

```json
{
  "commit": "0123456789012345678901234567890123456789",
  "owner": "fixture owner",
  "commands": ["See the exact-commit Validation.md for build and replay"],
  "inputs": [
    {
      "path": "X:/private/staging/preflight.json",
      "sha256": "0123456789012345678901234567890123456789012345678901234567890123"
    }
  ],
  "staging_gates": ["fixture-preflight"],
  "expires_at": "2026-12-19T06:00:00+00:00"
}
```

List only existing prerequisite gate IDs in `staging_gates`. Use a UTC
timestamp if the owner supplied a deadline, or `null` for digest-only expiry.
Update the preparation after any checkout, input, scope or approval change.
The queue verifies file digests when recording the handoff and again at
claim. Include the actual immutable inputs or a pinned manifest the validator
will verify transitively.

`readiness` shows separate ready, preparing, blocked and running views.
Preparing means only declared staging gates or an expired preparation remain.
Other unverified prerequisites appear under blocked. Older requests
without a preparation record retain their ordinary claim workflow. The view
reports offline readiness and slot availability separately. A ready entry
still requires the validator to verify the exact checkout, current pins,
conflicts and applicable authorization immediately before claim.

For an enrolled request, use `claim --id <checked-request-id> --jit-confirmed` after these checks.
The confirmation applies only to that request. A refusal leaves any other ready requests unclaimed.
The queue records that timestamp on the attempt. An expired, changed or
unavailable preparation blocks claim. Expiry affects admission and does
not release an active lease. Keep this private view local because it
includes paths and operator command text.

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

## Block reasons

| Queue code | Operator action |
| --- | --- |
| `physical_deferred` | Keep the physical request on hold. |
| `runtime_leased` | Leave the existing lease in place through cleanup. |
| `stale_commit` | Check the staged checkout and request identity. A replacement SHA needs a new reviewed request. |
| `gate_unverified` | Verify and attest the pinned prerequisite. A revoked gate also returns this code. |
| `dependency_not_passed` | Check the pinned request and SHA for an admitted passing result. |

For an item outside the queued state, the CLI also reports its current state
as a reason code.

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
