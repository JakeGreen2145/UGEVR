# Offline PR readiness shadow comparison

## Expected decisions recorded before replay

Use the first-parent merge commit's parents as the historical base and head for each merged PR. Classify the full PR diff, including diagnostic Markdown, and compare scope separately from the final decision. The original ten PRs used the same GitHub author account. Their historical merges supply a manual allow baseline. The available identity and receipt data cannot establish independent formal approval for those heads. Stand-in portable results and authenticated fixture digests in the offline replay are synthetic.

| Historical PR | Expected required scope after portable checks | Expected final verdict with synthetic portable success and no authenticated proofs |
| --- | --- | --- |
| #239 | Review and desktop | Block for both proofs |
| #240 | Review and desktop | Block for both proofs |
| #241 | Review | Block for review |
| #242 | Review and desktop | Block for both proofs |
| #243 | Review and desktop under diagnostic path policy | Block for both proofs |
| #244 | Review | Block for review |
| #245 | Review and desktop | Block for both proofs |
| #246 | Review and desktop | Block for both proofs |
| #247 | Review | Block for review |
| #248 | Review | Block for review |

For #243, the manual merge accepted documentation of a refusal. A desktop requirement driven by its diagnostic path can overclassify that edit. Passing desktop evidence for the refused runtime is a separate decision. Do not treat any of the ten merges as a runtime authorization or an independent formal review.

## Matched offline cases

Each mutation starts from a fixture whose expected context and trust mapping were selected independently. Keep those bindings fixed while mutating submitted proof. A context mutation changes only the designated trusted expectation. Include an allow control for each gate that can pass with synthetic evidence.

| Case | Expected policy outcome |
| --- | --- |
| Documentation-only change with exact independent review | Allow after required portable checks pass. |
| Runtime change with exact independent review and controlled desktop result | Allow after required portable checks pass. |
| Runtime change with review and a missing desktop result | Block for desktop evidence. |
| Runtime change with failed or skipped required portable check | Block for portable failure even with both proofs. |
| Changed base touching a runtime input or overlapping the changed files | Block stale evidence. |
| Forward base change confined to unrelated Markdown | Manual exact-base binding calls for fresh evidence. Record any policy exception separately. |
| Changed pinned dependency SHA | Block stale evidence. |
| Receipt from an older attempt, with a newer trusted attempt expected | Block replay. |
| Evidence offered for a different PR or head | Block stale evidence. |
| Unclassified path | Block pending classification. |
| Unsafe traversal or absolute path | Block the malformed path, including if it resembles documentation. |
| Missing review | Block for review evidence. |
| Revoked review or desktop digest | Block the affected evidence. |
| Altered evidence hashes with original registry entry | Block the affected evidence. |
| Shared author and reviewer identity at the publisher | Refuse issuance even when the review fields otherwise match. |
| Desktop publisher cannot establish current attempt, cleanup or prerequisite | Refuse issuance. |

## Measurement

Count false positives as observed blocks among expected allows and false negatives as observed allows among expected blocks. Use matched comparable cases and give both denominators, including classes with no cases. Report scope disagreements and differing reason codes even when the final decision agrees. Show historical final-gate blocks due to identity and receipt availability separately. Report the manual-versus-policy delta for base carry-forward separately from an implementation defect.

Replay used integrated `main` at `da706ed6982aabd3ff8318c7d1f366ff2b416d39`, containing publisher `d559ed2` and policy `6f1f5e6`. Fourteen integrated policy and publisher unit tests passed. The comparison used the public Python interfaces with in-memory data. Synthetic issuer pins, blobs, approvals and queue projections were confined to the process. The clean exact-head CLI restricts portable execution to the checked-out revision, so historical comparisons used Git object data and the reviewed integrated policy. No historical code was executed.

## Observed results at the integration checkpoint

- **Historical merge comparison.** All 10 full diffs matched their pre-recorded scopes. Six required desktop evidence. All 10 returned `REVIEW_REQUIRED`, and the six runtime-scoped PRs also returned `DESKTOP_REQUIRED` with portable success supplied for isolation. There were zero broken local targets in all ten Git snapshots. For #241, #244, #247 and #248, the actual integrated portable link, evidence and policy checks passed against those snapshots. All four final verdicts still blocked for review. The other six portable sets were simulated. The raw historical block rate was 10/10 against manual merges. Independent formal identities and authenticated historical receipts were unavailable, so this cohort supplies no matched false-positive or false-negative denominator.
- **Aggregate matched replay.** False positives were **0/2 expected allows**. False negatives were **3/19 expected blocks** against the manual criteria. Two were path-classification failures and one was the intentional shadow base carry-forward described below. Excluding that separately approved shadow experiment, the implementation discrepancy rate was **2/18 expected blocks**. The extra control with no authenticated receipt registry blocked and was excluded from the count because it could not isolate a base change.
- **Publisher issuance.** Both independent positive fixture types issued and passed through the aggregate. All four negative issuance cases were refused, including shared reviewer identity, false cleanup, stale current attempt and missing current prerequisite. False positives were **0/2** and false negatives **0/4** at this layer. Fixture authority models identity and ownership. It does not establish a trusted real issuer or an authorized App installation.

