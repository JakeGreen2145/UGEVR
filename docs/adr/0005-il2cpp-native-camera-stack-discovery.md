# ADR 0005: Native IL2CPP Multi-Camera Stack Discovery & VR World-Camera Selection

## Status
Accepted

## Context
Relying solely on `Camera.main` breaks in stripped Unity IL2CPP titles whenever the primary gameplay camera is not tagged `"MainCamera"`, when `Camera.main` points to a render-to-texture/UI camera, or when a game uses a multi-camera stack (world base camera + first-person viewmodel overlay + orthographic HUD + offscreen minimap/reflection cameras). Calling managed `Camera.allCameras` allocates a managed `Camera[]` per frame and fails when the managed wrapper is stripped.

## Decision
Add [Il2CppCameraDiscovery.h](../../src/Il2CppCameraDiscovery.h) and [Il2CppCameraDiscovery.cpp](../../src/Il2CppCameraDiscovery.cpp) composing `Il2CppRuntimeApi` (ADR 0004) with `il2cpp_resolve_icall` (ADR 0001):

- **Zero-steady-state-allocation stack enumeration:** Resolves `UnityEngine.Camera::GetAllCamerasCount` and `UnityEngine.Camera::GetAllCamerasImpl`, retaining a reusable `Camera[]` via `ScopedIl2CppGcHandle` (`il2cpp_array_new` / `il2cpp_array_length`) capped at 256 cameras. Falls back cleanly to `Camera::get_main` when multi-camera icalls are stripped.
- **Unity 2018–2023 & Unity 6000 ABI support:** Auto-detects direct (`get_depth`) vs marshalled (`get_depth_Injected`) icalls. Every enumerated `Il2CppObject*` is validated through SEH-guarded `TryReadCachedNativePtr` AND `IsSubclassOf(UnityEngine.Camera)` before invoking any icall; Unity 6000 `_Injected` icalls receive `m_CachedPtr` directly without managed marshalling wrappers.
- **Deterministic VR camera role classification:** Classifies active cameras into `WorldPrimary`, `WorldSecondary`, `ViewmodelOverlay`, `OffscreenRenderTarget`, `OrthographicUi`, and `Inactive` using explicit clear flags, clip ranges, culling mask, `targetTexture`, `orthographic`, `Camera.main` boost, and name heuristics.

## Verification
Run [Test-Il2CppCameraDiscovery.ps1](../../scripts/Test-Il2CppCameraDiscovery.ps1) (`/W4 /WX`): exercises Unity 2021 direct, Unity 6000 marshalled, and stripped `Camera.main`-only mock DLLs ([MockIl2CppCameraStackDll.cpp](../../tests/native/MockIl2CppCameraStackDll.cpp), [Il2CppCameraDiscoveryContract.cpp](../../tests/native/Il2CppCameraDiscoveryContract.cpp)), verifying untagged primary selection, misconfigured `Camera.main` rejection, `PAGE_NOACCESS` + non-`Camera` slot skipping, steady-state zero reallocation, and zero leaked GC handles.
