# PR readiness and validation

## Current controls

The independent reviewer applies the repo-only publication and merge gates using independent code review and actual checks for the exact PR. The implementation worker runs the applicable repository checks. The sole runtime validator handles authorized exclusive work through the queue. The shared GitHub login supplies no independent formal approval. Do not enable blanket hosted role checks. Scratch PR #308 is frozen. Preserve its existing inputs, stop new role decisions and keep trial PRs unmerged. A successor requires separately approved design and authorization.

## Routine author, review and merge handoffs

1. The author gives the assigned reviewer the repository and PR number, full head SHA, target branch and observed base SHA, pinned dependency PRs or queue requests with exact SHAs, change scope, and focused check results. Name any required runtime scope and link its runbook.
2. The reviewer checks that exact diff, test coverage and dependencies and sends findings and the final decision directly to the author. The author sends fixes and the replacement identity to the same reviewer.
3. For repo-only PRs, the implementation worker runs and records all applicable repository checks. Send actual commands and outcomes through the normal review handoff. This route requires no validator, separate validation check or certification, receipt, lease, queue operator or coordinator handoff. A skipped, failed or unavailable applicable check stays visible. Do not substitute a synthetic success.
4. Send the complete repo-only `worker.json`, exact pins and original source activity directly to Reviewer (`mcp:launch:10aef40a62129239dacead6f1a39350c2708b95312e2f8e6a2f6dc4703b7ad4f`) or Graphics PR review (`mcp:launch:5fb2df968c98f76d7c888929d938b96c4a159467f36d1e10e1d23d67a7059255`). Reviewer manages the single publication slot. Graphics can forward an approval directly or take the slot by explicit agreement with Reviewer. Routine repo-only work needs no separate coordinator clearance. Send merge results to the coordinator and contact the author only when action is needed.
5. The reviewer verifies the evidence sources and approves the exact code and plan before running the protected publication script. Serialize all publication runs, verify the exact live head and base before publication, and verify the successful merge afterward. A changed binding needs fresh evidence and review. Preserve prior evidence and avoid duplicate issuance. Mixed and exclusive work require separate approval to use this script.

   ```powershell
   python (Join-Path $env:LOCALAPPDATA 'UGEVR-Merge-Steward\publish_and_merge.py') --worker-json $workerJson --reviewer $reviewerId --repo $reviewedCheckout
   ```
6. Escalate safety concerns, invalidated approvals, unresolved cross-lane decisions and exceptions to the coordinator. Record an approved exception with its owner, exact identity, permitted action, prerequisites and stopping conditions. A replacement SHA or expanded scope needs a new decision. The coordinator retains authority for the isolated trial and broker exceptions.

### Concurrent work during GPU validation

Keep independent builds, offline tests, reviews and repo-only merges moving throughout admission, player execution and cleanup. The runtime lease protects the singleton session. Reviewers serialize only the `publish_and_merge.py` invocation because it shares the Issue mutex and authorization file.

With `strict: false`, a disjoint merge can advance main while the approved base remains an ancestor. Check the actual merge preview against the running PR and its inputs. Hold a merge for coordination if it overlaps or conflicts with that work or changes `tools/pr_readiness/catalog.json`. An unrelated advance alone requires no rebase or repeat player run. Keep the result bound to the exact build tested.

Schedule offline self-tests of the Issue and Consume binaries outside the reviewer’s publication window. The process check can see a short-lived self-test while looking for another publisher. If it stops the handoff, reconcile the process and check the hosted results and publication journals before proceeding.

## Agent assignments and check reuse