| Aggregate fixture | Expected reason or outcome | Observed |
| --- | --- | --- |
| Exact docs and exact runtime | Allow | Both allowed |
| Desktop proof omitted | `DESKTOP_REQUIRED` | Matched |
| Required controller check omitted | `PORTABLE_FAILED` | Matched |
| Runtime base advances from `e330fda` to `55de883` | `INVALID_EVIDENCE` | Both proofs invalid |
| Unrelated docs-only base advance | Manual block | Shadow allowed both proofs |
| Same base advance overlapping the candidate Markdown | `INVALID_EVIDENCE` | Review invalid |
| Changed dependency, different PR, different head | `INVALID_EVIDENCE` | Both proofs invalid in each case |
| Earlier desktop attempt offered for current attempt 2 | `INVALID_EVIDENCE` | Desktop invalid, review passed |
| Unknown path, traversal and leading slash | `UNKNOWN_PATH` | All three blocked |
| `docs/C:/absolute.md`, `docs/control\n.md` (literal newline in input) | Path refusal | Both classified as docs and allowed with matching synthetic review |
| Review proof omitted | `REVIEW_REQUIRED` | Matched |
| Revoked and altered proofs, applied to each kind separately | `INVALID_EVIDENCE` | Each affected proof invalid, the other passed |

The unsafe-path discrepancy is open at this checkpoint. The policy owner has both reproductions and plans to tighten validation. Recheck using fresh integration data before any rollout decision. The #247 CLI without portable execution also returned exit 1 with `PORTABLE_FAILED` and `REVIEW_REQUIRED`, consistent with its unauthenticated mode.

## Policy decisions to keep separate

- The coordinator retained strict manual base rebinding. The shadow policy can carry a receipt from `5657675a0c35259326fbef2553ea21386c6e49df` forward to `da706ed6982aabd3ff8318c7d1f366ff2b416d39` for a nonoverlapping change. The base delta contains only `docs/isolated-boot-check.md` in the docs category. Manual policy blocks until evidence is rebound. The shadow allow is a recorded disagreement with manual policy and cannot authorize a merge.
- The coordinator retained the diagnostics desktop requirement. The #243 README is scope-classified as diagnostics even though its content records a refusal. An evidence-only update can reuse independently verified exact source receipts as appropriate to the scope. A refusal never becomes passing desktop evidence, and an evidence-only update does not authorize a repeat launch.

## Follow-up parity measurements

Each follow-up replayed the original 21 matched aggregate decisions with the same synthetic evidence and expected manual outcomes. The historical PR cohort and publisher issuance sample above were left at their original checkpoints.

| Integrated checkpoint | False blocks among 2 expected allows | False allows among 19 expected blocks | Measured change |
| --- | --- | --- | --- |
| #263 at `9c48c272d584f0536c7e133c431f2acea8ce44d5` | 0 | 1 | Both unsafe paths blocked with `UNKNOWN_PATH`. The one remaining difference was the unrelated docs-only base advance. |
| #271 at `c5b5c0a4f81d9759e143ca2590448022bbfef47d` | 0 | 0 | Required proofs on all three changed-base fixtures blocked with `REBIND_REQUIRED`, including the unrelated docs-only advance. |

At #271, both review and desktop proofs on the unrelated docs-only advance returned `rebind_required`. Separately, `compare_base_reuse` reported the same `5657675` to `da706ed` change to `docs/isolated-boot-check.md` with `authoritative: false` and `rebind_required: true`. It returned no advice for the overlapping Markdown or runtime base changes. Fresh independent review and any desktop re-attestation must bind to the current base.

The measured parity covers offline decision logic. Deployment still requires independent review authority, a verified repository-scoped App and authenticated current inputs for identity, evidence provenance, dependencies and revocations. The host must reconcile changes to those inputs and bind the required check to the expected issuer before the owner enables enforcement. The existing manual gates remain in force.
