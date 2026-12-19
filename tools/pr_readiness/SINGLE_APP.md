# Single-App offline policy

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

## Trial and production

Trial mode admits only PR 288 on its exact pinned branches, SHAs, assignments
and one added Markdown file. The portable scope here means only the independent
validator's exact file check. Supply `results={"exact_file": True}` and the raw
Git file SHA-256 as `portable_sha256`. There is no build or runtime claim.
The coordinator runs the check first with checks write, then the review with
pull requests write, each with metadata read. Verify both live results separately.
No merge, auto-merge or production reuse of this trial is allowed.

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
