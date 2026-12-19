# Controlled Unity gamepad feedback

The opt-in `-ugevr-local-feedback` fixture mode uses the two independently paired synthetic recipients in the [local input fixture](Validation.md). The original `-ugevr-local-input` run retains its own sequence and result. Choose one flag per process.

The recipient emits `Gamepad.SetMotorSpeeds` on the device paired to its `InputUser`. The production `PublicOwnedGamepad.ObserveFeedback` observer drives a separate session-local `IOwnedFeedbackOutput` recorder. A downstream typed Unity command handler verifies the device, FourCC, size and values, then consumes the synthetic command before native dispatch. Reaching that handler establishes that the production observer allowed the command through.

The staged 1.0.2 package declares the same `RMBL` layout as the 1.4.1 layout used by the observer. Its `Devices/Haptics/DualMotorRumbleCommand.cs` has an eight-byte header and two consecutive floats, low first. The runtime handler checks the resulting 16-byte packet. The production conversion emits 80 Hz on the left and 160 Hz on the right. Each positive command requests at most 100 ms. The recorder checks replacement, zero-channel stops, and expiry at the requested deadline using a synthetic clock. Its trace has no actuator output.

## Offline checks

Prepare and compile the fixture as described in [Validation.md](Validation.md#offline-checks). Also run the production observer's isolated feedback tests.

```powershell
dotnet run --project tests/OwnedFeedback -c Release -f net10.0
```

## Exclusive validation

Use a fresh disposable project from the reviewed feedback commit, with the pinned archive and owner staging receipt. Use the [batch, no-graphics editor build](Validation.md#exclusive-validation-runbook). Use the same player command with `-ugevr-local-feedback` in place of `-ugevr-local-input` and write the player log to `local-feedback.log`. No connected hardware input is needed. The fixture calls only the two synthetic recipients and performs no SteamVR, OpenXR, game or actuator operation. Only the exclusive validator runs the editor and player after queue authorization.

Require exit 0 and `LOCAL_FEEDBACK passed`. Retain the exact commit, archive and player hashes, build and player logs, and exit codes. The log must show:

- One peer command reaching the downstream handler with no owned pulse.
- Exactly 18 real `RMBL` commands reaching the downstream handler, with the expected synthetic device IDs and raw low/high values.
- Exact hand, intensity, frequency and duration for each pulse, with independent zero-channel stop and synthetic expiry checks.
- Both hand stops on simulated menu, focus, disable, source and session changes, followed by no refresh or replay from later commands on the closed observer. Current-device loss and owned-pad removal must also stop both hands. The peer remains paired through the owned device's removal.

Keep the first observed failure and the cleanup outcome if the run fails. These checks cover synthetic software routing. SteamVR vibration origins, physical actuators, shipped-game command sources and real focus transitions remain separate.
