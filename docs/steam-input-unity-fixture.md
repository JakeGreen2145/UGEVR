# Cooperative Unity Steam Input fixture

The [Unity fixture](../sdk/examples/steam-input-unity/SteamInputUnityFixture.csproj) uses the [cooperative digital adapter](steam-input-cooperative.md) and an independent recipient component. Its source supplies synthetic application-owned action snapshots. The fixture is intended for a disposable scene with explicitly assigned, distinct local and peer components. It arms only with the exact `-ugevr-steam-input-unity` argument. It never samples Steam or Unity input and never discovers a device or recipient.

## Offline checks

```powershell
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'
dotnet run --project tests/SteamInputUnity -c Release -p:UseSharedCompilation=false
dotnet build sdk/examples/steam-input-unity -c Release -p:UseSharedCompilation=false
```

The first command invokes the same fixture and recipient source against simple stand-ins for Unity component lifecycle and logging. It uses the real SDK adapter assembly. The second compiles the fixture against installed Unity 2019.4.31f1 reference assemblies. Neither command launches Unity or Steam.

The recipient's trace checks eight Steam Input receipts, one normal release action and one separate synthetic competing press. The competing route supplies its press only after the Steam Input cancellation clears the old hold. Identical frames, continued holds, foreign recipients, and old generations produce no extra receipt. A held reconnect needs three new neutral frames. The synthetic disconnect cancels the last held press without executing a release. The offline executable compares complete ordered receipts, including action identity, generation, frame, loss reason and the independently maintained held/release state. It also verifies opt-in, component selection, and disable cancellation.

## Remaining Steam Input evidence

A separately authorized run must use a cooperating Unity player with an application-owned Steamworks session and a named digital action in its action manifest. Apply a known Steam Input remap for that action in the selected app. Retain evidence of the selected app, action set, controller and action handle, the changed physical origin, the actual Unity recipient's press/hold/release receipts, and cancellation and fresh reconnect. With VR emulation active, establish that one deliberate source produces one action and that emulated gamepad output cannot reach the same action in parallel. This fixture supplies the synthetic recipient contract and a trace to compare. It does not establish an actual Steam remap, coexistence with Steam Input's gamepad emulation, or shipped-game support.
