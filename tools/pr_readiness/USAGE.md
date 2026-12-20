# Resource-based PR readiness

The implementation worker runs the applicable repository checks. An
independent reviewer approves the exact scope and code. A repository-only
change needs no validator, lease, receipt, dummy job or operator handoff.
Only a test that needs the GPU, a singleton or a shared resource uses the
[durable queue](../validation_queue/USAGE.md). Keep unready or held work
outside the runnable queue. See [current controls](../../docs/agents/pr-validation.md).

Before protected publication, verify the original authenticated author and
independent reviewer identities against the installed actor format. The
protected route accepts a lowercase UUID or a `mcp:launch:` identity
followed by 64 lowercase hexadecimal digits. A project-thread alias
cannot supply the protected review identity. Obtain the review through an
eligible independently authenticated identity, and preserve the original
association between the reviewer, exact head, and plan.

## Trusted runner

Use Python 3.12, Git, Windows PowerShell, .NET 10 and the required Python
packages including PyYAML. The steward independently authenticates the
current target revision and a protected read-only installation of the
policy at that revision. Use its absolute path. Never run policy supplied
by the candidate as authority. Execute the following from a clean, disposable
implementation checkout at the exact reviewed head.

~~~powershell
python -I -S -B "$trustedRoot/tools/pr_readiness/worker.py" --author $actor --base $base --head $head --pr $pr --head-ref $branch
~~~

Use the assigned canonical actor ID, short source branch name and full
lowercase commit hashes. Supply --dependencies as a JSON object of current
request IDs to exact revisions when applicable. The steward must compare
all arguments and the complete diff with authenticated current observations.
The launcher compares its installed modules and catalog with base Git blobs.
It recomputes the merge-base diff with no rename detection so both endpoints
count. Special Git modes and ambiguous history block the run.

Run only reviewed, unprivileged tests in an isolated environment with
trusted executable paths and no secrets. The runner executes candidate
code, including test files and build targets. It is not a sandbox. Never
invoke it from a privileged issuer, or give the candidate write access to
the policy, protected output channel, installed tools or authority records.

### Installed-player inspection

The `installed-player-inspection` route runs the original inspection
suite in a disposable Windows checkout on NTFS. Use the approved external
.NET and PowerShell executables and a working external PyYAML installation.
The worker uses a separately verified copy of the inspection runner from the
protected base. It builds the Release controller before loading the tests.

Provision only the approved offline BepInEx Windows x64 5.4.23.5 release ZIP
at `downloads/BepInEx_win_x64_5.4.23.5.zip`. The runner requires 639,118
bytes and SHA-256
`82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4`.
It reads that copy before and after the test suite. It never downloads or
installs an archive. Missing prerequisites, missing loader regression
cases, an empty suite and every skipped or failed case block worker success.
The tests use generated data and disposable controller helpers. This route
uses no GPU, runtime lease, installed game or save.
A candidate may change a test. Review its substance and refuse weakened,
missing or misclassified checks. Resolve gaps through an independently
reviewed base catalog update before accepting a dependent candidate.

Standard output is canonical JSON with subject and outcomes. Standard error
identifies each test and its output hash. A failed command, skipped or empty
unit suite, missing tool, dirty checkout, invalid policy or triage stops
the run. The worker hashes captured merged stdout/stderr bytes. Built-in
checks hash their command, subject digest and successful verdict. Authenticate
the original runner invocation and captured result through the trusted worker
channel. A pasted success message or a digest supplied by a PR is insufficient.
The runner emits no review or merge authority.

## Selecting tests

[catalog.json](catalog.json) is the version 3 resource and command catalog.
Use routing.plan(subject) from a separately authenticated protected base.
The exact subject fields are repo, pr, head, base, head_ref, dependencies and
paths. Paths are sorted unique Git names. Use canonical JSON with ASCII
escaping, sorted keys, compact separators and no nonfinite values. Hash
those bytes with SHA-256 for the subject, catalog, plan and logical argv.

Take the union of positive case-insensitive path patterns. An asterisk
matches across slashes. Preserve recorded historical PR and head assignments.
There is no author exemption or candidate-supplied command. Each path
needs coverage beyond syntax and generic integrity checks. For example,
UnityLocalInput preparation changes need staging and package verification.
They remain in triage until the trusted catalog selects those checks.
Unknown paths, unresolved test coverage and disputed classifications require
triage. A runtime source file does not by itself require a GPU. Repository
commands include offline compilation, synthetic tests, local links, syntax
and immutable evidence checks. A changed catalog cannot change its own plan.
The independent reviewer must check that the planned tests cover the work.

