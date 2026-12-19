# PR readiness and validation

## Current controls

JakeGreen2145 is the sole collaborator with admin access. Actions has read-only permissions and cannot create or approve PRs. There are no rules protecting `main` and GitHub App authority has yet to be verified. A reviewer in a separate thread can independently inspect the code and report READY. A shared GitHub login cannot supply independent formal approval. The coordinator applies the manual merge gates below. The proposed `UGEVR readiness` check starts with offline replay and a dormant workflow example.

## Author, reviewer and coordinator

1. The author gives the assigned reviewer the repository and PR number, full head SHA, target branch and observed base SHA, pinned dependency PRs or queue requests with exact SHAs, change scope, and focused check results. Name any required runtime scope and link its runbook.
2. The reviewer checks that exact diff, test coverage and dependencies, and sends findings to the author. The author sends fixes and the new identity to the same reviewer. Once findings and dependencies are resolved, the reviewer sends the coordinator one final READY for the exact SHA and records the supporting evidence.
3. The coordinator re-reads the PR identity, dependencies, current review and required evidence immediately before merging. If the head, base or dependency bindings change, stop and rerun affected checks and obtain fresh review and receipts for the new binding. A dismissed review, revoked receipt or gate, or missing evidence blocks readiness. Keep prior evidence for diagnosis.
4. Escalate safety concerns, invalidated approval, unresolved cross-lane decisions and exceptions to the coordinator. Record any approved exception with its owner, exact identity, permitted action, prerequisites and stopping conditions. A replacement SHA or expanded scope needs a new decision.

## Desktop boundary

Send a runtime request directly to the queue operator after independent review. Follow the [queue handoff](../../tools/validation_queue/USAGE.md#review-and-validation-handoffs). Only the operator records authorization and releases work to the sole runtime validator. The validator claims one desktop lease across all runtime kinds. Stop on lost prerequisites, unexpected processes or failed save isolation. Retain the lease until shutdown and restoration can be verified.

All actual player or runtime work needs separate validation, including editor or player fixtures. The full [SteamVR hold](../isolated-boot-check.md) remains in effect. A separately authorized boot-only exception ends at cleanup. Preserve title, save, deployment and physical holds. Gameplay evidence requires pinned disposable saves, restoration for each run, and independently replayable driver-isolation receipts.

## Proposed readiness check

Portable CI uses a read-only token and disposable hosted runners. It treats PR code, changed paths, artifacts and receipt contents as untrusted inputs. Privileged publication uses a separate trusted context and a pinned App, installation and repository identity. Never execute PR code in that context, expose App credentials to it, or accept PR comments, labels or self-asserted JSON as trusted receipts. Authenticate the receipt digest through the trusted publisher identity and check revocation at decision time. Bind review and desktop receipts to the exact repository, PR, head, base, dependencies and evidence scope. A digest by itself supplies integrity only.

Give the App access only to the target repository and the permissions required to read expected PR identity and publish its check. Keep merge, ruleset administration and review authority with the appropriate independent actors. Publish fixed check fields, the head SHA and a receipt digest. Keep queue state, lease tokens, credentials, private paths, saves and raw logs local. Review changes to workflows, policy, publisher, queue, save and smoke scripts as sensitive, including renames and deletions. Recheck that a proposed change cannot approve itself or relax a hold.

The planned aggregate `UGEVR readiness` result covers docs-only changes and failed or skipped prerequisites. Docs, offline tests and governance tooling use portable checks and independent review. Runtime paths such as source, SDKs, adapters, controller, frontend, vendor code, diagnostics, scripts and shipped examples also require scoped desktop evidence. Save and smoke changes need save checks. Unknown paths block until classified.

| Shadow reason | Follow-up |
| --- | --- |
| `INVALID_INPUT` | Re-read the PR identity and changed paths and rerun with complete inputs. |
| `UNKNOWN_PATH` | Have the policy owner classify the path and replay the decision. |
| `PORTABLE_FAILED` | Inspect the failed or skipped required portable check and rerun after resolution. |
| `REVIEW_REQUIRED` | Obtain trusted independent review bound to the current PR identity. |
| `DESKTOP_REQUIRED` | Obtain matching evidence through the desktop queue. |
| `INVALID_EVIDENCE` | Investigate provenance, identity, scope, stale bindings and revocation before using replacement evidence. |

## Shadow comparison and enforcement

The baseline is ten merged PRs, [#239](https://github.com/JakeGreen2145/UGEVR/pull/239) through [#248](https://github.com/JakeGreen2145/UGEVR/pull/248), including docs, at the 2026-12-19 04:18:17 UTC checkpoint. Creation-to-merge seconds in PR order were 197, 209, 22, 249, 83, 35, 255, 152, 101 and 46, with a median of 126.5 seconds. All ten used the same author account. These durations measure wall time. Manual effort and shadow decisions have yet to be measured.

Start with offline replay. If hosted shadow is later approved, emit the aggregate for opened, synchronized, reopened, edited and ready-for-review PRs. Record the shadow verdict, reason codes and elapsed time alongside the manual decision on the same head, base, dependencies and evidence snapshot. Compare once when the coordinator makes the decision and again after a changed binding or revocation forces a new decision. Count a false positive as shadow blocking when manual policy allows and a false negative as shadow allowing when manual policy blocks. Separate infrastructure absences and shared-account formal-review gaps when triaging discrepancies. Report the matched sample size and both counts before deriving rates. Track hands-on review time separately if measured.

Before asking the repository owner to enable enforcement:

- Verify independent review authority and App installation, permissions, source identity and revocation behavior.
- Replay docs-only and runtime changes, unknown and sensitive paths, missing or skipped checks, fork inputs, stale head/base/dependencies, revoked evidence, and hold and save refusals.
- Resolve unexplained shadow discrepancies and confirm the aggregate reports every evaluated change, including failures.
- Confirm the intended rules on `main`, the required check and its expected source, stale review handling, and accountable emergency access. Obtain owner approval for any settings change.

If enforcement produces unexplained blocks, misses a required gate or loses trusted publication, stop affected merges and revoke affected receipts. The repository owner records the incident and, if needed, removes the check requirement or disables publication to return to shadow operation. The coordinator rechecks affected PRs with the manual workflow and retains audit history. Resume enforcement only after replay and owner approval. Runtime holds and lease cleanup continue throughout rollback.
