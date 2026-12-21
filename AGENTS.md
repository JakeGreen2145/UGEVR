## Agent skills

Use the installed Matt Pocock skills for wayfinding and specification work. Do not install or invoke the TDD skill. Write sound code and run meaningful checks appropriate to each change.

### PR review and validation

Be maximally action-oriented: ship real code and real tests, not meta-paperwork or routing-only PRs.

- **Repo-only PRs**: run the applicable repository checks, open the PR, and hand it directly to an independent reviewer. No queue, lease, or routing PR required.
- **GPU / runtime PRs**: run offline checks yourself, then submit the GPU test directly through `tools/validation_queue/validation_queue.py submit` (single exclusive GPU lease).
- **Real safety rails**: preserve disposable saves + save restoration, clean game copies, Win32 Job Object process cleanup, and GitHub's two required checks (`UGEVR / readiness` and `UGEVR / independent review`).

Follow [PR readiness and validation](docs/agents/pr-validation.md) for the exact workflow.

### Issue tracker

Issues, specifications and wayfinding maps live in GitHub Issues for JakeGreen2145/UGEVR. See `docs/agents/issue-tracker.md`.

### Domain docs

Use one root `GLOSSARY.md` and `docs/adr/` for this project. Create them when terminology or decisions need recording. See `docs/agents/domain.md`.
