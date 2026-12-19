# Session command console

Use `UGEVR.Frontend command-console <absolute session directory>` to inspect an existing controller session and select a temporary compatibility remedy. The console pins the run ID, executable, PID and process creation time when opened. Reopen it explicitly after a session changes.

| Command | Result |
| --- | --- |
| `help` | List the session provider's allowlisted commands. |
| `status` | Show controller status, reported errors and tilt query/change availability. |
| `get retain-game-tilt` | Read the Boolean setting that retains the game's pitch and roll in stereo. |
| `set retain-game-tilt true\|false` | Preview and confirm a temporary tilt change. |
| `quit` | Exit. End of input also exits. |

The read requires a fresh matching profile-session heartbeat and no outstanding command. Changes additionally require an owned, active session with rendering ready. Enter the displayed confirmation, which includes the run ID, current revision and desired value. The controller checks the expected revision under its command lock. A successful change requires an acknowledgement with the new value at that revision. To undo it, issue the same command with the previous value shown in the preview. Both operations affect only the running session.

If a command is pending or unconfirmed, inspect session status before retrying. No command is resent automatically. The console exposes this one UGEVR provider setting. Shell commands, raw engine calls, reflection and executable scripts are outside the command vocabulary.

## Opt in to startup commands

Pass `--startup <absolute YAML file>` on the console invocation for an already selected session directory. The file can live alongside an adaptation profile and must be explicitly supplied each time. Start the console once the controller has recorded the intended process identity. It does not launch a player.

```yaml
session-selected:
  - status
rendering-ready:
  - set retain-game-tilt true
  - get retain-game-tilt
```

The console validates the entire file before executing any entry. It accepts UTF-8, up to 8192 bytes, 256 characters per line and 16 commands. Use the phase names and indentation shown above, in order, with either phase optional. Blank lines and full-line comments are accepted. Each list item is a plain command from the table. `help` and `quit` are interactive only.

`session-selected` permits read-only commands as soon as the session identity is pinned. `rendering-ready` runs after the selected session reports engine, runtime and rendering readiness and at least one submitted pair. If needed, the existing controller selection operation waits up to 15 seconds on the same run and process. Scripted changes in this phase are explicitly selected by the supplied file and use the same revision and acknowledgement checks as interactive changes.

The first error stops the script and identifies the phase and line when applicable. Earlier acknowledged changes remain applied. The console enters interactive mode only after the script succeeds. Exit 0 reports success, 2 indicates refusal or an unconfirmed result, 3 indicates a readiness refusal and 4 indicates a pending command or readiness timeout.

## Export command metadata

Run `UGEVR.Frontend command-console <absolute session directory> --metadata` and redirect stdout to a YAML file if desired. The fixed-size schema reports the provider, command syntax, setting type and help, application phase, current value and separate read and change availability. Unavailable observations are explicit. The export excludes process identity, paths, logs and game object data.

## Offline verification

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
dotnet build controller/checks/UGEVR.Controller.Checks -c Release
python tests/check_frontend_command_console.py
```

The check uses a disposable console process and the public frontend and controller. Its receipts verify command publication and acknowledged setting values. Visual effects and headset delivery require separate evidence.
