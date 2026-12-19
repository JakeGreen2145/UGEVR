# Single-App offline policy

This is the historical V1 model. Use [resource-based readiness](USAGE.md)
for current work. Repository checks need no validator or queue evidence.

UGEVR-Reviewer is the sole GitHub issuer. A bot review or check records an
App action. It establishes neither human approval nor the identity of an
independent decision maker. The coordinator authenticates three distinct
principals for author, reviewer and validator, including any aliases, before
supplying their canonical IDs. The author must represent the actual implementer.
Reject shared accounts, self-review and reassigned or dismissed decisions.

Run `python -B -m unittest tools.pr_readiness.test_single_app` on a reviewed
checkout. No network, token, key, broker, PR code or settings access is needed.
The fixtures use expired synthetic timestamps. No test is a live attestation.

## Trusted inputs

Use only separately reviewed policy and publisher code on a clean import path.
Never import candidate code into a privileged process. Reconstruct the complete
candidate diff from trusted Git data, including deletions and both rename
endpoints. Obtain portable results and artifact digests independently from an
isolated run. Bind the artifact to the same PR, commit pair, dependencies,
paths, scope and test plan. Never accept an artifact or check as its own pin.

The coordinator supplies one current authenticated snapshot per operation.
It must verify issuer provenance and signed identity externally. This module
compares normalized facts and pins. It cannot authenticate their source.
Reject missing, stale, ambiguous, duplicated or conflicting observations before
projection. Never copy expected values into unobserved fields.

* `single_app.verify_decision` checks one decision against the trusted
  operation, current binding, assignment, decision digest pin and revocations.
  This primitive alone cannot authorize either operation.
* `single_app.evaluate` evaluates both decisions, issuer and grants, subject,
  changed paths and evidence together. Use `enabled=True` only during explicit
  coordinator authorization. The older receipt-only evaluator blocks this App.
* `single_app.matches_required_checks` re-evaluates a fresh production snapshot
  and checks both authenticated readbacks. The caller must obtain exactly one
  current result per required name and independently correlate installation,
  repository and publication records. Never collapse duplicates into a dict.

The observed projection in `_origin` pins JakeGreen2145 (35708120), repository
JakeGreen2145/UGEVR (1417766717), App 6294629, client Iv23liAYPoChhSonbv8J,
installation 194743160 and ugevr-reviewer[bot] (370965156). Both App and
installation must have exactly metadata read, pull requests write and checks
write. Use separate short-lived repository-only tokens per operation. Pass
only authenticated issuance record IDs, repository IDs and exact permission
maps to policy. No credential material belongs in any record.

## Decision record v1

Use canonical ASCII JSON bytes with sorted keys and compact separators,
at most 65536 bytes. Fields are exact. See the synthetic fixture in
[test_single_app.py](test_single_app.py) for a complete example.

* `version` is integer 1. `operation` is review or check. The corresponding
  `actor` must be the reviewer or validator and `decision` must be approved or
  passed respectively. Both records contain the same complete `assignment`
  of author, reviewer and validator and identical `binding`.
* Binding contains repo, pr, head, base, dependencies, scope and evidence_sha256.
  Use full lowercase Git SHAs, the current dependency ID to SHA map and a
  sorted unique nonempty list of evidence digests. Production uses the verified
  portable artifact digest. Runtime adds the digest of a separately authenticated
  v1 desktop receipt matching the assigned scope. Keep queue validation,
  ownership, cleanup and save restoration requirements in force.
* `issued_at` and `expires_at` are positive Unix seconds with at most 900
  seconds of validity. The independent revocation snapshot must be no more
  than 60 seconds old. Withdraw pins on lost authority. Revoke the SHA-256
  of decision bytes, canonical assignment, receipt or evidence as appropriate.
  Recheck at every use, including after publication and immediately before
  any merge. A changed base requires fresh decisions and desktop rebind.

## Historical trial and production shadow

Trial mode replays only PR 288 on its exact pinned branches, SHAs, assignments
and one added Markdown file. The portable scope here means only the independent
validator's exact file check. Supply `results={"exact_file": True}` and the raw
Git file SHA-256 as `portable_sha256`. There is no build or runtime claim.
The model uses checks write and pull requests write separately, each with
metadata read. No live use, merge, auto-merge or production reuse is allowed.
All later trials are outside this historical replay.

For production shadow evaluation, supply the independently pinned branch
name as `head_ref` and the current source branch as `observed["head_ref"]`.
Both must match. Use short branch names such as `worker/product`. The
target must be main. The source cannot be main, a trial branch, a fully
qualified ref or coordinate/review-trial-base. The historical main commit
used to create the isolated base does not itself establish trial identity.

The [trial exclusion registry](trial_exclusions.json) records PRs 288, 299,
306 and 308, including superseded revisions and held reports. PR numbers,
head commits, raw file hashes, report digests, refs and paths block independently.
For new trials append one row with the short branch, path, heads and evidence
digests. Append later revisions and report hashes to their existing lists.
Portable replay rejects removal of any previously registered exclusion.
The tests exercise each registry value against freshly pinned decisions.

Deploy the registry alongside the separately reviewed policy from the same
trusted revision. Restart the offline process after a registry update.
Never load the candidate's copy for a trusted decision. Missing or malformed
registry data blocks policy loading. The registry supplies exclusions only.
Portable results must contain exactly the planned suites. File-only results
are inadmissible.
These embedded exclusions cannot discover new trial artifacts. Before every
evaluation the steward and broker must independently check the current trial
registry, including superseded branches, revisions, messages, artifacts and
receipt digests. Withhold the snapshot on any match, uncertainty or unavailable
registry. Include withdrawn evidence digests in the current revocation set.

This repository model cannot authorize publication. External adapters and
brokers have separate pinned revisions and require their own safety review.
The production broker must independently enforce all exclusions and bind
the request, attempt, approved source projections and evidence record. The
shadow evaluator does not consume that extended broker envelope. Public
check readback alone cannot substitute for both independently verified
private durable receipts and confirmed revocation of every operation grant.

Production targets main. The proposed required checks are **UGEVR / independent
review** and **UGEVR / validation**, both pinned to App 6294629. Each projection
uses its own checks-write and metadata-read grant and its own decision digest
as external ID. Match completed success for both on the exact head, with fresh
role and scope decisions. No merge, enforcement, workflow or auto-merge setting
is enabled here. Manual gates remain in effect.

## Rollback

Set enabled to false, stop publication and any automated merge path, withdraw
the affected pins and revoke outstanding decisions and operation grants.
The coordinator reconciles any stale public results and restores manual-only
handling. Fail closed on unavailable or uncertain state. Resume only after
fresh authenticated assignments, evidence, decisions and independent review.
