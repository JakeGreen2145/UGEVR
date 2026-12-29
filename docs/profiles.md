# Game profiles

The controller's `profile` commands validate, resolve and edit declarative profiles without starting Unity, SteamVR or Frame Testbench. Alongside three saved viewpoints, the controller supports `Tracking.UnitsPerMeter` as a finite positive single-precision number and `Tracking.RetainGamePitchAndRoll` as a Boolean. Their built-in defaults are `1` and `false`. The typed descriptors, validation and serializers are shared by these commands.

Profile editing and inspection report `runtime_applied: "false"`. To use the saved values, select a profile explicitly at launch. The current session can switch between the viewpoints loaded at launch. Unknown settings reject the profile.

Use [profile export and import](profile-packages.md) for build-specific shared settings. Personal overrides and calibration stay local.

## Calibrate an active session

In the built-in Mono OpenVR session, run `scripts/UGEVR.ps1 configure --session-dir PATH --enabled true --recenter height` while holding the headset at the reference height. Choose one operation per request:

| Operation | Reference captured from the next valid head sample |
| --- | --- |
| `height` | Vertical origin only |
| `horizontal` | Horizontal X/Z origin only |
| `yaw` | Heading only |
| `horizon` | Pitch/roll reference only |
| `reset-horizon` | Replace the pitch/roll reference with identity |

Use `status` or the desktop session view to inspect the live origin, source, last calibration command and camera selection. The controller confirms the operation at its acknowledged revision. A later camera selection uses the same tracking origin and a new game-camera anchor. Camera offsets, game units per meter and render scale have separate controls. A new session captures a new origin from its first valid sample.

## Review and apply saved changes

In the desktop library, open **Edit profile** for the running game and choose **Review saved plan**. Saving a value closes the editor, so reopen it to review the new plan. For live changes, the confirmation shows each current value and its saved replacement. Unsaved edits are excluded. Cancel leaves the session unchanged. Use the controller commands below for mixed plans, component settings and eye resizing. The desktop confirmation dialog and headset quick review cover tracking changes only.

After approval, look for the injector acknowledgment and revision. If the command is pending or times out, check session status before trying again. If Quick Settings or another editor changed the profile during review, reopen the editor and review the new values.

Use a session launched with an explicit store and game ID on a controller that supports preview. Supply the same session overlay path if one was used. In PowerShell 7, review the YAML before running the second command.

```powershell
$selection = @('--session-dir', 'C:\VR\run', '--game-id', 'steam:383870', '--storage-root', 'C:\VR\profiles')
scripts/UGEVR.ps1 profile preview @selection
scripts/UGEVR.ps1 profile apply @selection --expected-plan 'REVIEWED_PLAN_SHA256'
```

Replace the placeholder with the preview's 64-character digest. The controller re-resolves the same layers while holding the command leases. The digest binds the run, acknowledged revision, current camera and tracking, source selection, saved revisions and proposed settings. A different snapshot requires another review. Fresh active rendering is required. Neither operation enables a disabled session.

The `current_*` and `desired_*` fields show the effective and proposed choices. Each setting reports its source, apply requirement and pending state. For render scale, `plugin` delegates the choice to the plugin and `render_scale` shows the reported allocation scale. The three preset definitions are launch values. The current slot can be `custom`. Applying a saved slot replaces any custom offset. Inspect `profile resolve` for typed descriptors without a running session.

- `unchanged` leaves the command revision alone.
- `live_pending` means at least one change can run now. Read `live_tiers` and `restart_fields` before approving. Apply runs every reviewed live tier in order and leaves the listed restart fields saved for launch. Verify `operation_result` is `acknowledged` and `applied_plan_sha256` matches the review. Preview again to see remaining changes.
- `restart_required` means only startup changes remain. Apply returns exit 4 and writes no command. Examples include spectator output, desktop suppression, the pose wait budget and stored camera positions. Selecting a slot whose saved position has changed waits for the same restart.

