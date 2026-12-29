# Launch a prepared player through a cooperative provider

Use this workflow when you have prepared a player with the startup loader and
injector and have a trusted local launcher that implements the
[cooperative receipt protocol](session-controller.md#launch-through-a-cooperative-provider).
The frontend uses the same Mono or IL2CPP candidate inspection as direct startup for a
new launch. File inspection supplies a preflight result. It establishes neither
loader compatibility nor runtime readiness.

```powershell
$ui = './controller/UGEVR.Frontend.Cli.exe'
& $ui launch --prepared true --provider-exe 'C:\Tools\CooperativeLauncher.exe' `
    --exe 'C:\Games\Example\Example.exe' --session-dir 'C:\UGEVR\sessions\cooperative-1' `
    --timeout-seconds 45 --wait-for-render true
```

Review the provider executable and SHA-256, selected player, and new session
directory. Type `LAUNCH VIA CooperativeLauncher.exe Example.exe` for this
example. Enter cancels before launch. The frontend checks the provider bytes
again before sending the launch request. The controller checks the inspected
player inputs and rejects deployment options for this route. Any
`--game-arg` values follow the selected player path in the provider arguments.
Use this route with a launcher that understands those arguments.

The provider starts first and can exit before the player is ready. The launch
result and `session <absolute session directory>` show the separate provider and
player executable paths, PIDs and UTC process creation ticks. The provider's
PID records the launcher identity. The controller verifies the selected
player's path, PID, creation time and injector heartbeat before taking
ownership. A still-pending or refused receipt grants no player recovery.

| Result | Meaning |
| --- | --- |
| 0 | The controller reported the requested readiness for the verified player. Review engine, runtime, rendering, pair and stream states independently. |
| 2 | The frontend declined to launch, the controller refused before launch, or identity could not be confirmed. |
| 3 | The controller reported that the session failed or stopped before readiness. Check the handoff, error and cleanup fields. |
| 4 | The readiness wait expired. The handoff may still be pending, or an owned player may be waiting on the requested readiness. Inspect current session status before retrying. |
| 130 | The controller acknowledged cancellation of the launch wait. Check current ownership and cleanup separately. |

During a foreground launch, Ctrl+C lets the controller request cancellation and
record the session outcome. A missing, stale or wrong target can leave a
separately launched process alive and unowned. The frontend cannot adopt or
stop that process. This protocol does not handle arbitrary running processes,
Steam client launch, or general IL2CPP attachment.

For a verified, matching owned player, use the existing
[disable and stop actions](console-frontend.md#request-game-exit). Each confirms
the selected run. The frontend requests graceful stop and reports the
controller's cleanup result. A reviewed prior owned session with confirmed
exit and cleanup can use `retry-launch` with a new directory and explicitly
supplied `--prepared true --provider-exe PATH`. Confirm
`RETRY VIA <provider filename> <prior run ID>`. The old receipt is preserved.

## Offline checks

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
dotnet build tests/fixtures/FrontendProvider -c Release
python tests/check_frontend_provider.py
```

The fixture uses disposable launcher and player console processes and the real
frontend and controller commands. It exercises refusal, cancellation,
stale or wrong identity, partial readiness, disable, graceful stop and retry.
Runtime, gameplay and headset delivery need separate evidence.