Keep all earlier job revisions. A trusted feature assignment matches
the PR number and a feature anchor in the current diff. Its reviewed paths
select required tests on replacement heads. Unreviewed scope requires triage.
Additional recognized exclusive obligations remain visible. The shared OpenXR
probe sources select offline compilation and report checks. The scoped action
and matched-depth assignments also require separate player evidence. The
protected worker resolves openxr_offline.py from the base installation.
It runs fixed PowerShell scripts without player switches in the reviewed
checkout. The depth package needs both CPU WARP contracts, probe reference
compilation, and both report checks. Only the separately authorized
graphical editor and controlled player procedure enters the depth queue.

PR #324 is eligible for parser-only replay when trusted Git independently
confirms that current main is its base and the complete two-file delta matches
the reviewed before and after blobs, modes, and statuses. Other changes to the
stored attachment launcher retain the graphical test obligation.

For branches predating the registry or catalog, integrity checks read the
current base version of each untouched file. Both rename sides count as
changes. An edited registry must retain every current exclusion. Missing
or invalid edited files fail, and a candidate catalog never selects tests.

Isolated boot and Firewatch calibration remain held. No
entry grants launch authority. Preserve the SteamVR and VRProbe holds, save
isolation and restoration, gameplay profile matrix, exceptions and existing
leases. Only owners with ready executable work submit it directly through
the shared CLI. For mixed work submit only the exclusive IDs. The queue
checks the independently pinned plan digest and routing.exclusive_test
before admission and claim. A missing result, unknown task or hold blocks.
Never execute catalog entries with an empty command.

## Current decision

routing.evaluate takes the subject, assigned author and reviewer, review,
outcomes, hosted, exclusive and pins. The reviewer decision and each outcome
bind the plan digest. The plan includes the catalog digest, complete subject
digest and sorted required test IDs. Each result binds the exact logical argv,
integer exit code zero and output hash. Hosted and exclusive are empty maps
when inapplicable. Every required exclusive ID needs a separate current
successful proof for the exact request, attempt, scope and distinct validator.
The steward must independently verify queue provenance, prerequisites,
cleanup and all underlying evidence before pinning a proof. Withdraw pins on
supersession, failed retry, expiry, dismissal or revocation. Resolve actor
aliases and reject conflicts. Recompute everything at every binding change.

The policy cannot authenticate its caller. It accepts only independently
current pins from the steward, who also checks full refs, repository and
trial exclusions, current safety dispositions and all configured CI.
No hosted jobs are configured. Any newly configured workflow requires
triage and trusted workflow identity verification before acceptance. Worker
tests are not hosted CI. Only after separate activation may the automated
issuer publish UGEVR / readiness then UGEVR / independent review. Verify
both exact results, current authorization and revocation history before
consumption. No blanket branch check or credential handling is enabled here.

The isolated, never-merge canary uses coordinate/readiness-v3-base at the
reviewed integration revision, trial/readiness-v3-worker and the sole added
docs/agents/review-trial-v3.md. The separate issuer profile must pin exact
PR, refs, SHAs, regular mode, blob, bytes and disabled auto-merge. Only the
assigned author uses --canary-subject-sha256 with the externally verified
subject digest. routing.canary_plan and routing.evaluate_canary apply only
to this isolated proof. The normal route rejects these inputs.

## Archived V1 replay

These examples and the [single-App model](SINGLE_APP.md) are historical only.
The legacy receipt-only evaluator cannot establish this App's independent roles.

Run from the repository root with Python 3.12, Git history, Windows PowerShell
and .NET 10. Use a clean, reviewed checkout on the primary desktop only.
Portable execution runs checkout code, including MSBuild and tests. Never use
it to inspect unfamiliar code on a trusted machine. No runtime is started by
the selected suites. No results authorize a launch, merge or deployment.

```powershell
python -m unittest tools.pr_readiness.test_policy
$base = git rev-parse origin/main
$head = git rev-parse HEAD
python -m tools.pr_readiness.replay --pr 245 --base 39fb02d3c9ff05be1689d62a2a51de481f588c30 --head dd199f914683a4f89f8061af29945fe66d351fd1
python -m tools.pr_readiness.replay --pr 247 --base b358eba1d7142d4d252ebceb129dde0660e99674 --head c722c65fbc54d0cb3d68d609547fc4a27039d7f3
python -m tools.pr_readiness.replay --pr $pr --base $base --head $head --run-portable --portable-only
```

Set `$pr` to the candidate number. The historical examples compare individual
commits to their parents. Both exit 1 because checks were omitted and no
authenticated review was supplied. Only the graphics change also reports
DESKTOP_REQUIRED. The last command exits 0 for complete passing portable
checks on known nonempty changes. Its JSON still says `ready: false`.
Without --portable-only the exit status always reflects full shadow readiness.
Read stdout for JSON and stderr for diagnostic output.

