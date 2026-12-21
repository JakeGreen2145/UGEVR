# Desktop validation queue

`tools/validation_queue/validation_queue.py` is a durable local JSON queue with an OS file lock and a single exclusive GPU lease.

- Default registry on Windows: `%LOCALAPPDATA%\UGEVR\validation-queue\queue.json` (elsewhere: `~/.local/state/UGEVR/validation-queue/queue.json`).
- Pass `--queue <path>` for isolated tests.

## Commands

```powershell
$q = 'tools/validation_queue/validation_queue.py'

python $q init
python $q submit request.json                              # Enqueue directly (alias: enqueue)
python $q list [--repo CHECKOUT]                           # Show items and active lease (omits token)
python $q next [--repo CHECKOUT]                           # Highest-priority ready item + blockers
python $q inspect ID                                       # Inspect one request
python $q claim --repo CHECKOUT --worker NAME [--id ID]    # Acquire the single exclusive GPU lease
python $q complete ID --token TOKEN --result result.json   # Record pass and release lease
python $q fail ID --token TOKEN --result result.json       # Record failure and release lease
python $q release ID --token TOKEN --cleanup-verified --reason REASON [--cleanup-receipt PATH]
python $q recover ID --attempt N --cleanup-confirmed --reason REASON
python $q retry ID --reason REASON                         # Requeue a failed/interrupted item
python $q retire ID --reason REASON                        # Retire a queued item
python $q verify-gate GATE --commit SHA --evidence PATH
python $q revoke-gate GATE --commit SHA --reason REASON
```

## Safety rules

- **Single exclusive lease**: only one GPU/exclusive job may run at a time; `claim` verifies a clean Git checkout at the exact request commit SHA, and `complete` verifies it did not drift.
- **Gameplay save isolation**: `kind: "gameplay"` requests require a verified `save-isolation` gate prerequisite for the request commit.
- **Physical hold**: `kind: "physical"` requests remain `physical_deferred`.
- **Clean release**: confirm process cleanup and save restoration before calling `complete`, `fail`, `release`, or `recover`.

## Tests

```powershell
python -B -m unittest discover -s tools/validation_queue -v
```

See [schema.json](schema.json) and [docs/agents/pr-validation.md](../../docs/agents/pr-validation.md).
