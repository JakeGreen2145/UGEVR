# PR readiness and validation

## Current controls

JakeGreen2145 is the sole collaborator with admin access. Actions remains read-only and `main` is unprotected. The assigned merge steward applies the routine manual merge gates using independent review and offline certification for the exact PR. The sole runtime validator handles authorized live work through the queue. The shared GitHub login supplies no independent formal approval. Offline replay and the dormant `UGEVR readiness` example have no merge authority.

## Routine author, review, certification and merge handoffs

1. The author gives the assigned reviewer the repository and PR number, full head SHA, target branch and observed base SHA, pinned dependency PRs or queue requests with exact SHAs, change scope, and focused check results. Name any required runtime scope and link its runbook.
2. The reviewer checks that exact diff, test coverage and dependencies, and sends findings to the author. The author sends fixes and the new identity to the same reviewer. Once findings and dependencies are resolved, the reviewer sends the merge steward one final READY for the exact SHA with the supporting evidence.
3. Route offline certification to the assigned independent certifier, who verifies the scoped evidence against the exact PR identity and sends the result to the steward. For required live evidence, use the queue handoff below and retain the sole runtime validator's scoped result.
4. The merge steward re-reads the PR identity, dependencies, current review, certification and required evidence immediately before merging. If a binding changes, stop and obtain fresh review and evidence for the new binding. A dismissed review, revoked receipt or gate, or missing evidence blocks readiness. Keep prior evidence for diagnosis. Notify the coordinator after verifying the merged result.
5. Escalate safety concerns, invalidated approvals, unresolved cross-lane decisions and exceptions to the coordinator. Record an approved exception with its owner, exact identity, permitted action, prerequisites and stopping conditions. A replacement SHA or expanded scope needs a new decision. The coordinator retains authority for the isolated trial and broker exceptions.

## Agent assignments and check reuse

- Use standard inference by default. On assignment, verify the provider, model, reasoning effort and service tier. Set Codex `serviceTier` explicitly to `default` and clear any inherited priority setting.
- Use `gpt-6.2-sol` with low effort for bounded reviews, documentation, summaries and routine work. Use `gpt-6.3-astra` with medium effort for difficult implementation, architecture, safety decisions and uncertain failures. Escalate only for a concrete need and record the reason. Let productive work continue under its current assignment.
- Combine related work with the same owner and acceptance criteria. Check existing ownership before assigning work, send short handoffs with changes since the last decision and exact evidence references, and cap reads to the relevant items. Use completion events for asynchronous work and avoid polling or duplicating another agent's work.
- Automate repeatable checks. Reuse trusted exact-source receipts and artifacts when their inputs, scope, dependencies and current gates still match. Rerun impacted checks and refresh required attestations for the current binding. Preserve independent role decisions, save isolation and restoration, runtime authorization, and release checks.
- At regular assessments, compare measured changes such as actual standard inference usage, rerun counts or elapsed check time over comparable scopes. If direct usage is unavailable, name the proxy, its source and its limits. Report observed changes and omit estimated savings. Leave subscriptions and credits unchanged.

## Desktop boundary

