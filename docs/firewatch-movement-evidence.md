# Firewatch paired movement evidence for #47

Keep conversion disabled. The [paired mapping](rewired-input-diagnostic.md) supplies MoveXAxis (29) and MoveYAxis (30). The [public adapter](../src/PublicOwnedRewiredInput.cs) checks SystemPlayer identity. Neither that check nor the [observed walk](simulated-openvr-regression.md) identifies the recipient at consumption. The movement contract reviewed here is at [6a33db0](https://github.com/JakeGreen2145/UGEVR/blob/6a33db0/docs/movement-reference.md).

## Public candidates in the desktop build

Read-only inspection of public managed signatures in Assembly-CSharp.dll, SHA-256 `145b56aebe921c0fdc660a4e64008272e09a283332146958ce2f356c7490522a`. Tokens below apply only to this assembly. No method bodies were inspected or game methods called.

| Public surface | Token | Limit |
| --- | --- | --- |
| vgInputManager.RewiredInputState (static vgRewiredInput) | 0400066a | Candidate input wrapper |
| vgRewiredInput.player (Rewired.Player) | 0400067e | Reference equality could reject a mismatch but cannot prove who reads the actions |
| vgRewiredInput.IsHandlingInput(), GetAxis(string) | 0600070e, 06000713 | Neither returns a consuming object or update identifier |
| vgPlayerController.playerGameObject (static GameObject) | 04000aac | No demonstrated binding from the wrapper to this object or proof of exclusive local control |
| vgPlayerController.isSpawning, playerSpawned (getters) | 06000c0e, 06000c10 | Possible vetoes, insufficient to identify a session or exclude replacement |
| vgPlayerController.strafeInput, forwardInput (float fields) | 04000ab4, 04000ab3 | No provenance or sample time |
| vgPlayerController.GetLocomotionInput() (Vector2) | 06000c2b | Signature leaves axis order, freshness and side effects unresolved |
| vgPlayerNavigationController.physicsVelocity (Vector3 getter) | 06000c85 | Velocity can reflect inertia or collision and gives no heading at rest |
| vgCameraController.appliedBodyYaw (float field) | 04000995 | Camera state gives no proof of the navigation basis, units or sampling phase |
| vgPauseManager.isPaused (getter), vgInputContext.uiContext, vgInputManager.defaultContext | 06000496, 040005f9, 04000651 | Unpaused does not establish gameplay. A default context does not identify the active input stack |

No inspected public contract ties a particular input update to a unique local controller, effective movement context and current world-space movement axes. The player root, model and steering basis could turn at different times. A same-frame read of an old vector would still be stale.

## Smallest discriminating observation

For a separately authorized observation, leave conversion off. Follow one ordinary neutral, forward, neutral, right, neutral sequence on clear level ground with independent look and body headings. Repeat after turning the body while holding look fixed if possible. Record only transient object identities, frame and update order, and horizontal vectors.

1. At delivery, compare the owned map's player to the game wrapper's player by reference. At the game's existing movement read, correlate the actual reader, action pair and resulting locomotion request with the spawned object and navigation component. Check for other readers. Observe existing calls only. Calling the getter again could change state or sample another update.
2. Compare the requested world directions before collision with the candidate body's horizontal forward and right at that update. Check that the basis is already available at delivery and remains valid through consumption. Coincident headings or displacement alone leave this unresolved.
3. Bracket a pause, an unpaused UI context and a player replacement or scene transition with neutral input. Identify the effective context and when the old recipient stops being valid relative to the next callback. Require fresh binding after replacement, disable or generation change.

This observation can rule out candidates. Enabling a provider still requires a repeatable public way to check exclusive local ownership, effective context and the calibrated basis on every tick. Reject remote, ambiguous, stale or unavailable samples. Preserve the original stick only for a verified local menu under the conversion contract. If ordinary public observation cannot identify the reader or distinguish the headings, keep the route disabled.
