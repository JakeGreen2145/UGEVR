# ADR-0001: Direct `il2cpp_resolve_icall` Engine Bridge for Stripped IL2CPP Builds

- **Status:** Accepted
- **Date:** 2026-12-21
- **Context:** Generic VR core & IL2CPP engine adapters

## Context

Unity IL2CPP players compiled with Managed Code Stripping frequently strip unused C# wrapper methods on `UnityEngine.Camera`, `UnityEngine.Transform`, `UnityEngine.RenderTexture`, `UnityEngine.Component`, and `UnityEngine.Behaviour` from `GameAssembly.dll` and `global-metadata.dat`. When managed wrappers are stripped, reflection, Harmony/interop delegates, or unhollowed proxy calls fail with `MissingMethodException` or `ExecutionEngineException` even though the underlying native C++ engine implementation is still present in `UnityPlayer.dll`.

At player startup, `UnityPlayer.dll` registers its native internal calls (`icall`s) into IL2CPP's runtime lookup table regardless of managed stripping. `GameAssembly.dll` exports `il2cpp_resolve_icall(const char* name)`, which returns the native function pointer for any registered internal call.

However, calling raw untyped `void*` pointers from `il2cpp_resolve_icall` carries severe ABI hazards across Unity versions:

1. **Unity 2018.1+ `*_Injected` struct ABI:** Struct getters and setters (`Vector3`, `Quaternion`, `Matrix4x4`, `Rect`) changed from by-value returns/arguments to out-pointer and `const T*` `*_Injected` signatures.
2. **Unity 6000.x (`Unity 6`) `MarshalledUnityObject` ABI shift:** `UnityEngine.Object`-based internal calls changed from accepting `Il2CppObject*` directly to accepting marshalled native `IntPtr` (`m_CachedPtr`) handles via `*_Injected` entry points. Calling a Unity 6000 `*_Injected` icall with an `Il2CppObject*` (or vice versa) causes immediate memory corruption.
3. **Thread affinity and object lifetime:** Calling Unity internal calls off the Unity main thread or against destroyed objects (`m_CachedPtr == nullptr`) causes undefined behavior inside `UnityPlayer.dll`.

## Decision

Introduce a version-gated native bridge (`src/Il2CppIcallBridge.h`, `src/Il2CppIcallBridge.cpp`) and managed adapter facade (`adapters/Il2Cpp/Il2CppIcallBridge.cs`) with the following invariants:

1. **Strict Unity version parsing and ABI tier classification:**
   - Parse the running player's Unity version (via `UnityEngine.Application::get_unityVersion` or explicit caller-supplied version string).
   - Map `2018.2` through `2023.x` to `Il2CppAbiUnity2018To2023` (`Il2CppObject*` self, `*_Injected` struct signatures).
   - Map `6000.0+` to `Il2CppAbiUnity6000Marshalled` (marshalled native handle self, `*_Injected` object and struct signatures), requiring explicit `unmarshall_unity_object` / `marshal_unity_object` callbacks rather than guessing `m_CachedPtr` offsets.
   - Refuse unsupported or malformed versions (`Il2CppUnsupportedUnityVersion`) rather than invoking unverified function pointer signatures.
2. **Explicit per-symbol provenance and fallback chain:**
   - Resolve primary icall, then version-appropriate alternate icall (e.g. `RenderTexture::get_width` vs `Texture::GetDataWidth`), then caller-registered fallback, or report `Il2CppSymbolUnavailable`.
   - Record resolution source per symbol and compute a capability bitmask (`CameraPose`, `CameraLocalPose`, `CameraMatrices`, `CameraRender`, `CameraDiscovery`, `RenderTexture`).
3. **Runtime safety rails:**
   - Capture the Unity main thread ID at bind time and reject off-thread calls (`Il2CppWrongThread`).
   - Validate all pointer arguments and numeric values (finite floats, unit-norm quaternions, positive finite FOV `(0, 180)`, non-null `m_CachedPtr` for marshalled Unity 6 objects).
   - Retain zero Unity object pointers inside the bridge and support irreversible `Drain()` teardown.
4. **Offline verifiability:**
   - Support both live `GameAssembly.dll` binding (`BindFromModule`) and injectable export tables (`BindWithExports`) so full contract tests run offline against a mock `FakeGameAssembly.dll` without launching Unity or touching Steam installations.

## Consequences

- **Positive:** Stereo rendering and camera/transform/render-texture operations survive managed code stripping across Unity 2018.2–6000.x compatibility cells without brittle per-game reflection hacks.
- **Positive:** Version and ABI mismatches fail closed with structured diagnostics before any native function pointer is invoked.
- **Trade-off:** Unity 6000.x direct icall invocation requires the host adapter to supply verified `m_CachedPtr` marshalling callbacks; if unavailable, the bridge falls back cleanly to managed fallbacks or refuses with `Il2CppSymbolUnavailable`.
