# Classify profile and adaptation changes by hot reload tier

Status: Implemented for Mono OpenVR profile sessions

[Issue #770](https://github.com/JakeGreen2145/UGEVR/issues/770) needs to distinguish a component or VR subsystem reload from a game restart. Classify the lifecycle scope of each change independently of runtime capability. A change set retains every tier it spans so a later planner can reason about dependencies and acknowledge outcomes separately.

| Tier | Lifecycle scope | Initial examples |
| --- | --- | --- |
| `Instant` | Publish new state at a safe frame boundary. | World scale, selection of an already loaded camera slot, and game pitch/roll retention. |
| `ComponentReload` | Replace or reconfigure one owned component after its old callbacks and resources retire. | Overlay, HUD, and game input adapter settings. |
| `VrReinit` | Drain and rebuild VR rendering or the XR session in the running game. | Render scale, swapchain settings, and XR session settings. |
| `GameRestart` | Start a new game process to load startup state. | Engine/bootstrap changes and settings with only a shipped startup path, including stored camera slot positions. |

The controller uses the active session heartbeat to enable eye resizing and individual HUD, movement and comfort settings. Offline metadata retains conservative startup requirements. The live group excludes settings that depend on startup changes, including selection of a slot whose stored position changed.

Before any tier can drive application, the planner must verify support for the actual runtime and game, validate the complete change set, and keep dependent changes together. Independent changes may be applied separately only after that validation. Active values require runtime acknowledgment. Failed or pending values retain their reasons, and unverified routes retain their shipped restrictions.

The dry-run planner accepts one dependency group at a time. A missing capability or a game restart defers the entire group and reports every blocking tier. Capability flags are independent. Support for VR reinitialization gives no assurance that component replacement is supported. A caller may plan independent groups separately after establishing that they are independent.

An executable group orders tiers from instant updates through VR reinitialization. Rollback traverses only the started prefix in reverse, including a step that entered mutation and then failed. The executor must capture the previous state before mutation, keep rollback material until the group is acknowledged, and report failed restoration separately. The dry run neither starts work nor reports successful application or restoration.

The isolated runner accepts an already approved plan and binds every tier's apply and rollback delegates before mutation. A delegate must keep the prior state recoverable through a partial failure. Apply returns only after acknowledgment. The receipt separates the primary apply failure from each rollback outcome, and rollback keeps going if one restoration fails. A dry run returns the plan without invoking operations. The controller uses this runner for [reviewed profile application](../profiles.md#review-and-apply-saved-changes).
