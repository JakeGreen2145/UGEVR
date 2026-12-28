# Gameplay input

See [Motion controls and roomscale](motion-controls.md) for profile-driven hand aim, locomotion, turning and haptics.

The [test game presets](session-controller.md#test-game-presets) select paired input for one launch without manual configuration. For a persistent mapping, follow the steps below.

Set `GameplayInputProfile` under `[Input]` in the game’s `BepInEx/config/dev.codex.unityvrinjector.cfg` before starting a controller-owned session. The default `none` leaves the existing timed diagnostics unchanged. Select one exact mapping. Keep `AllowOpenVrGamepadDiagnostic`, `AllowRewiredInputDiagnostic` and `AllowEngineInputExperiment` off. A conflicting input diagnostic or unknown gameplay profile refuses the paired route. Image capture is optional.

## In-headset Quick Settings

The desktop launch review offers an unchecked Quick Settings option for the matching executable, build fingerprint, Steam game ID and saved personal or shared game profile. Selecting it also enables that game's rendering preset and paired input for this launch. Unset tracking and render scale values inherit the preset defaults. Session overlays, provider launches and simultaneous input experiments are ineligible.

For a controller launch, use the matching [game preset](session-controller.md#test-game-presets), `--game-id steam:ID --storage-root PATH` and the corresponding flag below. A prepared installation can instead opt in under `[Input]` for the same eligible preset. No extension switch is needed.

| Game and Steam ID | Desktop preset | Controller flag | Prepared configuration |
| --- | --- | --- | --- |
| Firewatch 383870 | `firewatch-observed-v1` | `--firewatch-quick-settings true` | `EnableFirewatchQuickSettings = true` |
| Outer Wilds 753640 | `outer-wilds-v1` | `--outer-wilds-quick-settings true` | `EnableOuterWildsQuickSettings = true` |

The controller also accepts the other Firewatch game presets and `outer-wilds-right-confirm-v1` with the corresponding game flag. The menu requires the Built-in OpenVR path with standing tracking and the admitted controller pair.

- Click the right stick to open or close. In Firewatch, aim at a button and press and release the right trigger.
- In Outer Wilds, move the right stick horizontally or vertically and pull the right trigger to select. Release the controls between actions. Click the left trigger to leave Restart or close the menu. The owned Unity Input System gamepad stays neutral while the menu is open, including camera and game menu shortcuts. Both hands must return to neutral before gameplay resumes.
- Select **Live** to review tilt, world scale and the loaded camera slot. Changes affect the session. A tracking command can close the panel while it waits for a valid pose. Reopen Live to check the result, then select **Review** to refresh the values. **Apply** restores reviewed saved values. **Save Profile** explicitly persists acknowledged live values. Plans with restart-only changes block live edits. Move up from the top row to inspect **Restart**.
- Focus or ownership loss closes the panel. Follow the paired input recovery rules below. If a result is unknown, review the current values before retrying.

Automated tests cover simulated controller input and session files. Physical controls and retail game behavior still require verification.

## Camera changes during gameplay

The Mono injector reselects a desktop camera for each stereo pair. It drops a selection when the active scene changes, the selected scene unloads, or the camera becomes unavailable or moves between scenes. A late render acknowledgment still counts toward the native submit total. It cannot reopen gameplay input for a replacement camera, even when Unity recycles the instance ID. A switch between two live cameras preserves an existing feed and resets the settling period for new admission.

For Outer Wilds game presets, losing the selected camera while focused releases the paired gamepad. Recovery requires confirmed neutral release and device removal, the same runtime generation and controller identities, and continued focus. Wait for two seconds of steady submissions on the replacement camera and return both hands to neutral for three fresh samples. Held values are never replayed. A stop or unconfirmed cleanup cancels recovery. This automatic path is limited to the preset and does not enable timed diagnostics. Firewatch profiles with a configured loading camera use their existing loading release and admission procedure on camera loss.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --camera-lifetime` for the managed camera and gamepad fixtures. These model Unity lifetime events and controlled device state. Real game scene transitions still require runtime verification.

## Outer Wilds

```ini
[Input]
GameplayInputProfile = outer-1.4.1-dual-hand-a-west-trigger-south-sticks-v1
DiagnosticNeutralReads = 3
```

The left stick moves, the right stick looks, right A interacts and the right trigger click confirms. The shorter `outer-1.4.1-dual-hand-a-west-sticks-v1` omits trigger confirmation.

**Use one gamepad source per session.** Paired gameplay refuses another Unity Input System gamepad, even an idle or non-current one. This applies to all Outer Wilds gameplay profiles, including presets that specify `CurrentGamepadConflictPolicy = prefer-owned`.

If `gameplay_input_state` becomes `stopped`, check the `INPUT_DIAGNOSTIC` log for `competing_gamepad_disconnect_and_restart` in `reason` or `gameplayRefusal`. To keep using the physical pad, leave the VR feed stopped. For VR input, disconnect the competing pad or stop its virtual mapping, restart the session and return both hands to neutral for three reads. Disconnecting alone cannot restart the feed. If you see `gamepad_inventory_unconfirmed`, the public device list was unreadable or exceeded 256 entries. Check the device list before restarting. Treat `cleanup_unconfirmed` as a separate removal failure.

The adapter checks current and listed devices before creation and during reads and queues. On conflict it attempts to remove its own pad without sending another event, since even neutral state can make it current. Unity's current pad does not identify the game's local player or show which events the game consumed between checks. Automatic handoff, cancellation of already processed presses and release-triggered game actions remain unverified. Run `dotnet run --project tests/ManagedBoundary -c Release -- --gamepad` for the managed binding and device fixtures.

For a separate Back control, set `GameplayInputProfile = outer-1.4.1-dual-hand-a-west-triggers-south-east-sticks-v1`. This profile maps the left trigger click to gamepad East (cancel) and the right trigger click to South (confirm). Both controllers must report a joystick on OpenVR axis 0 and a trigger on axis 1. Release both triggers before admission. The modifier remains available for camera shortcuts.

For analog actions such as extending the roasting stick, select `outer-1.4.1-dual-hand-left-a-south-right-trigger-analog-v1`. Left A sends South (Confirm), right A sends West (Interact), and the left trigger click sends East (Back). Right trigger pressure above 0.02 goes directly to the gamepad right trigger. A full pull alone never sends South. This requires a legacy A binding on the left controller and both axis 1 trigger declarations. Release the right trigger fully before starting or resuming. With camera shortcuts enabled, right B suppresses gameplay including trigger pressure until all controls return to neutral.

If the left hand has no legacy A binding, use `--game-preset outer-wilds-right-confirm-v1` or select `GameplayInputProfile = outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1`. Start from neutral, keep both sticks centered, hold right B (OpenVR ApplicationMenu), then squeeze the right trigger to at least 80% for South. A simultaneous press also works. Release both controls before the next action. South releases below 60% pressure or when the combination breaks. This gesture suppresses other gamepad output until neutral. Pressing B during an ordinary pull or a camera shortcut cannot convert that action into Confirm. Left A is unused. For Pause (gamepad Start), hold right B first, then hold the left trigger click for one second with the sticks centered and the right trigger released. A simultaneous press also works. Release both controls before the next gesture. A short hold or a gap over 200 ms between input samples cancels the hold. Right A still interacts, left trigger click cancels and an unmodified right pull remains analog. Both hands and both axis 1 declarations are still required.

Before adding a paired session gamepad, the injector waits for two seconds of continuous stereo submissions on the same camera and then checks both controllers for neutral input. Keep the game focused. The same wait applies to the optional fresh admission after disable. On creation failure, check `addFailureStage`, `addFailureType` and `cleanup` in the input log. The category omits game exception text.

If the public add call throws before the adapter observes any device, paired gameplay permits one fresh attempt. This requires no prior gamepad, confirmed removal of the private layout, no remaining layout users and no current gamepad. After a half-second delay the same two controllers must pass three neutral reads again. Loss of focus, changed controller identity or a new runtime generation cancels the attempt. Even with `prefer-owned`, the retry refuses a newly current gamepad. The log retains the original failure in `firstAddCleanup`. Timed diagnostics still make only one attempt.

## Firewatch

```ini
[Input]
GameplayInputProfile = firewatch-2017-rewired-dual-sticks-declared-trigger-v1
RewiredStartCamera = ActualCamera
```

Both sticks and the right trigger drive movement, look and context use. The example waits for the gameplay camera, so use existing menu controls to enter the game. With `RewiredStartCamera` blank, the paired gameplay adapter waits for two seconds of stable stereo submissions from the same camera before checking neutral input. This allows menu shortcuts when the menu camera is stable. Selecting an exact name adds a restriction to this wait. The alternate `firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-v1` requires the controller signature described below for `firewatch-observed-v1`.

### Firewatch confirmation and loading

Choose the preset by the controller properties reported inside the game. Each preset requires its specified hand layout.

- `firewatch-v1` requires joystick 0, trigger 1 and three unused axes on both hands.
- `firewatch-observed-v1` requires the exact left and right model strings `Oculus Quest2 (Left Controller)` and `Oculus Quest2 (Right Controller)` with the axis types `[2,3,3,0,0]` on each hand. Check the reported layout for each connection. Axis 2 is checked but never forwarded. The gameplay setting is `firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-confirm-v1`.

- `firewatch-observed-pause-v1` uses the same observed layout and adds left OpenVR A (bit 7) on a seventh owned axis for Rewired action 33 (`PauseButton`). Press and release once to pause, then press and release again to resume. The underlying gameplay profile is `firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-confirm-pause-v1`. Verify that the physical left controller exposes this button. No navigation or save action is assigned by this addition.

- `firewatch-observed-menu-v1` is experimental. It adds left-stick UI actions 17 and 18 to the pause preset. The movement and UI actions receive the same filtered values. Firewatch handles the active context. Menu navigation can skip rows. Check the highlighted item before pressing Confirm.

All four presets use right A for Confirm and right axis 1 for the contextual trigger. They require three neutral reads, distinct stable hand identities, valid poses and an owned session. Verify that the application actually receives right A on the intended hardware. An axis declaration alone cannot verify a button binding.

The following opt-in settings were tested in a disposable Firewatch copy with simulated OpenVR hands. Leave the start camera blank for title input. The default five-channel bindings do not send Confirm.

```ini
[Input]
GameplayInputProfile = firewatch-2017-rewired-dual-sticks-declared-trigger-confirm-v1
ResumeGameplayInput = true
RecoverRewiredExpiryOnce = true
RewiredStartCamera =
RewiredLoadingCamera = LoadingCamera
RewiredReleaseOnConfirmCamera = Main Camera
```

With Continue already highlighted, move the right stick briefly, release it, then tap right A. The stick motion made the controller active in testing. A alone could leave the title unchanged. Release both hands during loading. Wait for stable rendering and three fresh neutral samples. Move with the left stick, aim with the right and use the trigger to pick up or load gear. Right A confirms the narrative option. After a VR restart, check the displayed page before pressing A again. The first press registered without advancing the page in one test. Navigation between multiple choices has not been validated.

The profile adds right OpenVR A as a sixth axis targeting Rewired action 23 (`ConfirmButton`). It keeps the trigger on action 36 (`DialogDownButton`). Physical bindings can differ. The title camera setting causes release after a successful controller update carrying Confirm. It does not prove the game acted on the input. The loading camera also blocks admission and requests release if the controller is still active. In Firewatch that camera alone appeared too late for safe removal. A new device requires clean removal, at least two seconds of delay, stable non-loading camera submissions and the original controller identities at neutral. The handoff increments `resumeCount`. If the old context was already lost, restart the session. Do not retry an unconfirmed removal against a replacement manager.

## Grip motion controls

With a [Firewatch or Outer Wilds game preset](session-controller.md#test-game-presets) on Mono OpenVR, you can use either hand as an analog stick. Both options default to off. Set the following in the game's `BepInEx/config/dev.codex.unityvrinjector.cfg` before launch. You can enable either option independently. The controller must expose the OpenVR Grip button on each hand you enable.

```ini
[Input]
MotionGripMove = true
MotionGripLook = true
MotionDeadzoneDegrees = 4
MotionFullScaleDegrees = 30
MotionInvertLookY = false
```

Leave `NativeInputRouting` disabled and check for an override in `UGEVR_NATIVE_INPUT_ROUTING`. When native fallback is enabled at launch, it owns the grip buttons and motion controls stay off.

Start with both grips released and sticks centered. Once the feed is active, point the controller comfortably forward and hold grip to set its center.

| Hold | Turn the hand left or right | Tilt the hand down or up |
| --- | --- | --- |
| Left grip | Strafe | Walk forward or backward |
| Right grip | Turn | Look down or up |

Hold the angle to keep moving or turning. Return to center or release grip to stop. Center that stick before switching back to it. Re-grip to choose a new center. The deadzone accepts 1–15 degrees. Full scale accepts 10–60 degrees and must exceed the deadzone. Increase it for gentler response. Invalid ranges leave the ordinary controls in place. Vertical inversion applies only to motion look.

The adapter sends the owned gamepad sticks in Outer Wilds and Rewired movement and look actions 29–32 in Firewatch. Firewatch's UI axes still follow the physical stick. Release grips in game menus, especially in Outer Wilds where the game can reuse stick axes. The game controls speed, sensitivity and aiming. This mapping provides continuous stick input without changing the player movement reference, camera transforms or weapon rays. It needs neither native fallback routing nor the native comfort controller. A standalone gameplay profile or timed diagnostic cannot enable it.

Injector panel capture, camera shortcuts, degraded tracking or a gap over 200 ms interrupt held motion. Release grip and center the stick before trying again. Pointing nearly vertically or moving more than 90 degrees from center also cancels that hand. Full pose loss, focus loss, disable and shutdown follow the [paired feed lifetime](#lifetime).

Run `dotnet run --project tests/ManagedBoundary -c Release -- --movement` for scripted OpenVR samples, gamepad state after input updates and Rewired actions after callbacks. Physical grip bindings, game consumption and comfort still need live verification.

## Camera shortcuts

The offline managed gamepad test checks the four viewpoint selections, four
position nudges and one held recenter against the public pad state after each
normal input update. The gameplay observer reads sticks, buttons and pressure
independently of the command callbacks. It sees ordinary right-trigger
pressure and resumed movement after neutral, with no gameplay controls
during the ApplicationMenu chord or its release tail. This verifies the
owned feed in the software fixture.

Set `CameraShortcuts = true` under `[Input]` alongside one of the paired gameplay profiles above. Launch with [saved camera presets](profiles.md#saved-camera-viewpoints). Shortcuts default to off and require a right controller exposing OpenVR ApplicationMenu. The simulated right B button has that binding. Physical controller mappings may differ.

Hold the modifier first, then push one stick at least 80% along a single axis. Release the modifier, buttons and both sticks to rearm. A held direction acts once.

| Stick | Up | Right | Down | Left |
| --- | --- | --- | --- | --- |
| Right | Slot 1 | Slot 2 | Slot 3 | Original |
| Left | Raise 10 mm | Right 10 mm | Lower 10 mm | Left 10 mm |

To recenter position and yaw, face forward and center both sticks. Hold the modifier first, then hold right A with it for at least 750 ms. Release both buttons to rearm. Release all other controls before starting. Keep the headset still until the view moves. A gap over 200 ms between samples restarts the hold. The next valid tracked pose must arrive within 250 ms of recognition, with focus and input still active. Desktop commands take priority. A successful recenter increments `camera_shortcut_count` and preserves the selected viewpoint, scale and horizon correction.

Adjustments are session-local and preserve the forward offset. The paired adapter sends neutral gameplay controls through the gesture and release. This covers only the injector-owned gamepad or Rewired feed. SteamVR and any independent game input paths can still see the original controller. The controller status shows `camera_offset` and `camera_shortcut_count` when shortcuts are configured. The count tracks accepted gestures, separate from desktop command revisions.

### Opt-in right-trigger modifier

Set `CameraShortcutsUseRightTrigger = true` alongside `CameraShortcuts = true`
in `[Input]` for the paired analog gamepad profile
`outer-1.4.1-dual-hand-left-a-south-right-trigger-analog-v1` with saved viewpoints.
This selects RT for the camera page in place of ApplicationMenu and reserves
all RT pressure above 0.02 from the owned gameplay feed. Menu-trigger Confirm,
Rewired and other gamepad routes refuse this setting.

Start with both controllers neutral. Pull RT to at least 0.8, then use the
same stick directions or hold right A for recenter. The page remains active
until pressure falls below 0.6. Sticks and buttons must stay neutral through
activation. A partial pull, a pull during existing gameplay input, movement
or buttons before activation, and release of an active page suppress owned
gameplay until both sticks, buttons and RT return to neutral. Re-pressing
before neutral cannot act. Tracking or focus loss ends the page with the existing owned-device
cleanup. A resumed route needs explicit recovery and fresh neutral samples.
ApplicationMenu remains the default modifier when this option is off.

## Lifetime

The paired gameplay adapters require three neutral reads. They ignore the diagnostic duration and retain source identity, runtime generation and focus checks. Rewired samples still expire after 500 ms without refresh. Release both sticks, buttons and trigger before admission. A source fault, focus loss after activation, or session teardown ends input. A stall can delay cleanup until Unity processes updates again.

For paired gameplay profiles, check `gameplay_input_state` in a fresh controller status response. The field is optional on older builds. Rendering can remain active after the controller feed stops. A live feed alone cannot confirm that a game consumed a particular binding.

| State | Meaning |
| --- | --- |
| `waiting` | Waiting for the initial or resumed admission. This includes an acknowledged enable while the replacement gamepad is pending. Keep the game focused and release the controls. |
| `active` | The virtual device is active. |
| `recovering` | Rewired removed a timed-out device and is waiting for fresh neutral samples. |
| `recovered` | The replacement is active. This activation has used its automatic recovery. |
| `expired` | A timed-out Rewired feed was removed. Use explicit disable and re-enable with the resume setting below. |
| `releasing`, `disabled` | A gamepad release is in progress or VR is off. |
| `stopped`, `cleanup_unconfirmed` | Check the input log. With unconfirmed cleanup, stop the session before attempting a new device. |

Disabling VR removes the virtual device. To restore gameplay input each time you re-enable VR, set `ResumeGameplayInput = true` under `[Input]` before launch. Release the controls each time. The injector must confirm cleanup of the previous device and observe the same controllers at neutral before creating a replacement.

With this setting, a lost headset pose interrupts an active paired gameplay controller in either game. Rendering can return while `gameplay_input_state` stays `stopped`. After tracking returns, release both controllers, disable VR and re-enable it. Wait for `active` before playing. If tracking has already paused VR after five seconds, release the controls and enable VR. Replacement requires a clean removal, matching controller identities and three fresh neutral reads. A tracking interruption does not use the automatic Rewired expiry retry.

Before Outer Wilds creates its first paired gameplay device, it checks both controllers' packet numbers even while controls are held. Losing focus resets the neutral count. For the same pair and runtime generation, an older packet from either hand clears the count and reports `hand_packet_regressed`. Admission waits for three focused neutral reads with valid packet order. Unchanged packet numbers at rest and normal counter wrap are allowed.

For Outer Wilds paired gameplay with `ResumeGameplayInput = true`, losing application focus stops the feed. Returning focus alone leaves it stopped. Refocus the game, release both controllers, disable VR and re-enable it. Wait for `gameplay_input_state` to become `active`. Recovery requires observed neutral release, a single confirmed removal, unchanged controller identity, valid packet progression and three new focused neutral samples. A held control delays admission. If cleanup is unconfirmed, stop the session. Timed diagnostics do not support this recovery.

If Firewatch reports `failureCategory=source_refresh_expired`, a callback arrived after the 500 ms deadline. The injector releases stale input and removes its controller. With `ResumeGameplayInput = true`, disable VR, release both controllers and re-enable VR to request a fresh admission. This requires one successful removal with no cleanup error. A clock fault or failed cleanup still requires a new session. This recovery is limited to the paired Rewired gameplay profile. Timed diagnostics retain their original limits.

To recover automatically once per VR activation, also set `RecoverRewiredExpiryOnce = true` under `[Input]`. This option defaults to false. It requires the paired Rewired gameplay profile and `ResumeGameplayInput = true`. After a confirmed timeout and clean removal, release the controls. The injector waits for stable rendering and three fresh neutral reads from the same pair in the same runtime generation. It does not replay held input. A second timeout leaves input off until you explicitly disable and re-enable VR.

Repeated admission is off by default. With it off, `ResumeDualGamepadOnce = true` for Outer Wilds or `ResumeRewiredPairOnce = true` for Firewatch permits one replacement per launch. With all resume options off, the first disable ends input for the launch. Return the gameplay profile to `none` to use timed diagnostics again.

## OpenVR pulse output under development

The [owned haptics work](https://github.com/JakeGreen2145/UGEVR/issues/46) includes a legacy OpenVR output adapter. It is inactive by default and has no gameplay call site yet. Keep one serialized output instance for the runtime so device cooldowns survive gamepad replacement. The caller supplies the admitted pair and must check current session, focus, gameplay context and gamepad ownership before and after the adapter reads both controllers. A different serial, index, role, axis layout, lost pose, missing hand or unavailable runtime input blocks the command.

Each accepted call requests one axis-zero pulse of 1 to 3,999 microseconds. A device must wait at least 5 ms after the preceding call. The adapter queues nothing and never resets another controller. Stopping new requests leaves only the last bounded pulse, which the legacy API cannot retract. It cannot set frequency or amplitude independently. The SDK call returns no actuator acknowledgement, so `Requested` records a command only. Runtime queries are sequential and the controller can change after the final check.

Run `dotnet run --project tests/ManagedBoundary -- --gamepad` to exercise the OpenVR function table with synthetic roles, serials, pose state and pulse recording. The fixture does not initialize SteamVR or drive a device.

## Owned gamepad feedback

The opt-in observer reads dual-motor rumble commands from the selected Unity gamepad. It checks both the object and Unity device ID, leaves the original command available to other listeners, and rejects malformed payloads. On the binding thread, call `Tick` whenever focus, menu state, source, device or session changes. Loss ends the subscription and requests a stop for each pending hand. Resume requires a new selection.

The low motor requests the left hand at 80 Hz and the high motor requests the right at 160 Hz. Each command replaces the previous request for up to 100 ms, with intensity clamped to 0 through 1. Zero stops that hand. The game supplies motor levels only, so these frequencies and deadlines are a conversion policy. The output must enforce its own expiry. Check `OutputStatus`, `StopFailed` and `DetachFailed` separately.

Run `dotnet run --project tests/OwnedFeedback -c Release -f net10.0` for the controlled callback and recording output. Gameplay does not subscribe yet. The legacy OpenVR pulse API cannot reproduce this frequency and duration contract directly.

### Optional legacy pulse conversion

An integration can explicitly choose `OpenVrLegacyFeedback` as the output for this observer. It accepts only the two channel presets above and converts each positive level into one pulse, rounded to the nearest microsecond with a minimum of 1 and a maximum of 3,999. Frequency selects a supported preset only. OpenVR receives a width. A stop leaves any in-flight pulse to expire.

The adapter exposes the last command result separately for each hand. It drops requests during cooldown and checks the supplied ownership predicate and admitted pair again on subsequent requests. No game installs this adapter automatically.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --gamepad` to send a synthetic Unity rumble command through the owned observer and legacy adapter to a scripted OpenVR function table. The trace checks each hand’s device index, axis and pulse width, then verifies silence after a source change and after restoring the context without reselecting. This offline check ends at the API call and provides no evidence of driver delivery or physical vibration.

### OpenVR vibration actions

The [action adapter](../tests/OpenVrActionFeedback/README.md) requires an existing session-owned action set, a separate vibration output for each hand and an explicit choice to allow pulses that cannot be cancelled. It requests the selected frequency, intensity and duration directly. It refuses replacement during a pending interval and reports an unsuccessful stop while a pulse may remain active. No shipped profile activates it. Scripted checks cover binding and command arguments. Runtime delivery remains unverified.
