## Agent skills

Use the installed Matt Pocock skills for wayfinding and specification work. Do not install or invoke the TDD skill. Write sound code and run meaningful checks appropriate to each change.

### Lean 4-Step PR & Validation Pipeline

Prefer basic deterministic scripts and GitHub PR checks over multi-agent turns. Zero bureaucracy.

1. **Implement:** Code on a clean feature branch from `origin/main`. Run Unity/IL2CPP and `.NET` builds on the coding lane — never on `GPU Singleton`.
2. **Auto-check & PR:** Run `python tools/check_and_pr.py --open-pr --comment-pr` to run changed-file offline checks and open/update the GitHub PR with the exact check summary attached.
3. **Self-verifying GPU run (runtime/GPU PRs only):** Run ONE command via `python tools/gpu_run.py` (wrapping `tools/validation_queue/validation_queue.py`) and post the single compact result block to the PR (`--comment-pr`). All safety rails are enforced in code — no second-agent verification or disposition handoffs.
4. **Review & Merge:** ONE independent GitHub PR review by `Reviewer`, then direct `gh pr merge` (with GitHub's required checks `UGEVR / readiness` and `UGEVR / independent review`).

**Explicitly forbidden:**
- SHA-pinned activation manifests or per-PR routing tables
- "Sole independent disposition writer" roles
- Multi-agent offline concurrence chains for diagnostics (e.g. `GPU Singleton -> Reviewer -> UI -> Reviewer`)
- Standalone doc/preflight/routing-only PRs

Follow [PR readiness and validation](docs/agents/pr-validation.md) for details and exact CLI usage.

### Issue tracker

Issues, specifications and wayfinding maps live in GitHub Issues for JakeGreen2145/UGEVR. See `docs/agents/issue-tracker.md`.

### Domain docs

Use one root `GLOSSARY.md` and `docs/adr/` for this project. Create them when terminology or decisions need recording. See `docs/agents/domain.md`.
