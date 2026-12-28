# UGEVR software status

## December 2026 development results

The most exercised path is **Windows x64, Mono, Direct3D 11 and OpenVR** through SteamVR. Physical headset gameplay, comfort, roomscale operation and sustained 90 FPS remain unverified.

- **Firewatch** reached gameplay. In a December 23 test after turning and walking, the application submitted 1,468 unique stereo pairs in 30 seconds at 1252 x 1252 per eye with a 120 Hz simulator. That is 48.93 accepted pairs per second. A 90 Hz run recorded 43.03 pairs per second. Neither run measured frames displayed on a physical headset.
- **Outer Wilds** and earlier Firewatch builds reached 25 stereo checkpoints each across five simulated profiles. Two drivers were loaded in those sessions, so the results cannot establish isolated headset compatibility. Watch for focus loss and body clipping. See [gameplay input](gameplay-input.md) for the scope of each adapter.
- **Ori and PowerWash Simulator** each accepted 30 stereo pairs in experimental integrations. Both had shutdown problems. These experiments do not establish general IL2CPP game support.

## Rendering coverage

Controlled Unity players exercised 24 combinations across Mono and IL2CPP, Built-in, URP and HDRP, Direct3D 11 and 12, and OpenVR and OpenXR. These checks used specific builds and simulated devices. A retail game can change the camera, input routing or render order, and may fail even with the same Unity settings.

Start with [player inspection](installed-player-inspection.md) before trying a game. [Report problems](../CONTRIBUTING.md#report-a-compatibility-problem) with the exact build and runtime, and say whether you used a physical headset.

## Automatic settings for Mono players

New installations use `auto` for the following settings. Existing configuration files keep their saved values, including `false`, `Off` and `disabled`. To use detection after upgrading, change the relevant saved values to `auto` and restart the player. Firewatch and Outer Wilds launch presets keep their own input and HUD settings.

- **Rendering.** The injector reads the current Unity pipeline asset, falling back to the legacy property on older engines. For URP and HDRP it requests the matching camera route, stereo coordinator and supported reuse hooks. Built-in, unknown and unreadable pipelines skip automatic SRP hooks. `Rendering.UseUniversalCameraPass`, `UseHighDefinitionCameraPass`, `EnableSrpCoordinator` and `EnableSrpStereoReuse` accept `true`, `false` or `auto`. `UGEVR_SRP_STEREO_REUSE=0` suppresses automatic SRP selection and disables reuse. The dedicated SRP 7 camera passes still require Unity 2019.4.31f1 and use a full-screen viewport on display 0 when automatically selected without a configured viewport. Other OpenVR versions use the general SRP path. Standalone OpenXR still requires a supported dedicated pass for SRP.
- **Controllers.** `Input.NativeInputRouting=auto` selects gamepad routing for a connected OpenVR hand or a valid live OpenXR D3D11 controller pair when the input route is free. Game profiles, scripted actions and active native input providers retain ownership. Use `disabled`, `gamepad`, `kbm` or `hybrid` to choose explicitly. `UGEVR_NATIVE_INPUT_ROUTING` takes precedence. The experimental V5 route still requires explicit input selection.
- **Screen UI.** `UI.CaptureScreenUiMode=auto` projects overlay and screen-camera canvas roots in an isolated Built-in pass with texture copy support. World-space canvases stay in the scene. Use `off` to disable capture or `on` to request it. A saved `false` for either `CaptureOverlayCanvases` or `CaptureScreenCameraCanvases` prevents automatic combined capture. Existing overlay-only selections keep their original path.
- **Foveation.** `FoveatedRendering.Mode=auto` honors the legacy `Rendering.FoveatedRendering` preset. With both set to `auto`, D3D11 NVIDIA players without a game preset try Balanced shading. NVAPI checks the first live eye texture. Unsupported hardware stays off. OpenXR uses eye tracking when valid gaze is available and returns to centered fixed shading on tracking loss. Set `FoveatedRendering.EyeTracked=false` for fixed shading or `UGEVR_D3D11_VRS=0` to disable VRS.

Look for `SESSION_AUTO` in the injector log or the session feature summary. It reports `detected_pipeline`, `auto_srp_enabled`, `auto_input_mode`, `auto_ui_mode` and `auto_vrs_mode`. A VRS value of `pending` means the device check has yet to complete. These settings do not establish headset compatibility or confirm that a game consumes controller input.
