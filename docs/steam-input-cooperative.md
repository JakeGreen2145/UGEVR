# Cooperative Steam Input digital action delivery

[UGEVR.SteamInput](../sdk/steam-input/UGEVR.SteamInput.csproj) is an opt-in adapter for an application that already owns its Steamworks integration and local game input recipient. It consumes one digital action per route. The C# inputs and receipts are value copies. The assembly has no Steamworks library dependency.

## Application boundary

1. Select the Steam Input controller through the application's own local-player binding. Use the application's App ID, the selected controller handle, a known action set handle, and a digital action handle from a unique action name in the application's action manifest. Steam Input resolves action names outside the context of an individual set, so separately require the selected controller's current set to match the expected one. [Valve ISteamInput reference](https://partner.steamgames.com/doc/api/ISteamInput#GetDigitalActionHandle)
2. Construct one `SteamInputDigitalRoute` for the local recipient and keep it on that recipient's input thread. Call `TryBind` with the recipient reference, exact action identity, and a positive generation. The application selects this route exclusively for that game action before declaring `OwnsRecipient`. If OpenXR, a virtual gamepad, or another route supplies the same action, revoke Steam Input delivery before that route takes over.
3. After the application's normal Steam Input update, copy the current controller, set and action identity to `SteamInputDigitalFrame`. Set `Active` and `Pressed` from the app's `GetDigitalActionData` result. Supply one fresh application frame number per update along with the caller's connection, focus and ownership state. Use only values obtained for the selected app, controller and action. [Valve ISteamInput reference](https://partner.steamgames.com/doc/api/ISteamInput#GetDigitalActionData)
4. Deliver every successful `TrySubmit` or `TryRevoke` receipt synchronously to the same local recipient. Map `Pressed` and `Released` to the recipient's normal action transitions. Clear held state on `Cancelled` without invoking a release-only action. Revoke on teardown or when ownership, focus or connection is lost and no new frame will arrive. An application using Valve's device callbacks can identify a disconnect from the callback's controller handle and dispatch revocation on its input thread. [Valve disconnect callback](https://partner.steamgames.com/doc/api/ISteamInput#SteamInputDeviceDisconnected_t)

The adapter validates the entire identity tuple for every current-generation frame. Three fresh neutral frames precede admission. Identical duplicate frames and unchanged holds have no receipt. Conflicting duplicate or regressed frame numbers, inactive input, and ownership or identity changes close the binding. Cancellation carries the last accepted frame and original identity even if the bad frame supplied a different identity. Stale generations do not count toward admission. A replacement requires an explicit higher generation and starts neutral.

The application owns the Steamworks lifecycle, route selection and the connection status it supplies. The adapter does not initialize Steam Input, enable callbacks, invoke its frame update, enumerate devices, change bindings or write any system settings. Legacy Steam Input gamepad emulation, external remap attribution and compatibility with a named Unity game's input route require separate evidence.

## Offline fixture

```powershell
dotnet run --project tests/SteamInput -c Release -p:UseSharedCompilation=false
dotnet build sdk/steam-input -c Release -p:UseSharedCompilation=false
```

The synthetic fixture uses an independent recipient to count normal release actions and to verify that disconnect and revocation clear held state. It challenges peer and wrong-thread calls, competing delivery, focus, inactive actions, wrong app/set/controller/action identities, stale and conflicting frames, held reconnect and one edge per transition. These checks establish the cooperative managed adapter contract.
