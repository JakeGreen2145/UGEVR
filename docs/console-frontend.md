# UGEVR console frontend

For screenshots and a first session, see the [Windows user guide](user-guide.md). The console uses the public controller commands and the shared flat YAML parser. Build with the .NET 10 SDK on Windows. Use absolute paths for player executables and game session directories.

## Windows desktop library

Open `controller/UGEVR.Frontend.exe` in a trusted, extracted [development distribution](development-distribution.md).
To build and open the desktop app from the repository root on Windows, run

```powershell
dotnet build frontend/UGEVR.Frontend -c Release -p:UgevrDesktop=true
.\frontend\UGEVR.Frontend\bin\Release\net10.0-windows\UGEVR.Frontend.exe
```

You can also double-click that executable to open the library without a terminal.
For commands and scripts, use the adjacent `UGEVR.Frontend.Cli.exe` so the shell
waits for completion and reports the command's exit code.
The default build in `net10.0` provides the console commands and the SteamOS app.

Steam games appear as the scan finds them. Epic, GOG and Xbox results appear
as each store finishes, even while Steam is loading artwork. You can search or select games while
**Scanning for games…** is visible. Network libraries can take longer to finish.
The library offers Steam, Epic, GOG, Xbox and Manual filters. Steam discovery reads local library and install manifests and looks for a unique
executable with `UnityPlayer.dll` and a matching `*_Data` directory. Discovery
does not establish runtime support. Use **Add game** for ambiguous installs
or when Steam is absent. The library reads portrait covers and wide game banners
from Steam's local JPEG cache. Games without artwork show their titles instead.

Epic discovery checks both legacy `.item` manifests and the launcher’s per-user
`installations.jsonl` list. It skips incomplete installs and checks for a Unity
player before listing a game. The same game in both formats appears once.

For a different Steam install or a disposable test fixture, set
`UGEVR_STEAM_ROOT` to its absolute local path for the desktop frontend process.
This changes only the Steam scan. To limit Epic discovery to a specific directory
of `.item` manifests, set `UGEVR_EPIC_MANIFESTS` to that directory.
Discovery never starts Steam or writes its files. Selecting a detected
executable already in the library preserves its existing game profile.

For a clean Mono candidate, review the selected game and profile. **Set up and launch in VR**
uses the package's [temporary deployment](session-deployment.md) for this launch.
**Show Details** identifies the deployment plan. Cancel leaves the game untouched.
The launcher checks the package manifest. Windows releases use native deployment. Script-based packages require PowerShell 7.
These checks catch installation errors and do not authenticate the publisher.
The controller refuses conflicting files and restores unchanged files it added after exit.
If restoration fails, check the session's deployment receipt and resolve the conflict
before launching that copy again. External edits are preserved.

The session bar shows **VR connected** while a ready runtime waits for stereo
submissions. **VR rendering** requires an active session, a fresh matching
injector report and at least one submitted stereo pair. It does not verify
headset delivery. **Turn off VR** leaves the game running. Exit the game
normally and wait for cleanup. After temporary setup is restored, choose
**Launch in VR** to review the saved profile again.

After a supervisor crash, close the game and [restore the temporary deployment](session-deployment.md)
using the original session directory. The library checks that both recorded processes
have exited and that the receipt shows restoration for the same game folder. Prepared
games need only the process checks. A fresh launch review leaves the old session intact.

An existing pinned Mono installation uses **Launch in VR** with no deployment.
A standalone build with `-p:UgevrDesktop=true` can use prepared games. It needs the
extracted package layout to set up a clean game. For an eligible IL2CPP player, desktop setup verifies the separate native `payload-il2cpp` directory and keeps the player's default graphics API (D3D11 or D3D12). See [native IL2CPP sessions](installed-player-inspection.md#experimental-native-il2cpp-sessions).

If preflight refuses before a session is created, the library displays the reason
and enables **Retry preflight**. Correct the reported condition, then choose
that action to inspect the selected executable again and review a fresh launch.
The first refusal stays visible during recovery and in the new review's details.
If a session already exists, use its status and recovery controls.

## Review a shared package

