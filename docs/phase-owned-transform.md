# Cooperative phase-owned object transforms

`AuthoringPhaseTransformScope` is a default-off route for a cooperative host
that owns a temporary object and a synchronous simulation phase. It applies a
reviewed local pose while the host's gameplay receiver runs, so a fixture muzzle
or collider child can observe the moved hierarchy. The ordinary visual-only
attachment still uses its own mesh safety checks.

1. Construct the scope with an enabled Unity-thread browser, an opaque phase
   owner and explicit opt-in. Pass approved roots and a literal GameObject
   selector to `PreviewTarget`. Review its exact child target. A scope root
   cannot be moved. The host supplies roots that contain only objects it owns.
2. Call `ConfirmTarget` with the exact current preview. No write occurs until
   the host calls `TryRunPhase` with that approval, its phase owner, and a
   strictly increasing step. Pass a local position in Unity units and a
   unit quaternion in the selected object's parent space.
3. Run synchronous receiver work inside the callback and finish it before
   return. The host owns simulation scheduling and any required physics
   synchronization. The scope applies no forces, dispatches no actions,
   and installs no update callback. It must stay out of production render
   and unowned physics paths.

The scope restores the exact object's owned local fields after the callback,
including when it throws. An intervening edit to an owned pose field is preserved and reported.
A changed local scale is preserved and keeps Unity's changed flag set.
A parent change or destroyed target prevents restoration writes. If operation
and restoration both fail, the exception includes both. Detach, a refused
live selection, or a phase fault clears approval. Resolve and review a
replacement explicitly. A second scope cannot borrow the same target while
the first one is active. Successfully admitted step IDs remain consumed
after detach or failure.

## Offline checks

Run `python -B tests/CameraMount/run.py`. The managed fixture independently
checks the world-space muzzle and collider-child centers before, during, and
after the scope. It checks stale approvals, wrong owner and thread, repeated
steps, restored state, and preservation of a foreign position edit after a
receiver fault. The collider stand-in observes its child transform without a
physics engine.

## Planned isolated player evidence

Use a disposable Mono player with a dedicated scene and scripted input. Give
its host an owned prop with a child muzzle Transform and a BoxCollider, plus a
protected root and a sibling control. At one explicitly owned FixedUpdate
step, sample the muzzle independently and synchronize physics before a
fixture-only overlap query. Restore the scope, synchronize again, and record
the returned positions and collision hits. The overlap query must distinguish
the baseline and moved collider with separate witness points, rather than
reading only Transform coordinates. Repeat with a throwing receiver and
confirm restoration and a stale-target refusal on a replacement object.

Bind any future run to its reviewed source, editor version, settings and
disposable workspace. Require independently replayable ordered events,
numeric zero exits, unchanged controls, and verified cleanup. This plan
has no player result and carries no execution authorization.