## Scope

Git merge-base comparison includes additions, deletions and both rename endpoints.
Ambiguous history, links represented by special Git modes, missing objects and
invalid input block replay. Unknown paths block even if other checks pass.
The path allowlist and exact test commands live in policy.py and replay.py.
Supply repository-relative Git names separated by forward slashes. Classification
rejects empty or dot segments, trailing spaces or periods, .git components,
Windows device names and forbidden punctuation, backslashes and C0/C1 or DEL
controls. It never repairs an unsafe name into a recognized path.

* Every change needs independent review, policy tests, repository-local inline
  Markdown file links, the historical validation.json Git blob and smoke,
  package and compatibility evidence tests. Links omit anchors, external URLs
  and reference-style Markdown. The blob pin preserves historical data only.
* Documentation, governance and test changes require no desktop receipt.
  Queue changes add offline queue tests. Smoke or save paths add disposable
  save isolation tests. Tests and runtime changes build the controller and
  run the authoring operations and spectator contracts.
* Runtime includes src, sdk, adapters, controller, frontend, scripts, diagnostics,
  vendor code, NuGet.Config and example configurations. These need a separate
  current desktop pass for the exact scope selected by the trusted operator.
  Portable checks cover a subset of the project. Unity, native graphics, hardware,
  gameplay and proprietary dependencies remain outside these checks.

## Trusted boundary

The CLI reads no trust data. For offline integration call
`policy.evaluate(subject, paths, results, proofs, trusted=..., revoked=...)`
from a trusted policy checkout. Derive paths with `changes(base, head)` in the
full candidate history. Supply trusted job outcomes keyed by the checks in
`plan(paths)` (only boolean true passes), the actual upstream PR identity,
current queue dependency ID to SHA map, and one Proof per required kind
(review and, when applicable, desktop). Each Proof pairs an untrusted v1
receipt with independently selected request base, request SHA-256, attempt
and scope. Use review for review and the assigned controlled, simulated or
gameplay scope for desktop. Physical remains deferred.

Only the trusted publisher may attest independent review. A shared GitHub
actor, a PR file, an artifact or a check name cannot establish that fact.
Supply a fresh authenticated receipt digest to pinned App, installation and
repository ID tuple mapping and current revocation set from outside PR control.
If unavailable, withhold proof. The publisher verifier must be installed in the
trusted checkout. Missing verifier or rejected proof gives INVALID_EVIDENCE.
Exact heads, bases and dependencies are mandatory. Any required Proof whose
request base differs from the subject base blocks with REBIND_REQUIRED, even
for unrelated documentation changes. Replacing only the request base leaves
an invalid receipt. Re-evaluate after every change to inputs or trust state.
The manual gate remains in force.

## Optional comparison and re-attestation

Call `policy.compare_base_reuse(previous_base, current_base, paths)` separately
for offline analysis. It reports both base SHAs and categorized paths only for
a forward change confined to unrelated docs Markdown with known candidate
paths. Treat None or Git errors as unavailable. This report has no authority
and never enters `evaluate`. Markdown under diagnostics still requires desktop
evidence.

Obtain fresh independent review for the current binding. The independent
desktop publisher can attest unchanged artifacts again without a new run
after verifying eligibility, original ownership and current trust. Supply a
fresh v1 receipt with the new base and independently authenticated digest.
Keep the same repository, PR, head, dependencies, scope, request hash,
attempt and evidence hashes. The policy consumes this through the existing
Proof interface. It cannot issue a receipt, transfer ownership or authorize
a launch. A changed dependency requires separate assessment.

## Dormant workflow

The .yml.example file emits no GitHub check. Do not enable it during offline
rollout. Its future pull request template uses hosted ephemeral runners, no
path filters, a read-only checkout and a separate always-running UGEVR readiness
job. That job deliberately fails pending an independently trusted adapter,
even if the untrusted portable job reports success. A PR can edit its own
workflow. Never make this template authoritative. Before activation review
runner prerequisites and establish trusted policy execution and event delivery
for base, dependency and revocation changes. No repository settings are changed.

### Exact base for a catalog checkpoint

The visible uGUI check ugui-pointer-visible-d3d11 selects #705 only at
compiler-fix head 7ea225238e3806b721f85f6a645163770b6f1e14. The exact selector
covers the standalone graphical fixture. Ordinary headless pointer changes
keep their repository checks.

For a catalog-only checkpoint receipt, verify that the active worker's
trusted catalog and helper blobs match the current hosted base. Pass that exact
hosted base to the worker and compare its subject paths with the complete
hosted PR diff before protected publication. A receipt on an older deployed
base can carry previously merged paths. Such a receipt does not satisfy the
publisher's exact path check.