Send a runtime request directly to the queue operator after independent review. Follow the [queue handoff](../../tools/validation_queue/USAGE.md#review-and-validation-handoffs). Only the operator records authorization and releases work to the sole runtime validator. The validator claims one desktop lease across all runtime kinds. Stop on lost prerequisites, unexpected processes or failed save isolation. Retain the lease until shutdown and restoration can be verified.

All actual player or runtime work needs separate validation, including editor or player fixtures. The full [SteamVR hold](../isolated-boot-check.md) remains in effect. A separately authorized boot-only exception ends at cleanup. Preserve title, save, deployment and physical holds. Gameplay evidence requires pinned disposable saves, restoration for each run, and independently replayable driver-isolation receipts.

## Proposed readiness check

Portable CI uses a read-only token and disposable hosted runners. It treats PR code, changed paths, artifacts and receipt contents as untrusted inputs. Privileged publication uses a separate trusted context and a pinned App, installation and repository identity. Never execute PR code in that context, expose App credentials to it, or accept PR comments, labels or self-asserted JSON as trusted receipts. Authenticate the receipt digest through the trusted publisher identity and check revocation at decision time. Bind review and desktop receipts to the exact repository, PR, head, base, dependencies and evidence scope. A digest by itself supplies integrity only.

Publish fixed check fields, the head SHA and a receipt digest. Keep queue state, lease tokens, credentials, private paths, saves and raw logs local. Review changes to workflows, policy, publisher, queue, save and smoke scripts as sensitive, including renames and deletions. Recheck that a proposed change cannot approve itself or relax a hold.

The planned aggregate `UGEVR readiness` result covers docs-only changes and failed or skipped prerequisites. Docs, offline tests and governance tooling use portable checks and independent review. Runtime paths such as source, SDKs, adapters, controller, frontend, vendor code, diagnostics, scripts and shipped examples also require scoped desktop evidence. Save and smoke changes need save checks. Unknown paths block until classified.

| Shadow reason | Follow-up |
| --- | --- |
| `INVALID_INPUT` | Re-read the PR identity and changed paths and rerun with complete inputs. |
| `UNKNOWN_PATH` | Have the policy owner classify the path and replay the decision. |
| `PORTABLE_FAILED` | Inspect the failed or skipped required portable check and rerun after resolution. |
| `REVIEW_REQUIRED` | Obtain trusted independent review bound to the current PR identity. |
| `DESKTOP_REQUIRED` | Obtain matching evidence through the desktop queue. |
| `REBIND_REQUIRED` | Obtain fresh review and any required re-attestation against the current base. |
| `INVALID_EVIDENCE` | Investigate provenance, identity, scope, stale bindings and revocation before using replacement evidence. |

## Single App and independent decisions

The owner selected UGEVR-Reviewer as the one issuer for review and validation. Pin owner JakeGreen2145 (`35708120`), repository JakeGreen2145/UGEVR (`1417766717`), App `6294629` (client `Iv23liAYPoChhSonbv8J`), installation `194743160` and bot `ugevr-reviewer[bot]` (`370965156`). Confirm live identity and repository scope before any authorized operation. The installation grants repository metadata read, pull requests write and checks write. The broker requests and verifies a fresh token limited to that repository and one write permission for each operation. Use pull requests write for the trial review and checks write for each check publication. Revoke each token in cleanup and record the outcome. Keep keys and tokens out of PRs, worker sessions, Actions and logs. [GitHub installation token documentation](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-an-installation-access-token-for-a-github-app)

The coordinator assigns distinct trusted author, reviewer and validator identities. The reviewer decides independently of the author and implementer. The validator verifies the actual evidence independently. The broker validates each operation against its own coordinator-pinned decision and role. Both decisions must bind the same repository, PR, exact head and base SHAs, dependency SHAs, scope, evidence digests and assignments. Check expiry and current revocations for assignment, decision and evidence, and verify PR identity and eligibility again immediately before publication and on readback. For v1, accept decisions for at most 15 minutes and use revocation state at most 60 seconds old. Stop on any mismatch or inability to verify current state. Keep arbitrary PR code outside the broker.

One App publishes two role decisions. A GitHub APPROVED review and its commit ID can show a review record for that commit and actor. The record or review count alone cannot establish a human approval, prove separation of internal roles or demonstrate branch protection. GitHub will only display one App identity for this design. With unprotected `main`, neither a review count nor a green check establishes a merge gate. [GitHub review record documentation](https://docs.github.com/en/rest/pulls/reviews)

## Coordinator-controlled trial

The isolated target is [PR #288](https://github.com/JakeGreen2145/UGEVR/pull/288) from `trial/app-review-canary` into `coordinate/review-trial-base` at `e01a2709953c24d14c7ec106dd47273700bea55e`. Its initial head is `c5942118a8d1641d68d4958a0de84795f9ea84f8` and the initial file SHA-256 is `7e621a40c91c89c4c3542414967e979dcb00b34307c2e8f1bb84929072d41508`. The PR is marked DO NOT MERGE. No merge or auto-merge is permitted for the trial or its base. The coordinator owns any approved live operation. Workers neither mint live tokens nor publish reviews or checks.

1. Verify the open non-draft PR, exact pinned base and head, one added Markdown file, empty dependencies and the three authorized assignments. For the isolated trial only, bind the independently validated exact file digest. Record the validator's actual attestation before using it. The file test establishes no portable artifact or runtime result. Production uses actual verified validation artifacts and scoped desktop receipts when required.
2. After independent review of the broker and with fresh coordinator authorization for both operations, submit the trial validation check first and the App review second with separate scoped tokens and decisions. Read back the exact PR and commit, expected issuer provenance, check external ID and reviewed commit. Retain operation times, sanitized IDs, verified binding and revoke outcomes. Stop if either operation or its readback fails.
3. After separately authorizing a harmless new head, replay the original decisions against the new binding. Both must block before publication. With no target changes, use offline or mocked negatives for wrong issuer or grant, wrong actor or shared assignments, changed base or dependency, scope mismatch, absent or altered evidence, expired or revoked decisions and stale revocation state. A historical check or review may remain visible at the old commit.
4. Accept the trial only with two of two exact positive readbacks, all planned negative cases blocked, zero unexpected writes and successful token cleanup. Record levels of evidence separately for live readback and offline negatives. On failure, stop publication, revoke applicable tokens and pins, preserve the audit record, and return to manual checks. Escalate unexpected writes or failed revocation to the coordinator. Leave `main`, Actions, workflows and rules unchanged.

## Shadow comparison and enforcement

The baseline is ten merged PRs, [#239](https://github.com/JakeGreen2145/UGEVR/pull/239) through [#248](https://github.com/JakeGreen2145/UGEVR/pull/248), including docs, at the 2026-12-19 04:18:17 UTC checkpoint. Creation-to-merge seconds in PR order were 197, 209, 22, 249, 83, 35, 255, 152, 101 and 46, with a median of 126.5 seconds. All ten used the same author account. These durations measure wall time. The [offline shadow comparison](pr-shadow-comparison.md) reports decision parity independently of hands-on review time and live issuer verification.

Start with offline replay. If hosted shadow is later approved, emit the aggregate for opened, synchronized, reopened, edited and ready-for-review PRs. Record the shadow verdict, reason codes and elapsed time alongside the manual decision on the same head, base, dependencies and evidence snapshot. Compare when the steward makes the decision and again after a changed binding or revocation forces a new decision. Count a false positive as shadow blocking when manual policy allows and a false negative as shadow allowing when manual policy blocks. Separate infrastructure absences and shared-account formal-review gaps when triaging discrepancies. Report the matched sample size and both counts before deriving rates. Track hands-on review time separately if measured.

For future production, require `UGEVR / independent review` and `UGEVR / validation`, both sourced from App `6294629`. Each check projects its separately verified role decision with its own checks-write token. The App review record may remain visible as advisory evidence. Approval of the trial alone does not enable these requirements.

Before asking the repository owner to enable enforcement:

- Verify independent review authority and App installation, permissions, source identity and revocation behavior.
- Replay docs-only and runtime changes, unknown and sensitive paths, missing or skipped checks, fork inputs, stale head/base/dependencies, revoked evidence, and hold and save refusals.
- Resolve unexplained shadow discrepancies and confirm the aggregate reports every evaluated change, including failures.
- Confirm the intended rules on `main`, both required check names and their expected source, stale review handling, and accountable emergency access. Obtain owner approval for any settings change.

Once the owner separately activates and verifies production enforcement, enable auto-merge only for eligible production PRs after both roles sign off and the two issuer-bound checks pass on the exact current binding. Keep automatic merge off when a binding changes or evidence is unavailable. Notify the coordinator after verified merges. Continue escalating safety incidents and invalidated approvals promptly.

If enforcement produces unexplained blocks, misses a required gate or loses trusted publication, stop affected merges and revoke affected receipts. The repository owner records the incident and, if needed, removes the check requirement or disables publication to return to shadow operation. The merge steward rechecks affected PRs with the manual workflow and retains audit history. Resume enforcement only after replay and owner approval. Runtime holds and lease cleanup continue throughout rollback.
