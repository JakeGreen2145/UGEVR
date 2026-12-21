# ADR 0004: Direct `GameAssembly.dll` IL2CPP Runtime API & `m_CachedPtr` Liveness Resolver

## Status
Accepted

## Context
Stripped Unity IL2CPP titles routinely prune managed `System.Reflection` metadata, unused `UnityEngine.Object` wrapper overloads (`op_Equality`, `GetInstanceID`), and per-class C# helper methods. Meanwhile, UGEVR native rendering, OpenXR, and input hooks need to:

1. Safely attach and detach native threads before calling into `GameAssembly.dll` without corrupting Unity's own TLS state on threads Unity already attached.
2. Discover classes, inherited fields, and methods across Unity 2018–6000 assembly moves (e.g., `UnityEngine.dll` vs `UnityEngine.CoreModule.dll`) without relying on brittle per-game C# reflection wrappers.
3. Verify whether an `Il2CppObject*` (`Camera`, `Transform`, `RenderTexture`, `RenderPipelineAsset`) is a live `UnityEngine.Object` without invoking stripped managed wrappers or hardcoding a fixed byte offset for `m_CachedPtr`.
4. Retain `Il2CppObject*` references across GC cycles and capture managed exceptions cleanly when `il2cpp_format_exception` is present or stripped.

## Decision
Add a zero-dependency native C++17 `GameAssembly.dll` C-API resolver ([Il2CppRuntimeApi.h](../../src/Il2CppRuntimeApi.h), [Il2CppRuntimeApi.cpp](../../src/Il2CppRuntimeApi.cpp)) with a C ABI boundary and a zero-Unity-dependency managed adapter ([Il2CppRuntimeResolver.cs](../../adapters/Il2Cpp/Il2CppRuntimeResolver.cs)):

- **Capability-gated export binding:** Dynamically resolves `il2cpp_*` exports via `GetProcAddress` and exposes an explicit `Il2CppRuntimeCapabilities` bitmask. Missing optional exports (`il2cpp_class_is_subclass_of`, `il2cpp_format_exception`, `il2cpp_gchandle_new_weakref`, `il2cpp_string_*`) degrade cleanly (`il2cpp_class_get_parent` inheritance walk, exception class-name fallback, or `MissingExport`).
- **Dynamic `m_CachedPtr` liveness verification:** Resolves `UnityEngine.Object` and its `m_CachedPtr` field offset via `il2cpp_field_get_offset`, validates alignment and range (`[16, 256]`, pointer-aligned), and executes `il2cpp_object_get_class`, inheritance verification, and the `m_CachedPtr` pointer read inside a single SEH guard (`__try`/`__except` for access/page/alignment faults returning `ReadFault`). Non-`UnityEngine.Object` pointers return `NotUnityObject`; zeroed native pointers return `DestroyedObject`.
- **Ownership-safe RAII guards:** `ScopedIl2CppThread` checks `il2cpp_thread_current()` before attaching and detaches on destruction *only* when the scope performed the attachment. `ScopedIl2CppGcHandle` (and managed `Il2CppGcHandleScope`) manage strong, pinned, and weak GC handles with deterministic release.

## Verification
Offline contract verification runs via [Test-Il2CppRuntimeApi.ps1](../../scripts/Test-Il2CppRuntimeApi.ps1):
- Native C++ contract suite ([Il2CppRuntimeApiContract.cpp](../../tests/native/Il2CppRuntimeApiContract.cpp)) compiled `/W4 /WX` against both full and stripped mock `GameAssembly` DLLs ([MockIl2CppRuntimeDll.cpp](../../tests/native/MockIl2CppRuntimeDll.cpp)), verifying default (`0x10`) and custom (`0x18`) `m_CachedPtr` offsets, invalid offset (`0x08`) rejection, parent-chain fallbacks, exception formatting fallbacks, thread-attach ownership, and GC handle lifetimes.
- Managed `.NET` test suite ([Program.cs](../../tests/Il2CppRuntime/Program.cs)) verifying both pure managed mock-backend behavior and live C# -> `UgevrIl2CppRuntime.dll` -> `MockIl2CppRuntimeFull.dll` P/Invoke end-to-end interop.
