## Agent skills

Use the installed Matt Pocock skills for wayfinding and specification work. Do not install or invoke the TDD skill. Write sound code and run meaningful checks appropriate to each change.

### PR review and validation

Use trusted policy and test classification to determine the required checks and exclusive resources. Implementation workers run applicable repository checks and send actual results to the independent code reviewer. Repo-only work needs no validator, separate certification or validation status check, receipt, lease, or queue or coordinator handoff.

Queue only GPU or genuinely singleton or shared-resource work. For mixed PRs, run the repository checks yourself and queue only the exclusive portion. Submit a ready, executable job directly through the shared durable CLI once its prerequisites are met. Keep unfinished or blocked work outside the runnable queue. Preserve current safety holds, saves, authorizations, leases and history. Follow [PR readiness and validation](docs/agents/pr-validation.md) for classification and handoffs.

### Issue tracker

Issues, specifications and wayfinding maps live in GitHub Issues for JakeGreen2145/UGEVR. See `docs/agents/issue-tracker.md`.

### Domain docs

Use one root `GLOSSARY.md` and `docs/adr/` for this project. Create them when terminology or decisions need recording. See `docs/agents/domain.md`.
