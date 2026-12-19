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
