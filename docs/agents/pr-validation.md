# PR readiness and validation

Keep validation fast, deterministic, and script-driven. Never spend agent turns on manual manifest cross-checks or multi-agent ceremony.

## Resource classification and exclusive queue

Run self-contained checks on the implementation machine. Only GPU work or work that actually occupies a shared resource needs exclusive execution. Use the queue for that portion of a mixed change. A runtime source path alone does not require a live test.

## The 4-step pipeline

### Step 1: Implement (coding lane)
- Branch cleanly from `origin/main`.
- Run Unity/IL2CPP player builds and `.NET` builds on the coding lane — **never on GPU Singleton** (keep GPU Singleton exclusively for live GPU execution).
- For disposable `.NET` builds, `tools/check_and_pr.py` automatically sets `MSBUILDDISABLENODEREUSE=1`, `-p:UseSharedCompilation=false`, and `-nr:false` so Roslyn `VBCSCompiler` never lingers.

### Step 2: Auto-check & open PR (`tools/check_and_pr.py`)
Run one command from your branch:

```powershell
python tools/check_and_pr.py --open-pr --comment-pr
```

This deterministically selects local offline checks from changed files (`py_compile`, JSON/Markdown sanity, targeted Python unit tests, targeted `dotnet build`), prints a pass/fail table, opens or reuses the GitHub PR, and attaches the check summary as a PR comment. GitHub Actions ([.github/workflows/ci.yml](../../.github/workflows/ci.yml)) also runs the `tools/` Python test suite automatically on every PR.

### Step 3: Self-verifying GPU run (`tools/gpu_run.py`, runtime/GPU PRs only)
Skip this step completely for repo-only PRs (docs, tooling, unit tests, offline contracts).

For GPU/runtime PRs, run ONE self-verifying command on `GPU Singleton`:

```powershell
python tools/gpu_run.py --repo <checkout> --game-dir <clean-copy> --save-dir <saves> --artifact-dir <out> --comment-pr <PR> -- <gpu-test-command>
```

`tools/gpu_run.py` wraps [tools/validation_queue/validation_queue.py](../../tools/validation_queue/validation_queue.py) and enforces every safety rail in code:
- **Clean game copy guard**: rejects any `--game-dir` inside `steamapps\common` before acquiring the lease.
- **Disposable save isolation & restoration**: backs up `--save-dir`, runs against a disposable copy, restores the original tree in `finally:`, and verifies byte-for-byte SHA-256 parity.
- **Single exclusive GPU lease**: submits/claims on a clean checkout at the exact commit SHA and holds the lease token strictly in memory.
- **Win32 Job Object teardown**: runs the command inside a `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` Job Object, terminates the entire process tree on exit/timeout, and checks `--watch-process` for stray processes.
- **Raw dump purge**: automatically deletes raw `.bmp`, `.depth`, and `.raw` dumps inside `--artifact-dir` after reading `--metrics-json` (use `--keep-raw` only when debugging).
- **Compact PR result**: emits ONE JSON/Markdown block and posts it straight to the PR.

### Step 4: Independent Review & Merge
- ONE independent GitHub PR review by `Reviewer` (reading the diff, CI results, and PR comment summary).
- Merge directly via `gh pr merge` (or the protected merge steward script for GitHub's two required checks `UGEVR / readiness` and `UGEVR / independent review`):

```powershell
python (Join-Path $env:LOCALAPPDATA 'UGEVR-Merge-Steward\publish_and_merge.py') --worker-json $workerJson --reviewer $reviewerId --repo $reviewedCheckout
```

## Explicitly forbidden anti-patterns
- **No SHA-pinned activation manifests** or per-PR routing tables.
- **No "sole independent disposition writer" roles** — `tools/gpu_run.py` is self-verifying.
- **No multi-agent offline concurrence chains** (e.g. `GPU Singleton -> Reviewer -> UI -> Reviewer`) for diagnostics or log cross-checks.
- **No standalone doc/preflight/routing-only PRs** — ship real code and real tests together.
- **No Unity/IL2CPP builds on GPU Singleton** — build on the coding lane, execute on GPU Singleton.