- Keep two or three independent items from [the software checklist](https://github.com/JakeGreen2145/UGEVR/issues/24) ready per active feature owner. Once a PR is submitted or an exclusive job is queued, start the next independent item in a fresh branch and worktree. Leave the submitted checkout intact. During a desktop pause, limit work to source edits and static review.
- For disposable .NET builds, set `MSBUILDDISABLENODEREUSE=1` and `UseSharedCompilation=false` in the build process environment. Use `-nr:false` or `--disable-build-servers` where supported. Check for remaining owned processes before an exclusive run and let them exit naturally.

- Use standard inference by default. On assignment, verify the provider, model, reasoning effort and service tier. Set Codex `serviceTier` explicitly to `default` and clear any inherited priority setting.
- Use `gpt-6.2-sol` with low effort for bounded reviews, documentation, summaries and routine work. Use `gpt-6.3-astra` with medium effort for difficult implementation, architecture, safety decisions and uncertain failures. Escalate only for a concrete need and record the reason. Let productive work continue under its current assignment.
- Combine related work with the same owner and acceptance criteria. Check existing ownership before assigning work, send short handoffs with changes since the last decision and exact evidence references, and cap reads to the relevant items. Use completion events for asynchronous work and avoid polling or duplicating another agent's work.
- Automate repeatable checks. Reuse trusted exact-source receipts and artifacts when their inputs, scope, dependencies and current gates still match. Rerun impacted checks and refresh required attestations for the current binding. Preserve independent role decisions, save isolation and restoration, runtime authorization, and release checks.
- At regular assessments, compare measured changes such as actual standard inference usage, rerun counts or elapsed check time over comparable scopes. If direct usage is unavailable, name the proxy, its source and its limits. Report observed changes and omit estimated savings. Leave subscriptions and credits unchanged.

## Resource classification and exclusive queue

Use the trusted policy and test classification for the exact changes and dependencies. A path touching runtime code may require applicable repository checks such as unit tests, compile checks or isolated CPU fixtures. Exclusive validation depends on the resources each required test actually uses. GPU work or work using a genuine singleton or shared resource, such as shared SteamVR state or a protected save, needs the exclusive queue and any applicable authorization. Unknown or disputed classification blocks eligibility pending resolution. Authors cannot exempt their own changes.

For mixed PRs, run repository checks in the implementation lane and queue only the exclusive portion. Once review, applicable gates, staging, inputs and the runbook are ready, submit the exact executable job directly through the shared durable CLI. Include the pinned PR identity, exclusive scope, prerequisites and acceptance and cleanup criteria. Keep planning and blocked work with its owner outside the runnable queue. Use durable records for handoff and preserve existing leases and history. Follow the [queue documentation](../../tools/validation_queue/USAGE.md) for the supported CLI and lease procedure. Submission does not grant an exception or authorize a launch.

For a private software fixture, send the exact PR head, job ID, submission path, test results, reviewer and timeout behavior. Keep machine-readable hashes and receipts in the referenced files. The validator checks one clean checkout of that commit and verifies the staged package and tools required by the runbook. Git already identifies tracked sources. Avoid a second clone or a separate raw-byte inventory for those same files.

Build packages from a clean checkout. Windows line endings in an edited worktree can differ from a fresh checkout even when Git reports no changes. If a required artifact check fails, stop before launch. Preserve the original result and resolve the packaging difference before seeking fresh approval. Leave the checkout and index checks enabled. The [scaled-depth run](../software-status.md#openxr-on-mono) records how a clean rebuild resolved a line-ending mismatch.

The sole runtime validator claims authorized exclusive work. Stop on lost prerequisites, unexpected processes or failed save isolation. Retain the lease until shutdown and restoration are verified. Simulated SteamVR clients are [eligible for individual admission](../software-status.md#headset-coverage). Boot-only authorization ends at cleanup. Preserve title, save, deployment and physical holds. Gameplay evidence requires pinned disposable saves, restoration for each run, and independently replayable driver-isolation receipts.

## V3 canary result and rollout boundary

[PR #319](https://github.com/JakeGreen2145/UGEVR/pull/319) reached
`CANARY_PAIR_VERIFIED_NEVER_MERGE` on successor head
`7316d1c3464097a85e2b7d9f9d9e4c9664252025` against isolated base
`c52a02b9762420136e236258085e8a8e4d9353a3`. Readback verified readiness
check run `155683173349` and independent-review check run `155683194541`
from the same App, `6294629`. The implementation worker ran `integrity`
and `links`, and an independent reviewer made a separate decision. The
repo-only canary used no validator or queue. #319 remains unmerged with
auto-merge disabled and stays excluded from production.

Keep earlier trial outcomes in the audit history. #288 failed local
confirmation after a hosted check, #299 still reported `REVIEW_REQUIRED`,
and #306 received a live 403 and must not be retried. #308 stays frozen.
The successor result applies only to its exact #319 binding.

A production proof needs a separate eligible PR targeting `main`, current
worker results and independent review, and explicit approval for the
provisioned production broker. The authorized publisher verifies the current binding and
reads back the actual issuer and check results before reporting enforcement.
The isolated canary establishes no production enforcement or runtime qualification.

## Archived App and shadow design

The following sections record the earlier App and shadow design. The resource-based policy above governs current routing. Historical reason codes, trial instructions and check names are retained for interpreting evidence. Publication and new trials remain on hold.

Portable CI uses a read-only token and disposable hosted runners. It treats PR code, changed paths, artifacts and receipt contents as untrusted inputs. Privileged publication uses a separate trusted context and a pinned App, installation and repository identity. Never execute PR code in that context, expose App credentials to it, or accept PR comments, labels or self-asserted JSON as trusted receipts. Authenticate the receipt digest through the trusted publisher identity and check revocation at decision time. Bind review and desktop receipts to the exact repository, PR, head, base, dependencies and evidence scope. A digest by itself supplies integrity only.

Publish fixed check fields, the head SHA and a receipt digest. Keep queue state, lease tokens, credentials, private paths, saves and raw logs local. Review changes to workflows, policy, publisher, queue, save and smoke scripts as sensitive, including renames and deletions. Recheck that a proposed change cannot approve itself or relax a hold.

The earlier aggregate `UGEVR readiness` replay used path-based desktop requirements. Its results belong to that design. The current resource classification decides whether scoped desktop evidence applies.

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

The offline comparison matched shadow verdicts to manual decisions on the same head, base, dependencies and evidence snapshot. False positives were shadow blocks of manual allows, and false negatives were shadow allows of manual blocks. The report separates unavailable infrastructure and identity evidence from comparable cases and records the sample sizes.

The earlier production proposal used `UGEVR / independent review` and `UGEVR / validation` from App `6294629`. These blanket requirements are superseded. The App review record may remain visible as historical evidence.

Before proposing any replacement enforcement:

- Verify independent review authority and App installation, permissions, source identity and revocation behavior.
- Replay docs-only and runtime changes, unknown and sensitive paths, missing or skipped checks, fork inputs, stale head/base/dependencies, revoked evidence, and hold and save refusals.
- Resolve unexplained discrepancies on matched cases, including cases where applicable checks fail or are unavailable.
- Confirm the proposed rules respect repo-only and exclusive routing, including stale review handling and accountable emergency access. Obtain owner approval for any settings change.

Any future enforcement needs a reviewed design that respects the current routing and separately approved settings changes. Keep automatic merge off when a binding changes or required evidence is unavailable. Notify the coordinator after verified merges. Continue escalating safety incidents and invalidated approvals promptly.

If enforcement produces unexplained blocks, misses a required gate or loses trusted publication, stop affected merges and revoke affected receipts. The repository owner records the incident and, if needed, removes the check requirement or disables publication to return to shadow operation. Recheck affected PRs using an owner-approved manual workflow and retain audit history. Resume enforcement only after replay and owner approval. Runtime holds and lease cleanup continue throughout rollback.
