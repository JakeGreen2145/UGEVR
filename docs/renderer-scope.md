# Selected renderer and shadow scope

An opt-in authoring host can hide one selected renderer or suppress its shadow
casting for a synchronous render callback. Select a `MeshRenderer` or
`SkinnedMeshRenderer` component using the [object browser](object-authoring.md).
The scene path and the typed component must both be unique under the approved
roots. The scope does not search for a body, accessory or camera.

| Mode | During the callback |
| --- | --- |
| `None` (default) | Refuses the scope and performs no edit. |
| `Hidden` | Sets `Renderer.forceRenderingOff` on the selected component. Unity leaves the renderer's enabled state intact. |
| `NoShadowCasting` | Sets `Renderer.shadowCastingMode` to `Off`. Refuses an existing `ShadowsOnly` renderer to avoid revealing its mesh. |

The default project route and the existing first-person body filter use their
usual paths. The scope owns one renderer property and leaves the GameObject,
colliders, transforms, materials, probe anchors and enabled flags untouched.
Use the separate [material slot scope](material-scope.md) to borrow one
material binding under the same renderer ownership guard.
Unity visibility can affect animation culling and game callbacks. Approve only
a renderer whose visibility and shadow settings the game does not rely on for
gameplay. [Unity renderer visibility API](https://docs.unity.cn/2019.3/Documentation/ScriptReference/Renderer-forceRenderingOff.html)

## Apply and restore

On the Unity main thread, pass the exact, separately approved component
handle to `AuthoringRendererScope` with the selected mode. Call `Render` with
the current browser, the full approved roots, that same handle, and a
synchronous draw callback. Wrap a coherent stereo pair in one callback when
both eyes should see the same scope. Schedule at a phase without gameplay
updates and keep any legacy body filter or other renderer owner serialized with
this scope.

`Rendered` means the callback completed. Any other returned status means it
did not run. The host can use its ordinary draw path in that case. Two active
scopes cannot borrow the same renderer, even for different properties. Scopes
for different renderers can nest. A property already at the requested value
is left alone.

Restoration runs before return, including after a throwing draw or partial
setter failure. The scope restores the exact captured component if it still
holds the scoped value. An intervening different value is preserved. A writer
that changes away and back to the scoped value is indistinguishable from
unchanged state, so the host must coordinate other writers. Cleanup never
follows the selector to a replacement. If a renderer is destroyed, cleanup
reports the lost target without writing to it. If the old component survives
a scene transition, only that component is eligible for cleanup. Resolve and
approve a fresh handle before rendering a replacement.

An apply or draw exception propagates after successful cleanup. When cleanup
itself fails, `AuthoringRendererRestorationException` retains the original
operation error, if any, and the restoration failure. Stop using the scope
after either type of exception. There is no persistent renderer setting or
automatic startup.

## Offline checks

Run `dotnet run --project tests/AuthoringOperations` for default and already-set
no-write behavior, both modes, exact selector and main-thread admission,
overlapping scopes, failure after setter and draw effects, external writes,
and old or destroyed renderers during scene transitions. The tests use a
Unity stand-in and do not establish visual output in a player.
