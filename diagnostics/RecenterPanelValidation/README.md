# Controlled OpenVR panel validation

This fixture runs the production panel in one purpose-built Unity 2019.4.31f1 Windows x64 Built-in Mono D3D11 player. It uses a standalone injector launch and a synthetic pointer registered by a separate BepInEx plugin. The scene has one perspective camera with a black clear color and independently counts Unity legacy mouse presses and Submit edges. Keep both channels neutral throughout the trial. These counters cover the fixture's input routes.

## Offline preparation

Use the pinned BepInEx 5.4.23.5 references, locally installed Unity 2019.4.31f1 reference modules, .NET SDK and Python with Pillow. Populate BepInEx with the existing Fetch-Dependencies script if needed. The default Prepare invocation compiles the injector, editor builder, scene component and host against local references, and stages a fresh Unity project under build. It performs no editor or player launch. Keep the printed path.

~~~powershell
.\diagnostics\RecenterPanelValidation\Prepare.ps1
python -B diagnostics/RecenterPanelValidation/verify.py --self-test
~~~

The reader self-test checks independent known pixel bounds and rejects vertical inversion and incorrect color state. The repository's RecenterPanelStereo and RecenterPanelTexture fixtures cover canted optics and additional model failures.

## Exclusive runtime replay

Prerequisites are a licensed Unity 2019.4.31f1 editor with Windows Mono build support, a matching prepared development distribution payload with only the stock loader and current injector, and an exclusive SteamVR OpenVR scene session. The repository's simulated HMD is suitable if it reports valid standing poses, input availability and configurable tracked translation. Use a clean shell without controller session or profile settings. Keep the player foreground and avoid gameplay inputs. The editor build may take up to four minutes and each attempt has a 65-second cap. Budget roughly 6 to 10 minutes including SteamVR startup, movement and evidence handling. No player timing is established yet.

~~~powershell
.\diagnostics\RecenterPanelValidation\Prepare.ps1 -BuildPlayer
$project = '<printed project directory>'
$payload = '<verified development distribution payload directory>'
foreach ($case in 'off','recenter','close','loss','epoch') {
    .\diagnostics\RecenterPanelValidation\Run.ps1 -Project $project -Payload $payload -Scenario $case
}
~~~

For the recenter attempt, start centered and watch the player log from a separate console. At PANEL_MOVE, translate the tracked head sideways 4 to 15 cm while maintaining focus and keep it stable through release. Use the simulator pose channel if running the simulated HMD. On refusal or timeout, preserve the first failing attempt directory before retrying. Run copies the same build and payload into a new attempt directory for each case, writes the opt-in and capture settings there and waits for only that player PID. A timed-out process is killed by its runner and recorded as a failure. The exclusive worker owns SteamVR teardown and should report it separately.

Archive the attempt's hashes, exit receipt, input and host traces in player.log, BepInEx/LogOutput.log, injector configuration and UnityVR-evidence. Keep the matching editor log and payload manifest. Replay any attempt with the pure evidence reader.

~~~powershell
python -B diagnostics/RecenterPanelValidation/verify.py '<attempt directory>' recenter
~~~

## Acceptance

- The default-off run refuses registration and produces baseline and refusal captures. The other runs accept one registration and refuse the duplicate. Readable failure logs and exit receipts identify the first failed stage.
- Baseline and terminal pairs contain only black. Hover and pressed receipts match the host's exact generation and frame. Both eyes have the expected projected bounds and distinct disparity, upright glyph color and the selected button's hover or pressed color. The reader projects test pixels from raw OpenVR optics and the captured opening and current heads. It checks bounding boxes within four pixels and interior RGB within eight levels.
- Recenter records exactly one applied action, matches the terminal head pose and shows motion between the hover and press pairs. Close only dismisses. Exclusive-pointer loss and origin epoch change cancel the held press. No canceled or refused attempt changes origin.
- The scene reports nonzero input polling frames with zero mouse and Submit edges. The exact material and texture observed during press are destroyed before application quit. No callback resumes after retirement, the game quit callback runs, and the player exits zero within the deadline.

The retained eye PNGs are injector eye targets. Compositor output, headset readability, physical pointer ownership and production GPU-idle guarantees require separate evidence. This replay exercises synthetic pointer authority loss and origin epoch change, with player teardown after panel retirement.
