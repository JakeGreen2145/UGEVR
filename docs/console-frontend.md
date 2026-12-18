# UGEVR console frontend

This read-only [#39](https://github.com/JakeGreen2145/UGEVR/issues/39) slice uses the public controller commands and the shared flat YAML parser. Build with the .NET 10 SDK on Windows. Pass the absolute path to a player executable or an existing game session directory.

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
$ui = 'frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe'
& $ui inspect 'X:\Games\Example\Example.exe'
& $ui session 'X:\Sessions\Example'
```

Press **R** and Enter to repeat the read. Enter alone exits. A controller read has a 20-second deadline. The first read error remains visible during refresh. Exit 0 indicates a successful read, including partial or unavailable states. Exit 2 indicates a failed read or invalid arguments.

Inspection summarizes architecture, Unity, scripting backend and loader evidence. Use the [full inspection report](installed-player-inspection.md) for individual files. The frontend never executes the selected game.

Session mode pins the first readable run ID, executable, PID and creation time. A change requires explicitly reopening the session, including when a starting session acquires its PID. The controller evaluates heartbeat freshness and identity. The frontend checks the live process image path and creation time before displaying engine, runtime, rendering or submission values. These are snapshots. They do not establish sustained rendering, stream delivery, headset image quality or input. Review the recorded cleanup and deployment states before retrying a failed launch.

Run the independent process and heartbeat fixtures with PowerShell 7.

```powershell
pwsh -NoProfile -File tests/Test-Frontend.ps1
```

The fixtures use a temporary receipt and the test shell as the live process. They require no installation or VR runtime. Provider handoff, running-process selection, session mutation, launch retry, persisted preferences, packaging and persistent installation remain open. Refresh repeats a read only. Use the [session controller](session-controller.md) for supported ownership-aware commands.
