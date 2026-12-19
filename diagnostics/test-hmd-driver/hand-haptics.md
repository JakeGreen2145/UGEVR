# Simulated hand haptic events (#46)

Run the offline check from this directory with `./tests/check-hand-haptics.ps1`.
It compares the opt-in resources with the default controls and compiles and runs
a fake driver input, event queue and log against the vendored OpenVR types.
`./build.ps1` compiles the DLL. Neither check loads the driver into SteamVR.

For a separately authorized isolated run, both `simulateHands` and
`recordHandHaptics` must be true under `driver_unityvrtest` at initialization.
The default path keeps the original input profile and never creates haptic
components or polls events. The opt-in profile adds each hand's legacy haptic
action and `/output/haptic`. Component failure leaves simulated input available.

The provider is the sole consumer of its server event queue. Polling removes
all event types. Non-haptic events currently have no handler and count as
`unrelated`. Add future handlers to the same dispatch loop.

Read `TEST_HAPTIC` lines in the driver log in order. Bind records identify
the hand, device index, property container, component and creation error.
Event records give sequence, host receipt time (GetTickCount64 milliseconds),
reported age, duration, frequency and amplitude. Zero values are preserved.
Only an exact active pair qualifies as `left` or `right`. An unspecified index
is allowed. A supplied index must agree.

- `wrong-hand` means crossed live handles or a contradictory live hand index.
- `unknown` means an unrecognized handle or foreign device index.
- `stale` means an exact retired pair. Reactivation cannot reuse that pair
  in this provider session because the event has no generation field.
- `malformed` covers zero handles, invalid indices, nonfinite or negative
  quantities and amplitude above one. This check takes precedence.

Each frame polls at most 64 events. Each session retains up to 32 bindings
including retired pairs, logs up to 32 binding failures and records the first
256 haptic events including refusals. Further haptic events trigger one
`trace-full` marker and count as drops. The cleanup line reports saturating
counts. Budget hits indicate full batches, not known drops. Missing cleanup,
unread events, upstream losses and log truncation limit completeness.

Compare a known independent left/right stimulus with the recorded destination.
A valid pair cannot identify the sender or reveal which hand the sender intended.
These software observations cannot prove physical actuation or stopping.

## Replay a diagnostic pulse pattern

Use `-SimulateHands -RecordHandHaptics` with `scripts/Use-IsolatedTestHeadset.ps1` in a dedicated shell. The setup and driver reject named headset profiles because their fingerprints cover the original bindings. The [isolated pulse probe](../HandPulseProbe/README.md) provides a separate stimulus.

For the independent sequence left 1,000 microseconds, right 3,000 microseconds, left 2,000 microseconds, run `python -m diagnostics.hand_trace PATH_TO_VRSERVER_LOG` from the repository after driver cleanup. The verifier requires exactly one complete trace with two distinct hands, matching handles, ordered events, pulse durations within half a microsecond, and no reported drops or binding failures. It reports the observed amplitude, frequency and receipt times. It cannot infer sender identity, prove timing at the actuator or rule out upstream losses.

The offline check feeds events through the C++ recorder and replays its actual output with deliberate corruptions. The isolated run below shows why the replay checks width separately.

## Observed SteamVR translation

The first run stopped before initialization because the server held a log writer. After changing the reader to share the live log, isolated run `openvr-1fdfa1ac52d640c19311d7288ccff779` on SteamVR 2.19.7 recorded three requests and three events. The client exited zero. The driver reported no drops or binding failures and two full polling batches. Shutdown completed normally.

| Hand | Requested width | Reported duration | Frequency | Amplitude |
|---|---:|---:|---:|---:|
| Left | 1 ms | 5 ms | 100 Hz | 0.25 |
| Right | 3 ms | 5 ms | 100 Hz | 0.75000006 |
| Left | 2 ms | 5 ms | 100 Hz | 0.5 |

The hand sequence and both handle pairs matched. Exact pulse duration failed on every event. The verifier prints measured durations alongside expected widths for a structurally complete trace and exits 2 on this mismatch. This single diagnostic run cannot establish a general conversion law, gameplay delivery, actuator timing or physical vibration.

## Replay vibration actions

Use `python -m diagnostics.hand_trace --actions PATH_TO_VRSERVER_LOG` only for the separate action stimulus. This selects a fixed sequence of 100 ms events. The first left event requires 80 Hz at 0.25 amplitude, the right event 160 Hz at 0.75, and the second left event 80 Hz at 0.5. The verifier allows less than half a microsecond of duration error and at most 0.000001 of amplitude error. Frequency must match exactly.

The default verifier still expects the original legacy widths. Neither mode falls back to the other. The offline test uses one C++ recorder process to emit both traces, then checks each against the wrong mode and rejects altered frequency or amplitude. Driver timestamps measure receipt order. A driver log alone cannot prove client spacing, stopping or physical vibration.
