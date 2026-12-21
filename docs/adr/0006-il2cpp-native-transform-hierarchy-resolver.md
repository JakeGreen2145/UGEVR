# ADR 0006: Native IL2CPP `Transform` Hierarchy & 6DOF Attachment Resolver

## Status
Accepted

## Context
6DOF weapon/hand attachment and camera-rig mounting in UGEVR require canonical hierarchy paths (e.g., `PlayerRig/CameraOffset/RightHand/WeaponSocket`), bounded child/descendant lookup, active-in-hierarchy checks, and safe world/local pose reads and writes. In stripped Unity IL2CPP titles, managed `Transform.parent`, `Transform.GetChild`, `Transform.Find`, and `GameObject.activeInHierarchy` wrappers are frequently stripped even though Unity's native scene-graph internal calls remain present in `GameAssembly.dll`.

## Decision
Add [Il2CppTransformHierarchy.h](../../src/Il2CppTransformHierarchy.h) and [Il2CppTransformHierarchy.cpp](../../src/Il2CppTransformHierarchy.cpp) composing `Il2CppRuntimeApi` (ADR 0004) with Unity `Transform` / `Component` / `GameObject` / `Object` icalls:

- **Unity 2018–2023 & Unity 6000 ABI support:** Auto-detects direct (`GetParent` / `GetChild`) vs marshalled (`GetParent_Injected` / `GetChild_Injected`) icalls and validates managed `Transform` and `GameObject` handles through SEH-guarded `TryReadCachedNativePtr` + `SafeCheckSubclass` before invoking any icall.
- **Cycle-safe, bounded traversal:** `BuildCanonicalPath` bounds depth (`64`) and rejects parent cycles (`InvalidArgument`). `FindDescendantByName` runs iterative BFS with a visited set and configurable node budget (`maxVisitedNodes`, capped at `4096`). `FindChildByRelativePath` rejects `..` traversal segments.
- **Atomic 6DOF pose validation:** `WriteWorldPose` and `WriteLocalPose` validate all position floats (`isfinite`) and quaternion unit length (`|norm^2 - 1| <= 0.004`) plus presence of both setters before mutating either component.

## Verification
Run [Test-Il2CppTransformHierarchy.ps1](../../scripts/Test-Il2CppTransformHierarchy.ps1) (`/W4 /WX`): executes [Il2CppTransformHierarchyContract.cpp](../../tests/native/Il2CppTransformHierarchyContract.cpp) against both Unity 2021 direct and Unity 6000 marshalled mock DLLs ([MockIl2CppHierarchyDll.cpp](../../tests/native/MockIl2CppHierarchyDll.cpp)), verifying canonical pathing, relative/BFS lookup, world/local pose I/O, atomic invalid-quaternion refusal, parent-cycle detection, destroyed/wrong-type rejection, and `PAGE_NOACCESS` SEH fault handling.
