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
after either type of exception.

## Save eye-color visibility for an explicit profile host

Save a reviewed `MeshRenderer` or `SkinnedMeshRenderer` component selector
before saving the visibility rule. With the matching game and executable
hash and current selector revision, run:

```text
UGEVR selector visibility save --storage-root STORE --game-id GAME --build-sha256 BUILD --selector-revision SELECTION --expected-revision 0
UGEVR selector visibility load --storage-root STORE --game-id GAME --build-sha256 BUILD
UGEVR selector visibility unsave --storage-root STORE --game-id GAME --build-sha256 BUILD --expected-revision VISIBILITY_REVISION
```

One rule per game and build copies the reviewed literal renderer selection
and hides it only for the separately scheduled eye-color pass. Updating the
ordinary selector does not retarget the saved rule. Supply the current
visibility revision to replace or unsave it. Unsave leaves a revision marker
without changing the ordinary selector, material bindings or calibration.

Decode the loaded mapping with `AuthoringVisibilityRecord.Read`. On the Unity
thread, create an `AuthoringProfileVisibility` with the reviewed rule,
running profile identity and a trusted reader of the same record. It defaults
off. After opt-in, show the candidate from `Inspect` and confirm that exact
handle with `Confirm`. A fresh session or scene replacement needs fresh live
approval. A changed or unsaved rule retires the old host.

Call `Render` with `EyeColor` only for a synchronous color draw whose
shadow and additional passes are scheduled separately. Call the ordinary
path outside the borrow for `Shadow` and `Additional`. Those pass requests
return `Disabled` without running the callback or writing renderer state.
`Overlap` during the color scope means defer the nested pass until restoration.
If the engine generates inseparable shadow or additional passes within
the color draw, this host cannot guarantee their output is unchanged.
There is no automatic startup or pass interception.

## Offline checks

Run `dotnet run --project tests/AuthoringOperations` for default and already-set
no-write behavior, both modes, exact selector and main-thread admission,
overlapping scopes, failure after setter and draw effects, external writes,
and old or destroyed renderers during scene transitions. The tests use a
Unity stand-in and do not establish visual output in a player.

Build the Release controller and `tests/AuthoringOperations`, then run
`python -B -m unittest discover -s tests/Authoring -p test_visibility.py`
to check round-trip persistence against a disposable store and restore the
saved selection through the managed host. The fixture observes the original
renderer state in separate shadow and additional passes and detects material
slot or sibling writes. It does not verify GPU shadow or additional-pass images.