Run `UGEVR.Frontend import-profile --storage-root PATH --game-id ID --build-sha256 HASH --archive PATH.zip` with absolute paths. Review the destination, profile, build and shared setting changes. Enter the displayed confirmation to publish. Any other input cancels. Keep the rollback ID when replacing a file. See [package review](profile-packages.md#review-before-import).

To keep selected installed values in a replacement, pass `--keep-shared KEY[,KEY]` and review the current, package and result values before confirming. See [shared overrides](profile-packages.md#keep-selected-shared-overrides).

Use `convert-uevr-profile` to review a full UEVR config and create a ZIP containing the selected setting. Then use `import-profile` to review that ZIP against the destination store. See [UEVR conversion](uevr-profile-conversion.md).

### Review and select package components

For a v2 ZIP, `import-profile` lists executable component paths, byte counts and digests along with the settings changes. Type the displayed `IMPORT SETTINGS <game-id>` phrase to confirm a settings-only import. V1 ZIPs still use `IMPORT <game-id>`.

After explicitly selecting the Lua component, use `request-lua-component --storage-root PATH --game-id ID --build-sha256 HASH --profile-id GUID --archive PATH.zip --host-id HASH` for an approved controlled host. Review the exact host, package, and Lua digests and type `ISSUE LUA REQUEST` to receive one request ID. Give it to that host through its manual approval prompt. The console only issues the request. See [controlled Lua host requests](profile-packages.md#issue-one-request-to-a-controlled-lua-host).

In a source checkout set `$ui` to `frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe`.

```powershell
$scope = @('--storage-root', 'C:\VR\player', '--game-id', 'steam:383870', '--archive', 'C:\VR\components.zip')
& $ui review-components @scope --build-sha256 $build
& $ui review-components @scope --build-sha256 $build --select lua
& $ui revoke-component @scope --component lua
```

Review without `--select` reads only. To record an offline choice, review the ZIP digest, component digest and displayed scope, then type `SELECT lua` for the example above. If the ZIP changes during confirmation, reopen the review. The console identifies a stale selection separately from an unselected or revoked component. Selection conveys no publisher trust and cannot authorize code execution.

Use `REVOKE lua` to confirm revocation for the displayed path and kind, even if the ZIP is missing. Use the exact normalized archive path spelling shown when you selected it. A different path can have its own selection even when it opens the same file. Store and game also scope the change. Revocation invalidates earlier reviews for that scope. See [the component package format](profile-packages.md#version-2-executable-disclosure).

## Select an object

Use [select-object](object-authoring.md#select-a-camera-object-from-the-desktop) to filter a private camera hierarchy snapshot and save one build-specific selector after confirmation. This operation does not change live objects.

## Read-only views

In an extracted development package use `controller/UGEVR.Frontend.Cli.exe`. For [optional persistent installation](persistent-installation.md) use the separate maintenance script. The following build commands are for a source checkout.

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
$ui = 'frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe'
& $ui inspect 'X:\Games\Example\Example.exe'
& $ui session 'X:\Sessions\Example'
```

Press **R** and Enter to repeat the read. Enter alone exits. A controller read has a 20-second deadline. The first read error remains visible during refresh. Exit 0 indicates a successful read, including partial or unavailable states. Exit 2 indicates a failed read or invalid arguments.

Inspection summarizes architecture, Unity, scripting backend and loader evidence. When available, it shows the adapter route, inspected input fingerprint and next step. A Mono candidate still requires runtime verification. Use the [full inspection report](installed-player-inspection.md) for individual files and missing method signatures. Inspection never executes the selected game.

Session mode pins the first readable run ID, executable, PID and creation time. A change requires explicitly reopening the session, including when a starting session acquires its PID. The controller evaluates heartbeat freshness and identity. The frontend checks the live process image path and creation time before displaying engine, runtime, rendering or submission values. These are snapshots. They do not establish sustained rendering, stream delivery, headset image quality or input. Review the recorded cleanup and deployment states before retrying a failed launch.

### Check Unity callback progress

When a fresh heartbeat for the selected process reports Unity callbacks, the session view shows their state, epoch, thread ID, update count and end-of-frame count. Startup needs two updates before the engine reports ready. If callbacks are suspended, resume the player and refresh. If they have stopped, review cleanup before launching again.

Press **R** and Enter to compare consecutive running samples. **Since refresh** shows the change in each counter. Reading the same heartbeat twice can show no change even in a healthy game. Wait for a new heartbeat before investigating a stall. A changed thread or epoch, decreasing counters, a failed read or a gap in trusted running samples starts a new comparison. Callback counts measure Unity activity. Check stereo pair submissions and stream status separately.

## Launch a selected player

From an extracted [development package](development-distribution.md), choose a clean game copy and a fresh session directory outside the game. Review the executable, loader evidence, deployment paths and any explicit replacements. The console shows the number of game arguments without echoing their contents.

```powershell
./controller/UGEVR.Frontend.Cli.exe launch `
    --exe 'C:\Games\Example\Example.exe' `
    --game-root 'C:\Games\Example' `
    --session-dir 'C:\UGEVR\sessions\example-new' `
    --distribution-root "$PWD/payload" `
    --deployment-script "$PWD/scripts/Deploy-Session.ps1" `
    --game-arg '-force-d3d11'
```

Type `LAUNCH Example.exe` for this example. Enter cancels without creating a session. The frontend requires a complete Mono or IL2CPP candidate inspection with a matching loader or clean target and passes the displayed adapter fingerprint to the controller. The controller checks it again before creating the session. A changed player or mismatched explicit `--expected-adapter-sha256` requires another review. The fingerprint covers [inspected binary inputs](installed-player-inspection.md), excluding configuration and the selected deployment payload.

Use `--prepared true` without deployment options only for a player that already has the injector. Use [retry-launch](#retry-a-completed-launch) for an earlier run. Both commands use the same exit codes. After a timeout or unconfirmed result, check the new session before trying again.

For a prepared player started through a trusted launcher that implements the
controller receipt protocol, use the [cooperative provider workflow](frontend-provider.md).

## Select a controller session

Use `wait-session` with an existing or upcoming controller launch. The directory may be absent when waiting begins. No game is launched, attached or changed.

```powershell
& $ui wait-session --session-dir 'X:\Sessions\Example' --exe 'X:\Games\Example\Example.exe' --timeout-seconds 60
```

For a specific launch, add `--expected-run-id GUID`. For a known running game, supply both `--process-id PID` and `--process-start-utc-ticks TICKS` from the intended process. A PID alone can be reused. The wait defaults to 30 seconds and accepts 1 through 300 seconds. The frontend gives the controller an additional 20 seconds to start and return its result.

Selection requires an active controller-owned process, a fresh matching injector heartbeat and engine and runtime readiness. Add `--wait-for-render true` to require active rendering with at least one submitted stereo pair. Neither mode confirms headset delivery. After selection, **R** reads status for the pinned run and process without repeating selection. Reopen the view explicitly for a replacement run.

The initial wait returns exit 3 on a mismatch or terminal session and exit 4 on timeout. The screen shows the controller reason and a next check. Exit 2 indicates invalid arguments, a failed read or a changed identity on refresh. Once selected, exit 0 means the last read succeeded. A refreshed session can show lost readiness.

## Display preferences

Choose **spacious** to leave a blank line after each field or **compact** for adjacent rows. **Expanded** labels spell out fields such as process identifier and stereo pairs submitted. **Short** labels keep the original aligned columns. The choices apply to subsequent inspection, session and recovery screens. They leave every confirmation and command unchanged.

```powershell
& $ui preferences show
& $ui preferences save spacious expanded
& $ui preferences reset
```

The first save creates `%LOCALAPPDATA%\UGEVR\Frontend\preferences.yaml`. Reset writes the defaults shown below if a preferences file already exists. Reading defaults creates no file. Set `UGEVR_FRONTEND_HOME` to an absolute directory to isolate settings for tests. These three flat YAML fields are the entire schema. The frontend never saves a target, session, command or automatic launch choice.

```yaml
schema_version: "1"
spacing: "compact"
labels: "short"
```

Save and reset use an exclusive writer lock and atomic replacement. If a preferences file is malformed, unreadable or has an unsupported schema, the frontend warns and displays built-in defaults. Preference commands return exit 2 and preserve the file. Review it and move it aside before saving a replacement.

## Disable VR for the selected run

```powershell
& $ui disable 'X:\Sessions\Example'
```

Check the displayed executable, process and run. Type `DISABLE` followed by a space and the exact run ID shown. Any other response cancels. The frontend checks for an active owned process, matching image and creation time, and a fresh injector before and after confirmation. Each disable request includes the expected run ID and a five-second controller timeout. Disable leaves the game and deployment in place.

If the controller reports a pending revision or acknowledges it while rendering remains active, **R** reviews the first result and checks whether one retry is safe. Enter exits. An outstanding command blocks retry. A late acknowledgement with rendering inactive ends the operation successfully without another request. Only an acknowledged revision that remains current with rendering active can be retried. Type the full `DISABLE` confirmation again. The frontend rechecks identity and status, then the controller checks the expected revision under its writer lock. A changed run, process or command blocks retry. A missing or ambiguous receipt provides no retry option. There is no automatic resend.

Exit 0 requires the same identity, a fresh acknowledgement for the new requested revision and a report of inactive rendering. This does not establish input release or restoration. Exit 4 means the request is pending. Exit 2 means cancelled, refused or unconfirmed. After an unconfirmed or pending request, check session status before acting again. A command may have reached the game even if the controller timed out.

## Request game exit

Save your progress first. Run `UGEVR.Frontend stop <absolute-session-directory>` and type `STOP` followed by a space and the displayed run ID. Enter alone cancels. The frontend checks ownership and the live process again after confirmation. It can request a graceful exit for an active, waiting or failed session even if its injector is unresponsive. It never requests forced termination.

The receipt separates disable acknowledgement, process exit, cleanup and deployment restoration. Exit 0 requires confirmed exit and completed cleanup, with deployment restored or inapplicable. A pending disable does not prove input release. Exit 4 means stop is pending. Inspect the session before trying another action.

For a fresh matching profile session, the status screen also shows the render scale, tracking units, tilt, camera offset and last acknowledged command revision. See [profile preview and apply](profiles.md) to review saved changes.

## Edit saved settings

Use an absolute store path and the canonical game ID. Start without a setting to list the resolved values, source layers and application requirements. These values exclude launch presets and temporary session overrides.

```powershell
$profileArgs = @('edit-profile', '--storage-root', 'X:\Profiles', '--game-id', 'steam:383870', '--scope', 'personal')
& $ui @profileArgs
& $ui @profileArgs --setting Tracking.BaseYHalfLifeMs --value 100
& $ui @profileArgs --setting Tracking.BaseYHalfLifeMs --reset true
```

Each edit shows the selected file, stored value, effective value before and after the edit, and the confirmation text. Enter cancels. A reset removes only the named key from the selected layer. The global layer affects every game in the store. A higher-priority value can mask an edit.

The setting list includes each supported field's type, built-in default, effective source and application phase. To review clearing all overrides in one scope, omit `--setting` and supply `--reset true`:

```powershell
& $ui @profileArgs --reset true
```

The preview lists every stored override in that scope and the effective value before and after for the selected game. Confirm with `RESET ALL personal <revision>` or `RESET ALL global <revision>` as displayed. A global reset clears overrides for the entire store. After confirmation, the store checks the preview while holding the global, personal and shared writer locks. A busy writer or changed preview requires another review. An empty scope requires no write.

The frontend rechecks the preview before saving. The controller checks the selected layer revision under its write lock. Other layers can change independently. Saving does not change a running session. Use the review command below to apply eligible live settings or restart for settings such as camera smoothing.

## Review saved settings

Use the same profile store, game ID and optional session overlay as the running game. The session must own the live process and have a fresh, actively rendering injector with no pending command.

```powershell
& $ui review-profile --session-dir 'X:\Sessions\current' --game-id 'steam:383870' --storage-root 'X:\Profiles'
```

The comparison lists current and resolved values, their selected sources and which changes require a restart. The render scale in the session summary is the current allocation. The comparison shows the configured choice, which may delegate to the plugin.

For a live-only change, type `APPLY` followed by a space and the displayed run ID. Enter cancels. The frontend rechecks session identity and revision. The controller recomputes the [reviewed plan](profiles.md#review-and-apply-saved-changes) under its command locks. A changed plan requires another review. Any restart requirement leaves the entire command unapplied.

Exit 0 means unchanged or acknowledged. Exit 2 means cancelled, refused or unconfirmed. Exit 4 distinguishes a required restart from a pending command in the output. Inspect the session before retrying a pending operation.

## Retry a completed launch

Use a new session directory and select the executable again. Provide the launch options explicitly. For an already prepared player, run the following command.

```powershell
& $ui retry-launch --retry-session-dir 'X:\Sessions\previous' --session-dir 'X:\Sessions\retry' --exe 'X:\Games\Example\Example.exe' --prepared true
```

Review the prior failure, executable and new destination. For transient deployment, specify the game root, distribution root and trusted deployment script again. The frontend lists explicit replacement choices and the number of game arguments. No options are copied from the previous session.

Type `RETRY` followed by a space and the displayed run ID to start once. Enter cancels. The frontend reads the process identity again and the [controller](session-controller.md#retry-a-launch-explicitly) checks the old run, cleanup, restoration, executable hash and any recorded adapter identity before creating the new session. The original receipt stays in place.

Exit 0 means the requested readiness was reached. Exit 3 means the launch failed or stopped before readiness. Exit 4 means readiness timed out. Exit 2 means cancelled, refused or unconfirmed. Inspect the new session after a timeout or unconfirmed launch because the player may still be running.

## Checks and limits

Run the independent process and heartbeat fixtures with PowerShell 7.

```powershell
pwsh -NoProfile -File tests/Test-Frontend.ps1
python tests/check_frontend_launch.py
pwsh -NoProfile -File tests/Test-FrontendRetry.ps1
dotnet build controller/checks/UGEVR.Controller.Checks -c Release
python tests/check_frontend_profile.py
pwsh -NoProfile -File tests/Test-FrontendPreferences.ps1
pwsh -NoProfile -File tests/Test-FrontendSelection.ps1
```

The fixtures use temporary preferences and receipts, the test shell and a disposable console process. They require no installation or VR runtime. The controller supports [cooperative launcher handoff](session-controller.md#launch-through-a-cooperative-provider) for prepared players. Attachment to arbitrary running processes remains unavailable. Refresh repeats a read only.
