# Paired OpenXR action ownership

The [paired analog mapper](openxr-actions.md) accepts both hands from the
same prediction. A recording `IOwnedDualGamepad` consumes the results
without creating a Unity input device. The default renderer does not
request action exports.

## Ownership
The host attaches one set to the existing session before polling. During a
prediction it copies both hands under one generation, frame and display time.
The main thread takes that snapshot once inside the eye callback. The mapper
receives it only after successful scheduling. The graphics and pose contracts
retain their original structures. There is no second frame wait or event loop.

On focus loss, revoke input even if the session immediately regains
focus in the same event batch. The previous recipient must report
neutral and confirm removal before three neutral predictions can admit
its successor. Seal the route before host drain. A failed native action
destroy blocks replacement.

## Offline checks

Run `scripts/Test-OpenXRActions.ps1` for scripted dispatch and mapping.
See [binding profiles](openxr-binding-resolver.md) to configure paths
and the [local SDK](../sdk/local/README.md) to observe accepted actions.
Verify physical tracking and game input separately.
