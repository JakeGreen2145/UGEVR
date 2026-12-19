# Controlled OpenVR panel validation

This fixture runs the production panel in one purpose-built Unity 2019.4.31f1 Windows x64 Built-in Mono D3D11 player. It uses a standalone injector launch and a synthetic pointer registered by a separate BepInEx plugin. The scene has one perspective camera with a black clear color and independently counts Unity legacy mouse presses and Submit edges. Keep both channels neutral throughout the trial. These counters cover the fixture's input routes.

## Offline preparation

Use the pinned BepInEx 5.4.23.5 references, locally installed Unity 2019.4.31f1 reference modules, .NET SDK and Python with Pillow and PyYAML. Populate BepInEx with the existing Fetch-Dependencies script if needed. The default Prepare invocation compiles the injector, editor builder, scene component and host against local references, and stages a fresh Unity project under build. Keep the printed path.

~~~powershell
.\diagnostics\RecenterPanelValidation\Prepare.ps1
python -B diagnostics/RecenterPanelValidation/verify.py --self-test
python -B diagnostics/RecenterPanelValidation/test_stage.py
.\diagnostics\RecenterPanelValidation\Test-Preflight.ps1
~~~

The offline checks cover known pixel bounds, asymmetric canted projection, vertical inversion, incorrect color state, missing isolation, a non-simulator identity, an occupied simulator, archive inventory mismatches, an extra plugin and attempts to replace the fixture executable or assembly.

## Exclusive runtime replay

SteamVR-backed work is held pending review of the private driver allowlist and fresh authorization. The prior package-resolution failure and the later simulator isolation refusal remain separate attempts. The retained server log for the second attempt records both unityvrtest and SlimeVR.

For the authorized validation worker, use a licensed Unity 2019.4.31f1 editor with Windows Mono support, a clean development distribution ZIP with disk logging enabled, its SHA-256 from a trusted build receipt, and the repository VRProbe Release build. Use a dedicated PowerShell with all SteamVR processes stopped before starting the isolated test headset. The runner checks the registry and settings, fresh runtime process identity and exact simulator serial before each launch. Use a clean shell without controller session or profile settings, keep the player foreground and avoid gameplay inputs. The editor build may take up to four minutes and each attempt has a 65-second cap. Budget roughly 6 to 10 minutes including SteamVR startup, movement and evidence handling.

The private bootstrap registry lists only unityvrtest. The private settings disable multiple-driver activation and disable the drivers discovered under the selected SteamVR installation. The independent SteamVR 2.19.7 server-log audit must find exactly the expected simulator provider. The panel runner checks it before probing, after probing, before writing the simulator pose and after player exit. The private bootstrap snapshot, path-registry hash and simulator DLL hash remain pinned. The settings comparison allows only the recorded DesktopUI, GpuSpeed, LastKnown and six SteamVR UI persistence fields to change.

~~~powershell
.\diagnostics\RecenterPanelValidation\Prepare.ps1 -BuildPlayer
$project = '<printed project directory>'
$archive = '<clean development distribution ZIP>'
$sha256 = '<archive SHA-256 from trusted build receipt>'
. .\scripts\Use-IsolatedTestHeadset.ps1 -CantedEyes -SimulateHands -ObservedLayout -StartMonitorWithSlowShutdown
foreach ($case in 'off','recenter','close','loss','epoch') {
    .\diagnostics\RecenterPanelValidation\Run.ps1 -Project $project -Archive $archive -ArchiveSha256 $sha256 -Scenario $case
}
.\scripts\Stop-IsolatedTestHeadset.ps1
~~~

Wait for the isolated monitor, server and compositor before beginning the attempts. For recenter, begin with a static simulator pose and keep the player foreground. At PANEL_MOVE the runner verifies the current isolated server and its worktree pose-file receipt, commands one 8 cm lateral translation, and restores the original pose bytes after the player exits. The driver must be built in the validation worktree. Keep the motion and restoration receipts alongside the measured hover, press and terminal poses. On refusal or timeout, preserve the first failing attempt directory. Each attempt verifies the trusted archive hash and manifest inventory, rejects fixture path collisions and hashes the staged files. A timeout stops only the owned player and records a failure. The exclusive worker owns SteamVR teardown and reports it separately.

Archive the staged hashes, simulator probe and isolation receipts, per-case final driver audit, player exit receipt, player.log, BepInEx/LogOutput.log, injector configuration and UnityVR-evidence. Keep the matching editor log and distribution manifest. After isolated shutdown, retain the completed private vrserver.txt and its SHA-256. Run the shared audit with the recorded server PID, config directory, runtime directory and simulator DLL path, and pass `-RequireExit -ExpectedSha256 <retained digest>`. Preserve the completed audit beside the shutdown receipt. Replay any attempt with the pure evidence reader.

~~~powershell
python -B diagnostics/RecenterPanelValidation/verify.py '<attempt directory>' recenter
~~~

## Acceptance

Before motion, the runner flushes the original and expected moved bytes and pose-file identity into the attempt's simulator-motion.json. Each replay requires the worktree pose to match the committed pose. If interrupted, stop the panel player and isolated runtime through the authorized workflow, preserve the attempt, then run the recovery command from the same worktree.

