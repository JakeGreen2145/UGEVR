# UGEVR software status

## December 2026 development results

The most exercised path is **Windows x64, Mono, Direct3D 11 and OpenVR** through SteamVR. Physical headset gameplay, comfort, roomscale operation and sustained 90 FPS remain unverified.

- **Firewatch** reached gameplay. In a December 23 test after turning and walking, the application submitted 1,468 unique stereo pairs in 30 seconds at 1252 x 1252 per eye with a 120 Hz simulator. That is 48.93 accepted pairs per second. A 90 Hz run recorded 43.03 pairs per second. Neither run measured frames displayed on a physical headset.
- **Outer Wilds** and earlier Firewatch builds reached 25 stereo checkpoints each across five simulated profiles. Two drivers were loaded in those sessions, so the results cannot establish isolated headset compatibility. Watch for focus loss and body clipping. See [gameplay input](gameplay-input.md) for the scope of each adapter.
- **Ori and PowerWash Simulator** each accepted 30 stereo pairs in experimental integrations. Both had shutdown problems. These experiments do not establish general IL2CPP game support.

## Rendering coverage

Controlled Unity players exercised 24 combinations across Mono and IL2CPP, Built-in, URP and HDRP, Direct3D 11 and 12, and OpenVR and OpenXR. These checks used specific builds and simulated devices. A retail game can change the camera, input routing or render order, and may fail even with the same Unity settings.

Start with [player inspection](installed-player-inspection.md) before trying a game. [Report problems](../CONTRIBUTING.md#report-a-compatibility-problem) with the exact build and runtime, and say whether you used a physical headset.
