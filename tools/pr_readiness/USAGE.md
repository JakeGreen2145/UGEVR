# UGEVR readiness shadow replay

For UGEVR-Reviewer use the [single-App decision gates](SINGLE_APP.md).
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
