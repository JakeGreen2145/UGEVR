# Offline validation publisher

Run `python -B -m unittest tools.validation_queue.publisher.test_shadow -v`
from the repository root. The fixtures use merge parents of #245 and #247
with synthetic attestations, plus two real queue archives as negative cases.
No historical PR receives a verdict. There is no live transport, signing key,
file reader, queue mutation, runtime invocation or GitHub write here. SteamVR
remains on hold. No preview authorizes a launch, merge or physical claim.

## Inputs and trust boundary

Use only a separately deployed, reviewed main revision with a clean import
path and trusted Python. Never run from a PR checkout or import PR code.
The example authority in the tests is deliberately fictional. A caller able
to choose its own authority can forge any result. Never accept authority,
Python objects, credentials or code from a candidate. Decode bounded JSON
as plain data, rejecting duplicate keys and nonfinite numbers before use.

`shadow.preview(snapshot, blobs, pinned=ids, transport=current)` returns
`(private_receipt, public_check)` or `None`. Treat None as blocking. A future
service must also invalidate earlier success on loss of authority or changes.
Use one immutable read transaction per evaluation. Refresh before acting.
The fake transport models **independent**, current, authenticated inputs.

* `ids` and observed `identity` are positive numeric (App, installation,
  repository) tuples, in that order. Pin configuration outside the repository.
* `current` is the exact expected binding below. Resolve it from current PR
  and policy data including open state, main base and every relevant dependency.
  `prerequisites` contains only currently valid (type, id, commit) triples for
  gates and verified requests, including their transitive requirements.
  Remove revoked gates and failed, stale or unverifiable dependencies.
* `snapshot_sha256` pins the complete private snapshot from an authenticated
  operator or independent review source. Supply only after verifying origin,
  current terminal state, actual cleanup, saved-game restoration where applicable,
  and original queue admission including current gameplay and smoke proof.
  A raw queue pass lacks these guarantees. Never infer them from summaries.
* `owners` maps evidence hashes and gameplay run and session IDs to the
  digest of their one original binding. Use a durable, atomic registry across
  retries and PRs. Missing, conflicting or reassigned ownership blocks issuance.
  Re-reading an unchanged verified receipt is idempotent. `revoked` is the
  current set of invalid receipt digests. Withdraw the source pin as well on
  revocation. Never derive a trust pin or ownership from submitted data.

Both snapshot types contain `binding`, `cleanup` and `artifacts` (opaque
private reference to lowercase SHA-256). Supply exactly the corresponding
`blobs` (hash to nonempty bytes) via trusted in-memory handoff. No reference
is opened or fetched, even if it names a symlink, UNC path or URL. Only a
separate trusted producer may collect bytes, from approved immutable storage
that excludes traversal, symlinks, junctions and reparse points. Refuse
unverifiable provenance. No filesystem fallback is supported.

* Review uses `decision="approved"`, `cleanup=false` and `actors` containing
  authenticated numeric author, implementer and reviewer principal IDs.
  Require current, undismissed approval by an authorized independent person.
  The shared JakeGreen2145 identity and local READY messages cannot establish
  independence. The attempt is a review sequence and the request digest binds
  the independent review request.
* Desktop uses `cleanup=true` and `item` from the queue inspect projection.
  Hash the complete request. Require the latest passed claim and all current
  prerequisites. Historical imports have no claim. Gameplay additionally
  requires save-isolation at the head, five separate passed profiles with
  restoration verified, and retained matrix, replay, driver log and all eleven
  smoke artifacts per profile. In queue order, nine paths must match that run
  under one common Windows smoke root and two must match its private driver
  session beside config. Paths cannot repeat across profiles. Equal bytes
  at distinct smoke slots are allowed. These are lexical checks only.
  Admission semantics belong to the queue.
  This adapter checks the pinned projection and bytes without re-running it.
  Controlled, simulated and simulated gameplay are separate scopes. Physical
  remains deferred.

## v1 consumer contract

`tools.validation_queue.publisher.verify(receipt, expected, trusted=registry, revoked=invalid)`
returns a boolean. The exact expected object has these fields.

| Key | Value |
| --- | --- |
| repo, pr | JakeGreen2145/UGEVR and positive PR number |
| head, base | full lowercase 40-digit Git hashes |
| dependencies | object mapping lowercase queue request IDs to exact commits |
| kind, scope | review/review or desktop with controlled, simulated or gameplay |
| request_sha256, attempt | lowercase digest and positive sequence |

Receipt fields are exactly those above plus integer version 1, app_id,
installation_id, repository_id, verdict "passed", boolean cleanup, sorted
unique nonempty evidence_sha256 array, and profiles (sorted frame, index,
quest2, quest3, quest3s for gameplay, empty otherwise). `digest(value)` is
SHA-256 over ASCII Python json.dumps with ensure_ascii=True, sort_keys=True,
allow_nan=False and compact comma/colon separators. Hash raw artifact bytes
directly. See test_shadow.py for executable examples.

The registry is a dict mapping each currently authenticated receipt digest
to its pinned identity tuple. The invalid set or frozenset contains revoked
digests. Obtain both independently at decision time. Reject stale caches,
unavailable revocations or unverified identities. A digest alone proves no
identity. Never populate this registry from preview output, a public check
name, a PR artifact or comments. Keep the receipt private. The only public
projection is the fixed name for the validated scope, head_sha, digest as
external_id, completed status, success conclusion, fixed output title and
summary. No arbitrary annotations, URLs, paths, logs, worker IDs or errors.

## Administrator prerequisites for any future live service

Separate approval and implementation are required. Leave Actions read-only.
An administrator would install a dedicated App only on this repository, grant
[Checks write](https://docs.github.com/en/rest/checks/runs#create-a-check-run),
[Pull requests read](https://docs.github.com/en/rest/pulls/pulls#get-a-pull-request)
and implicit Metadata read. No contents write, administration or workflow
permissions. Isolate credential issuance in a trusted broker outside runners
and PR workspaces. Limit short-lived installation tokens to this repository.
Verify authenticated App ID, installation ownership and scope, numeric repo
ID and full name against independent pins before trusting responses. Verify
returned check issuer, head and external ID. Reconcile on head, base, review,
dependency, gate, installation and revocation changes. Fail closed on races
or API errors including 403. Bind any future required check to the expected
App and recheck the full binding at merge time since a commit check alone
cannot distinguish PRs or base changes. Existing shared-account access and
unconfirmed App inventory do not meet these prerequisites.