Each tier has its own command revision. The controller checks the saved settings again between tiers. On failure it attempts to restore started tiers in reverse order. Read `apply_error`, `rollback_result` and any `rollback_error`. A newer command or a stop can prevent restoration. Check status before retrying.

### Live components on Mono OpenVR

A session advertises settings only for adapters it already owns. To change a captured HUD, set `Rendering.OverlayPlaneDistanceMeters` or `Rendering.OverlayPanelWidthMeters` from 0.25 to 5. Mono screen-overlay capture supports `Rendering.OverlayFollow` with `head` or `fixed`. Portal mode fits the HUD inside the window and uses its distance and dimensions. These settings require compatible overlay capture enabled at startup.

With motion input configured, `Motion.Movement` can switch between active reference frames. Turning supports `Motion.Turn`, `Motion.SnapDegrees` and `Motion.SmoothDegreesPerSecond` on an active motion turn adapter. Release the controls to neutral after applying. Changes to adapter ownership, direct movement speed, roomscale or targeting require a launch. Offline metadata is conservative. Use the running session preview for actual availability.

[Cooperative attachment and Lua commands](../sdk/lua/Injector.md#controller-sessions) require their own explicit review. A profile edit never activates code or grants approval to a respawned object.

The [baseline review](profile-application.md) records the original scope and outstanding live-build checks. Desktop and headset client synchronization still needs separate validation.

## Apply at startup

**Outer Wilds needs game-relative tilt.** Both Outer Wilds `--game-preset` options retain tilt unless a profile explicitly disables it. With only a `--render-preset`, a selected profile that omits tilt defaults to false and can leave the campfire scene sideways. Use `--session-config docs/examples/OuterWilds/tracking.txt` from the repository or set `RetainGamePitchAndRoll=true` under `[Tracking]`. The [one-setting example](examples/OuterWilds/tracking.txt) preserves the scale from lower layers. The plugin’s full BepInEx configuration is a separate file and cannot be passed as a tracking profile.

Append `--game-id steam:753640 --storage-root C:\VR\profiles` to the [launch command](session-controller.md). Both options are required together. Use an existing store directory. A supplied Steam app ID must agree with the Steam profile ID. A profile ID alone does not set Steam's environment. Optionally add `--session-config C:\VR\once.txt` for a final layer.

Launch validates all layers and checks any shared build fingerprint against the executable before creating a session or deploying files. Missing keys use the selected game preset's defaults or, without a game preset, the built-in defaults. The child reads the snapshot before initializing VR. The injector never writes the overrides to the game config. Omitting all profile options restores normal preset and plugin behavior on the next launch.

The receipt records `profile_game_id`, global and personal revisions, each `requested_Tracking_*` value and its `Tracking_*_source`. A fresh runtime-ready status must report matching `Tracking_UnitsPerMeter` and `Tracking_RetainGamePitchAndRoll` for launch to succeed. Use `--wait-for-render true` to also require a submitted pair. If a legacy injector omits the fields, check status and stop the owned session.

## Adjust tracking during a session

Launch with a profile and wait for active rendering. Use the same session directory to adjust world scale or game-camera tilt. This example changes both and selects a saved viewpoint in a single revision.

```powershell
scripts/UGEVR.ps1 configure --session-dir C:\VR\sessions\example --enabled true --units-per-meter 1.25 --retain-game-tilt true --camera-preset 2
scripts/UGEVR.ps1 status --session-dir C:\VR\sessions\example
```

Omit either tracking option to keep its current value. Scale changes physical translation, eye separation, camera offsets and UI distances in game units. It leaves the render target size alone. Keep tilt enabled in Outer Wilds. Changing either value can move the view suddenly. Adjust while stationary.

Look for `operation_result` equal to `acknowledged`. The launch values stay in `Tracking_*`. After the first live edit, read both active values from `live_Tracking_UnitsPerMeter` and `live_Tracking_RetainGamePitchAndRoll`. The last tracking edit has its own `tracking_revision`. Disable and resume preserve the edit. To revert, send the original values again. To keep changes across runs, save the corresponding profile settings separately.

## Saved spectator output

Set `Rendering.Spectator` to select the desktop image at the next profile launch.
The default `plugin` leaves the [plugin configuration](spectator.md) in control.
Use `off` to disable the copy and keep normal desktop rendering unless the
profile explicitly enables suppression.
Choose `left-upright`, `right-upright`, `left-flipped` or `right-flipped` for a
specific eye. Flipped reverses the vertical source coordinates. Desktop-only
controls can be obscured. Use the orientation verified for your route.

For a temporary selection, put these lines in the session overlay.

```ini
[Rendering]
Spectator=right-upright
```

The controller clears inherited `UGEVR_SPECTATOR` and passes only explicit
selections. A missing or different startup acknowledgement blocks readiness.
The receipt records the selection, not visible desktop pixels. Profile preview
reports changes as restart-required. Older injectors can launch with `plugin`.

`Rendering.SuppressRedundantDesktopRender` accepts `true`, `false` or
`plugin` (default). The injector defaults to `true` when no value is saved.
An explicit Boolean takes precedence over the injector setting and the
`Spectator=off` fallback. To keep normal scene draws without changing the
mirror selection, use this restart-only profile or session overlay.

```ini
[Rendering]
SuppressRedundantDesktopRender=false
```

The controller clears inherited `UGEVR_SUPPRESS_REDUNDANT_DESKTOP_RENDER`
and checks the injector's `suppress_redundant_desktop_render` acknowledgement
for an explicit override. Older injectors cannot confirm that override.

## Saved pose completion wait

`Rendering.PoseCompletionWaitMs` is a restart-only integer in milliseconds. Use decimal digits from `0` through `15` without signs or leading zeros. The default `plugin` delegates to the plugin or preset and clears any inherited launch override. Explicit `0` forces asynchronous polling. Positive budgets let the injector briefly wait for the exact render-thread pose callback at the end of a Unity frame. This can improve temporal history continuity and can slow the game thread. See [pose completion wait](injector-session-protocol.md#pose-completion-wait).

For a single session use a session overlay with separate lines for `[Rendering]` and `PoseCompletionWaitMs=12`. To save it in a personal profile, supply the revision returned by profile resolution.

```powershell
scripts/UGEVR.ps1 profile save --game-id steam:383870 --storage-root C:\VR\profiles --scope personal --expected-revision 1 --setting Rendering.PoseCompletionWaitMs --value 12
```

At startup the controller records the selected layer in `pose_completion_wait_ms_source`. A nonempty `requested_pose_completion_wait_ms` must match the injector's `pose_completion_wait_ms` before launch can succeed. Older injectors can run only with no explicit budget. A preview compares the saved request with the original request, so switching from delegated to explicit selection still requires a restart even if the current budget coincides.

## Saved render scale

Set `Rendering.RenderScale` to change the eye texture allocation at launch or through a reviewed live apply on Mono OpenVR. This leaves the field of view, tracking units and camera offsets unchanged.

| Value | Effect |
| --- | --- |
| `plugin` (default) | Let the plugin choose its configured scale. This also overrides a lower profile layer without forcing a resolution. |
| `auto` | Apply the original 1400-pixel longest-axis cap to the runtime recommendation. |
| `0.25` through `2` | Multiply each recommended dimension by this decimal. Use `1` for the runtime recommendation. |

Use the current personal revision in place of `0` when editing an existing profile.

```powershell
scripts/UGEVR.ps1 profile save --game-id steam:383870 --storage-root C:\VR\profiles --scope personal --expected-revision 0 --setting Rendering.RenderScale --value 0.75
```

For a single session, add `[Rendering]` and `RenderScale=0.75` on separate lines in the session file. An explicit launch `--render-scale` overrides every profile layer. With a [game preset](session-controller.md#test-game-presets), an omitted scale or `plugin` uses the preset scale. Offline resolution does not select a game preset. Check the launch receipt for the effective defaults.

Check `Rendering_RenderScale` and `Rendering_RenderScale_source` in profile resolution. At launch, `render_scale_source` records the winning layer or override. An empty `requested_render_scale` delegates allocation to the plugin. Otherwise the controller requires the injector to report a matching `render_scale`, `eye_width` and `eye_height` based on the reported runtime recommendation. Saving alone leaves running sessions unchanged. Live apply completes the pending stereo pair, drains native references and validates both new targets. `live_Rendering_RenderScale`, `eye_width` and `eye_height` report the current allocation. A failed allocation keeps the prior targets. The injector retains one older set for rollback and needs a confirmed GPU fence to release it before allocating a third size.

## Saved camera viewpoints

Each profile can store three camera offsets under `[Tracking]`. All components are whole millimeters from -10000 to 10000 in right, up, forward order. A positive Y raises the viewpoint. The camera follows game orientation according to the tilt setting. The offset moves both eyes and the UI together, before physical head motion. It does not move the player or check collisions. Start with small changes to avoid clipping.

```ini
[Tracking]
RetainGamePitchAndRoll=true
CameraPreset1=0,50,0
CameraPreset2=40,0,-80
CameraPreset3=-30,25,50
CameraSlot=1
```

Save each setting with the usual revision check, for example `profile save --game-id steam:753640 --storage-root C:\VR\profiles --scope personal --expected-revision 0 --setting Tracking.CameraPreset1 --value 0,50,0`. Use the actual current personal revision. Save `Tracking.CameraSlot` to choose the launch viewpoint. Unset slots have zero offset and the default slot 0 is the original viewpoint.

On a running session, use one of these commands. Quote comma-separated values in PowerShell.

```powershell
scripts/UGEVR.ps1 configure --session-dir $session --enabled true --camera-preset 2
scripts/UGEVR.ps1 configure --session-dir $session --enabled true --camera-offset-mm '0,75,-50'
scripts/UGEVR.ps1 configure --session-dir $session --enabled true --camera-preset 0
```

The controller reads the three slots from the launch snapshot. Changes to saved values take effect on the next launch. Live commands set an absolute offset and leave the saved slots unchanged. A custom offset or slot 0 also works without a profile. Check `camera_offset` on the acknowledged receipt. The value includes the slot or `custom` followed by the three millimeter components. Calibration and the selected offset survive game camera changes.

## Resolve and edit

```powershell
scripts/UGEVR.ps1 profile resolve --game-id steam:383870
scripts/UGEVR.ps1 profile save --game-id steam:383870 --scope personal --expected-revision 0 --setting Tracking.UnitsPerMeter --value 1.25
scripts/UGEVR.ps1 profile validate --game-id steam:383870
scripts/UGEVR.ps1 profile reset --game-id steam:383870 --scope personal --expected-revision 1 --setting Tracking.UnitsPerMeter
```

The default central store is `%LOCALAPPDATA%/UGEVR/profiles`. `--storage-root PATH` selects a separate explicit store. Game IDs are canonical `steam:APP_ID` or `assigned:GUID`, with a positive decimal application ID or a nonzero lowercase GUID. A display name, executable basename or absolute machine path cannot identify a game. The game directory uses the SHA-256 of that explicit ID, keeping same-named games separate and excluding path syntax from directory selection.

Resolution applies built-in defaults, global defaults, the shared game profile, personal game overrides, then a selected `--session-config PATH`. Each value reports its winning scope. Session data is read without persistence. An explicitly selected missing session file fails. The read result includes global/personal revisions and the shared-profile directory. Read-only commands do not create the store.

Only `global` and `personal` are editable scopes. Save changes one setting; reset removes one setting or, when `--setting` is omitted, all overrides in that scope. Removing an override reveals the next lower value. Shared profiles remain separate and read-only through this CLI. Reset does not reverse game calls or change another scope.

Personal resets use the selected game ID. Global resets affect the whole store, so games with no higher-priority override see the new fallback on their next resolution. A separately selected session configuration can still override that value.

Writers require the current `--expected-revision`, take a per-file exclusive lease, validate the whole prior layer, stage a complete UTF-8 replacement and atomically replace the selected file. A successful edit increments that scope's revision. Stale revisions, invalid data and replacement failures preserve the prior config. Failed replacement removes its temporary staging file. This is an offline persistence contract; it is not a game-applied revision acknowledgment or a guarantee against machine power loss or hostile filesystem races.

## File formats and identity

Settings use INI-style section/key syntax in `config.txt`, preserving the current UGEVR names. A generated file looks like:

```ini
# UGEVR profile revision: 1
[Tracking]
RetainGamePitchAndRoll=false
UnitsPerMeter=1.25
```

The revision comment is optional for authored files and defaults to zero. Duplicate settings, duplicate sections/revision headers, malformed values, unknown sections/settings and files exceeding 64 KiB refuse. Inline comments inside values are unsupported. UEVR's familiar INI syntax is retained; Unreal-specific key names and semantics have no implicit conversion or drop-in compatibility.

Global values live at `global/config.txt`; personal values live at `games/<identity-hash>/personal/config.txt`. An authored shared profile uses `games/<identity-hash>/shared/config.txt` and new YAML metadata in `shared/profile.yaml`:

```yaml
schema_version: "1"
profile_id: "f683aa26-63e1-42ee-bc27-d6c3b41bc61d"
game_id: "steam:383870"
build_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
```

The fingerprint above is an illustrative value. `build_sha256` is optional. `profile validate|resolve --build-sha256 ACTUAL_HASH` compares an explicitly supplied executable fingerprint with a declared constraint. A mismatch requires revalidation and refuses resolution. A match reports `fingerprint_match_not_runtime_validation`; it proves neither tested compatibility nor the identity of a running game. A missing fingerprint reports `unverified`. The caller is responsible for supplying the intended build hash; this offline command does not inspect a game process.

Metadata is a bounded flat YAML scalar mapping. Future schema versions, unknown fields, malformed profile/build IDs, duplicate keys and a different game identity refuse. A shared directory without metadata also refuses. Reparse points in inspected or edited profile paths refuse. User-selected session paths are explicit read inputs; they never change the destination of a saved global/personal layer.

## Automated validation

```powershell
dotnet build controller/UGEVR.Controller -c Release
python tests/test_profiles_cli.py
```

The checks invoke the actual CLI in temporary stores. They cover all five layers, per-value provenance, same-named game identities, round-trip, reset, concurrent snapshots, stale edits, 64-bit revisions, schema/identity/build mismatches, invalid and unknown settings, duplicate/oversize data and prohibited write scopes. A Windows file handle deliberately denies replacement to verify preservation of the old profile and staging cleanup. Another fixture denies file creation only in its temporary settings directory to exercise staging failure, then restores that directory's exact original ACL. No VR SDK or proprietary game assembly is used.

## Base camera motion

The OpenVR injector accepts four optional restart-only settings under `[Tracking]`. Set `BaseXHalfLifeMs`, `BaseYHalfLifeMs`, `BaseZHalfLifeMs` and `BaseYawHalfLifeMs` independently. Use 0 for immediate following (default), -1 for freeze or 1 through 10000 for smoothing in milliseconds. See [camera behavior](manual-prototype.md#base-camera-motion) for reset rules and limitations.

For example, save `--setting Tracking.BaseYHalfLifeMs --value 100` to smooth vertical motion. Use the current revision for the selected scope. Preview reports a restart when the resolved value changes. The controller clears inherited motion overrides and passes the resolved X, Y, Z and yaw values as a single startup setting. A nonzero request requires an exact `base_motion_ms` acknowledgment from the injector. Older sessions without these fields use the zero baseline.
