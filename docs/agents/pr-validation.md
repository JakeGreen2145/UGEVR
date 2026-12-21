# PR readiness and validation

Keep validation fast, deterministic, and focused on real code and real tests. Do not create routing-only PRs or multi-layer attestation paperwork.

## Two lanes: repo-only vs GPU/runtime

PRs are classified deterministically by changed paths in [tools/pr_readiness/catalog.json](../../tools/pr_readiness/catalog.json) via `tools/pr_readiness/routing.py` — never by hardcoded commit SHAs or per-PR registration tables.

- **Repo-only (`route: "repo"`)**: docs, tooling, unit tests, offline native/managed contracts, and any normal repository file that does not touch a GPU player fixture. Runs offline checks only; needs no validator, lease, or queue entry.
- **GPU / exclusive (`route: "mixed"` or `"exclusive"`)**: changes that require the GPU or a singleton/shared runtime (for example, live Unity players, OpenXR/SteamVR fixtures, or real-game gameplay runs). Run offline checks in the implementation lane and run the exclusive test under the single GPU queue lease.

## Repo-only PR workflow

1. Implement the change on a clean branch from `origin/main` and run the applicable local checks (`dotnet build`/`dotnet run`, `python -m unittest`, etc.).
2. Push the branch, open the PR against `main`, and send the reviewer the PR URL, head SHA, scope summary, and actual check results.
3. The independent reviewer reviews the diff and runs the protected publication/merge script:

   ```powershell
   python (Join-Path $env:LOCALAPPDATA 'UGEVR-Merge-Steward\publish_and_merge.py') --worker-json $workerJson --reviewer $reviewerId --repo $reviewedCheckout
   ```

   This publishes GitHub's two required checks (`UGEVR / readiness` and `UGEVR / independent review`) and merges the PR.

## GPU / runtime queue workflow

Use `tools/validation_queue/validation_queue.py` to serialize exclusive GPU work behind one durable lease. See [tools/validation_queue/USAGE.md](../../tools/validation_queue/USAGE.md).

1. `submit <request.json>` — enqueue a ready job directly (no inbox/admission ceremony).
2. `claim --repo <checkout> --worker <name> [--id <id>]` — acquire the single GPU lease on a clean checkout at the exact commit SHA.
3. Execute the real test or game smoke run with the safety rails enabled.
4. Confirm process cleanup and save restoration, then run `complete` (with evidence paths), `fail`, or `release`.

## Non-negotiable safety rails

- **Disposable saves + save restoration**: real-game runs must use disposable save profiles and verify restoration before releasing the lease.
- **Clean game copies**: never mutate the user's installed game directory.
- **Process cleanup**: use Win32 Job Object cleanup and verify no stray game/runtime processes remain before completing or releasing a GPU lease.
- **Independent review**: GitHub requires both `UGEVR / readiness` and `UGEVR / independent review` on `main`.
- **Disposable .NET builds**: set `MSBUILDDISABLENODEREUSE=1` and `UseSharedCompilation=false` (or `-nr:false`) so build servers do not linger.
