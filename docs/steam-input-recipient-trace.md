# Steam Input recipient trace for a named Unity player

The [offline recipient checker](../tests/SteamInputTrace/SteamInputTrace.csproj) verifies one planned digital action in a named Unity player while the capture reports VR emulation active. The checked trace covers a competing emulated gamepad, disconnect, stale input, and fresh reconnect. The checker reads files and does not load Steam, Unity, or a controller API.

## Remap origin stays unknown

`SteamInputDigitalReceipt` carries the app ID, controller, action set, digital action handle and action name, plus generation, frame and edge or loss. The [Unity fixture](steam-input-unity-fixture.md) records those logical identities and recipient results. Neither records the physical control before or after a Steam remap. A `SteamInput` receipt label describes the reported software route. It cannot distinguish an unchanged binding from a changed physical origin. This checker always returns `remapOrigin=unknown`, and rejects fields that try to supply an origin claim inside this trace format.

A future separately authorized run needs independent before-and-after physical-origin evidence for the same named action and configuration on the same player build, as well as the recipient trace. Keep driver or Steam configuration evidence separate from the game's callback receipts. The checker compares supplied observations to the plan. It does not establish the authenticity or completeness of the recording by itself, and a synthetic passing trace is no runtime result.

## Plan and capture

Supply a plan prepared independently of the recipient observations:

- `capture` contains `trial`, `player`, `playerSha256` and `recipient`. The SHA-256 identifies the intended player binary and must match the capture metadata.
- `initial` and `reconnected` each contain `app`, `actionName`, `controller`, `actionSet`, `action` and `generation`. Keep the same App ID and exact action name across both bindings. Use a higher generation after reconnect. Provide the independently selected handles for each binding, including reused handles if observed. Preserve full unsigned integer precision.
- `competingDevice` is the app-local identifier of the competing emulated gamepad. A Steam controller handle and a gamepad identifier are separate namespaces.

The trace contains a matching `capture`, `observedRoutes` listing `SteamInput`, `Vr` and `EmulatedGamepad` once each, and `ticks`. Instrument all three game ingress paths and retain every game delivery for the target action during each tick, including unexpected ones. Each tick has a positive contiguous `frame`, the observed `action` identity, `vrEmulationActive`, `steamPressed` (a boolean or null when no sample is available), `competition` (a record or null), and ordered `receipts`. A receipt contains `recipient`, `route`, `action`, `frame`, `edge` and `loss`. Use the exact event and source names below. The optional competition record has `device`, `route: "EmulatedGamepad"` and `decision: "Refused"`.

| Tick | Independent input or loss observation | Recipient result |
| --- | --- | --- |
| 1–3 | Initial neutral levels | Admit on tick 3 only |
| 4–5 | Press, then hold | One Steam Input press |
| 6 | Hold and attempt delivery from the planned competing gamepad | Explicit gamepad refusal, no game event |
| 7–8 | Release, then press again | One release and one press |
| 9 | Disconnect, no current sample | `Cancelled` with `Disconnected` and tick 8's frame |
| 10–11 | Reconnect while held, then observe a delayed held frame from the initial binding | No game event |
| 12–14 | Three fresh neutral observations from the new binding | Admit on tick 14 only |
| 15–16 | Press, then release | One press and one release |
| 17 | Revoke while neutral, no current sample | `Cancelled` with `Revoked` and tick 16's frame |

Ordinary receipt edges are `Admitted`, `Pressed` and `Released`, with `loss: "None"`. Both cancellation receipts retain the last accepted identity. A refusal belongs to the attempted competing route and produces no receipt. An ordinary release during loss, an extra receipt from any route, or early re-admission fails replay.

```powershell
dotnet run --project tests/SteamInputTrace -c Release -p:UseSharedCompilation=false -- plan.json trace.json
```

Run the same command without file arguments for the synthetic positive trace and adversarial controls. No Steam or Unity instance is needed.
