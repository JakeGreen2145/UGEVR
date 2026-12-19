# Earlier OpenVR experiments

These results describe specific historical runs. See [software status](software-status.md)
for the current named gameplay matrix and the package used for each game.

## Shared development packages

The [shared-package smoke checks](simulated-openvr-regression.md#firewatch-renderer-restoration-and-pause-2026-12-17) verified all 26 deployed files in both running games against the same archive. Firewatch passed seven stereo checkpoints including pause and resume. Outer Wilds passed five including tracking recovery and campfire interaction. These simulator results leave the [physical gameplay gate](https://github.com/JakeGreen2145/UGEVR/issues/30) open.

The [December 2026 simulated OpenVR regression](simulated-openvr-regression.md#overlay-position-reads-2026-12-17) verified 220 stereo pairs across three fresh launches each of Firewatch and Outer Wilds on the same development archive. The [simulated hands](simulated-openvr-regression.md#simulated-hands) use SteamVR with a local test driver. Outer Wilds used the [full-view fade setting](session-controller.md#experimental-rendering-presets) and an [opt-in workaround](session-controller.md#test-game-presets) for a game exception on return to title. Firewatch body clipping, intermittent focus loss and SteamVR shutdown timeouts remain open. Neither game sustained 90 Hz. Physical gameplay remains unverified.

## Title scenes and tracking

The same plugin binary rendered the 3D title scenes of two originally non-VR games:

| Game | Unity version | Runtime |
| --- | --- | --- |
| Firewatch | 2017.4.40f1 | Mono CLR 2 |
| Outer Wilds | 2019.4.39f1 | Mono CLR 4 |

Both final runs exceeded 16,000 successful paired eye submissions. Fourteen tracking checks passed across the two games, covering translation, yaw, pitch, roll and reset. The checks compared an independent OpenVR client's pose matrices against the injected eye transforms, verified 64 mm eye separation, and checked that the game camera was restored after rendering. Outer Wilds' title camera also moved independently while the injected views followed it.

**These tests used a simulated SteamVR headset.** They establish a working software path and promise for generalization, not universal compatibility. [Validation metrics](validation.json) contain the recorded checks. Raw captures and machine-specific evidence are kept outside the public repository.

## Steam Frame and input probes

An additional Steam Frame transport probe streamed Firewatch and Outer Wilds using the same development distribution. Both games reached paired eye submission, Windows SteamVR identified the launched game as its renderer, and headset runtime screenshots showed game scenes. A distinctive synthetic pose applied on the headset reached Windows with matching pose matrices. This validates the wireless runtime path; it does not validate physical sensor tracking, lens output, comfort or sustained gameplay.

Later automated probes used explicitly enabled owned public InputSystem and Rewired controllers. Outer Wilds responded to ordinary Wake, movement, look, marshmallow roasting and B/Cancel exit. Firewatch responded to movement, turning, pitch and backpack pickup, which opened the elevator doors. Public movement/look readbacks matched the owned controller to original game actions. An opt-in local-pose restoration experiment passed three previously failing roasting-state comparisons in a fresh Outer Wilds run. Its default remains unchanged. Headset UI readability, broader restoration coverage and the accepted three-to-five-minute gameplay gate remain open. No physical gameplay run has qualified. See the [physical probe results](physical-probes.md).
