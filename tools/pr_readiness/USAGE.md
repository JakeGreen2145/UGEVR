# Path-based PR readiness

`tools/pr_readiness/` classifies PRs deterministically from changed paths in [catalog.json](catalog.json) without hardcoded commit SHAs or per-PR routing tables.

## Worker runner

Run from a clean checkout at the PR head against the trusted base:

```powershell
python -I -S -B "$trustedRoot/tools/pr_readiness/worker.py" --author $actor --base $base --head $head --pr $pr --head-ref $branch
```

- `routing.plan(subject)` unions every matching `catalog.json` path glob into `tests` (`resource: "repo"`) and `exclusive` (`resource: "gpu" | "singleton" | "shared"`).
- Valid repository files that do not match a specific test glob still route cleanly as `route: "repo"` with baseline `integrity` coverage — no routing-only PR is required to add new files.
- Only unsafe/unrecognized paths (`policy.category(path) == "unknown"`), trial paths, or live `.github/workflows/*.yml` files route to `triage`.
- Standard output is canonical JSON (`subject` and `outcomes`) consumed by the reviewer's publication script for `UGEVR / readiness` and `UGEVR / independent review`.

## Tests

```powershell
python -B -m unittest tools.pr_readiness.test_policy tools.pr_readiness.test_single_app tools.pr_readiness.test_routing tools.pr_readiness.test_verify_repro tools.pr_readiness.test_supervisor_snapshot
```

See [docs/agents/pr-validation.md](../../docs/agents/pr-validation.md) and [tools/validation_queue/USAGE.md](../validation_queue/USAGE.md).