~~~powershell
.\diagnostics\RecenterPanelValidation\Recover-Pose.ps1 -Attempt '<interrupted attempt directory>'
~~~

Recovery accepts the exact moved bytes or an already restored original on the recorded target. It refuses changed file identity, reparse points and unexpected bytes, including a possible interrupted partial write. If it refuses, keep the journal and current file for inspection before authorizing any manual repair.

- The default-off run refuses registration and produces baseline and refusal captures. The other runs accept one registration and refuse the duplicate. Readable failure logs and exit receipts identify the first failed stage.
- Baseline and terminal pairs contain only black. Hover and pressed receipts match the host's exact generation and frame. Both eyes have the expected projected bounds and distinct disparity, upright glyph color and the selected button's hover or pressed color. The reader projects test pixels from raw OpenVR optics and the captured opening and current heads. It checks bounding boxes within four pixels and interior RGB within eight levels.
- Recenter records exactly one applied action, matches the terminal head pose and shows motion between the hover and press pairs. Close only dismisses. Exclusive-pointer loss and origin epoch change cancel the held press. No canceled or refused attempt changes origin.
- The scene reports nonzero input polling frames with zero mouse and Submit edges. A separate counter using the same counting function must record one known edge from a synthetic boolean sequence. This control exercises counting logic. Unity input delivery is observed through the live polling counters. The exact material and texture observed during press are destroyed before application quit. No callback resumes after retirement, the game quit callback runs, and the player exits zero within the deadline.

The retained eye PNGs are injector eye targets. Compositor output, headset readability, physical pointer ownership and production GPU-idle guarantees require separate evidence. This replay exercises synthetic pointer authority loss and origin epoch change, with player teardown after panel retirement.

## Controlled build refusal at a7a98e2

Offline reference compilation, staging controls, pixel replay controls and
simulator admission and recovery checks passed. The clean distribution
archive `X:\u49panel-a7a98e2.zip` had SHA-256
`324fe1a0b98dacaba946b1508e9bfb9050d4900c5cf69aa63bcc7eba040b91ed`.

The single authorized editor build exited 1 while resolving
`com.unity.modules.inputlegacy@1.0.0`. Unity reported the package was
unavailable. The attempt stopped after 8.23 s, before a player build or
SteamVR startup. The tracked checkout and simulator pose bytes matched
their original state and no owned process remained. The queue recorded a
failure. All five player cases remain unverified.

The run receipt is `X:\u49panel-a7a98e2-run.json`. The editor log in
`build/panel-validation-0a79945a615648fc87c1ce0c1e10d326` has SHA-256
`77f9edbfb076192939f0ca7dd617a32999b4b7e2b749c640b27533fd2d0ef77b`.

## Controlled runtime admission refusal at c388151

The corrected Unity 2019.4.31f1 player built in 16.75 s from a fresh
project. The first case stopped before player launch because the isolated
SteamVR settings changed during staging. SteamVR persisted hardware and
UI fields in its private settings. The server log recorded the expected
simulated headset serial and showed both `unityvrtest` and `SlimeVR`
loaded. The case's own serial probe was never reached. The loaded driver
inventory fails exclusive isolation. Further SteamVR-backed validation
is on hold pending a reviewed driver allowlist and fresh authorization.

The isolated runtime exited gracefully in 41.44 s with no remaining
processes. The pose bytes and checkout matched their original state.
The queue recorded failure after 81.55 s total. All five panel cases
remain unverified.

The run receipt is `X:\u49panel-c388151-run.json`, SHA-256
`12d81dcc0113831d8e9236c797754a8f6901a4f667748917eceead2c507c9787`.
The private registry, config and server log are in
`evidence/openvr-12bd572dd32e4c7c84439c6232d1d0cb`. The server log
SHA-256 is
`77a773f74da0fe3c33e201d0196dbad3c8e6e847b64df5d12221b9945f50e1c0`.

## Controlled driver inventory refusal at 3b5b645

The private bootstrap allowed only unityvrtest, disabled multiple-driver
activation, and explicitly disabled all 16 discovered runtime driver
identities. The fresh fixture built successfully. The server still
loaded both unityvrtest and SlimeVR. The independent startup audit
refused after 22.58 s, before any panel case or VR probe ran. The
SteamVR hold was reinstated.

The queue lease stayed active until separately authorized recovery.
The verifier matched the original process handles, paths and creation
times, the private registry, and the eight previously observed platform
client identities before issuing one graceful quit. The monitor initiated
the quit and the server recorded graceful exit. Recovery took 41.89 s
with no probe or forced termination. The pose and checkout matched,
no SteamVR process remained, and the queue recorded failure.

The refusal and recovery receipts are `X:\u49panel-3b5b645-run.json`
and `X:\u49panel-3b5b645-no-probe-recovery.json`. The full server log in
`evidence/openvr-c2b7f6b13b474debbba312070f7869bf` has SHA-256
`ad40e7d42b1c290bbbdd393a9414e9a4d8e33ab007a0ebcaf5c49146101f773d`.
All five panel cases remain unverified.
