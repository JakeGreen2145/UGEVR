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
