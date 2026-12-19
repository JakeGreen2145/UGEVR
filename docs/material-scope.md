# Temporary material slot scope

Use `AuthoringMaterialScope` to bind an existing material to one slot of an
approved MeshRenderer or SkinnedMeshRenderer for a synchronous draw. Select
the component through the [object browser](object-authoring.md) and have the
host explicitly approve its live handle, the slot index, and the replacement
asset. The host owns the asset and keeps it alive for the entire scope.

The scope reads and assigns `Renderer.sharedMaterials`. Unity returns a copy
of the array of references. Only the selected index changes. The scope
leaves the original and replacement Material objects, their properties, and
other renderers that share them untouched. The caller supplies a preexisting
asset, so no material instance is created by the scope.
[Unity shared material API](https://docs.unity3d.com/jp/2019.4/ScriptReference/Renderer-sharedMaterials.html)

Construct the scope with the selected handle, its zero-based slot, and the
approved replacement. The default is disabled. Explicitly enable it only
for an approved visual effect. On the Unity thread, call `Render` with the
current browser, full approved roots, same handle, and a synchronous draw
callback. Wrap both eyes in the same callback if the stereo pair should see
the same override. A result other than `Rendered` means no draw ran. The
caller may use its ordinary draw in that case. Invalid indices, a missing or
destroyed replacement, a stale or ambiguous renderer, and an overlapping
renderer borrow are refused. When the slot already references the replacement,
the draw runs with no writes.

If approval occurs before rendering, use the constructor overload with
`expectedSlotCount` and `expectedOriginal` from the approved renderer's
slot list. Pass `null` for a genuinely empty slot. On each render,
`StaleMaterialApproval` means the list length or selected material no
longer matches, or the approved material was destroyed. That call skips the
draw and leaves the renderer alone, even if the selected slot now holds
the replacement. Review the current slot before creating a new approval.
Unrelated slot changes do not invalidate the approval. The original
constructor takes its restoration baseline at draw time.

The [renderer and shadow scope](renderer-scope.md) shares the same ownership
guard. Scopes on the same renderer cannot overlap, even when they target
different properties or slots. Different renderers can nest. Coordinate with
legacy renderer owners and any external writers during the draw. The callback
is a render phase and should avoid gameplay updates and asset or hierarchy
changes.

Cleanup reads the latest slot list so edits to other slots are preserved. It
restores the borrowed slot only when it still holds the replacement and the
list length still matches. If the list was resized or the selected slot was
changed by another owner, cleanup leaves those edits in place and reports the
failure. A renderer that survives a scene transition can be restored as the
original instance. Cleanup never follows a selector to a replacement. A
destroyed renderer or destroyed original material is reported without
assigning a replacement or a dead asset. Use the existing
`AuthoringRendererRestorationException` to distinguish draw and cleanup
errors when both occur. Stop using the scope after an exception.

This boundary stores no asset choice and has no automatic startup hook.
`dotnet run --project tests/AuthoringOperations` exercises default and
already-set no-write behavior, shared references, both ownership directions,
partial setter and draw failures, conflicting slots, changed slot counts,
and a destroyed original material against a Unity stand-in.

## Borrow slots across a selected renderer set

For one synchronous draw that needs several overrides, construct an
`AuthoringMaterialBinding` for one reviewed slot on each renderer. Include
its expected slot count and original material. Pass up to 16 distinct
bindings to an explicitly enabled `AuthoringMaterialSetScope`, then supply
the exact approved handles in the same order to `Render`.

The scope checks every handle, obtains each existing renderer lease and
checks all approved slot baselines before assigning any slot. A duplicate
renderer, foreign lease, stale selection, or stale slot prevents the
group draw. The draw runs once with the full set applied. Cleanup restores
in reverse order using the same ownership checks as the single-slot scope.
The set revalidates the exact typed handles and structural owners after all
assignments and before drawing. A hierarchy change that makes an approved
target ambiguous skips the draw and restores the original borrowed slots.
An intervening edit to a borrowed slot is preserved and reported. Other
slots, renderers and shared Material assets stay outside the override.

The managed authoring fixture exercises successful restoration, refusal
before any writes, a later setter that fails after assignment, and a draw
failure with an intervening edit. Canvas conversion is a separate concern.
