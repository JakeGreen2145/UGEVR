# Unity D3D12 v7 queue binding for #44

This standalone native adapter has no plugin entry point or shared build registration. The standalone check compiles the production adapter and existing transfer against the official Unity types.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-UnityD3D12Adapter.ps1
```

## Controlled player boundary

The [Windows x64 registry probe](../diagnostics/UnityD3D12/README.md) observed v5 present and v6 and v7 absent in a Unity 2019.4.31f1 Mono player running Direct3D 12. This excludes the direct v7 path on that build. The probe never called the D3D12 interfaces. Engine-scheduled copies through v5 require their own state and completion evidence.

## Interface source and distribution

The runner downloads [IUnityInterface.h, IUnityGraphics.h and IUnityGraphicsD3D12.h](https://github.com/Unity-Technologies/NativeRenderingPlugin/tree/522254181faf188efa8b50c3e3bf6fce720b26e4/PluginSource/source/Unity) into a temporary directory, checks each SHA-256 before compilation and removes them afterward. Use those same headers on the compiler include path for separate builds. The [versioned declaration](https://github.com/Unity-Technologies/NativeRenderingPlugin/blob/522254181faf188efa8b50c3e3bf6fce720b26e4/PluginSource/source/Unity/IUnityGraphicsD3D12.h) supplies the GUID, calling conventions, field layout and event flags. Only an exact v7 lookup succeeds. There is no inference from player version, v6 cast or fallback queue.

The sample repository has a [root MIT license](https://github.com/Unity-Technologies/NativeRenderingPlugin/blob/522254181faf188efa8b50c3e3bf6fce720b26e4/LICENSE). All three headers explicitly name the [Unity Companion License](https://unity.com/legal/licenses/unity-companion-license). Its grant conditions use and distribution on a connection to authoring or distributing content under a valid Unity Engine License. No Unity headers or binaries are redistributed here. Confirm applicable engine rights and notice obligations before packaging any Unity material. This check establishes no redistribution clearance for an injector.

## Host contract

- Reserve a dedicated event ID with Unity and keep one serialized UnityAdapter for the owner lifetime. Supply the live IUnityInterfaces registry from the plugin host. Register and forward device events, including initialization on late load. Keep D3D12 calls on the rendering/submission thread. Stop callbacks and invalidate before registry destruction or unload.
- Initialize and AfterReset consume a strictly increasing nonzero generation even on a failed lookup. Each device event discards any prior binding. BeforeReset and Shutdown return InvalidBinding to indicate an unbound owner. A stale frame or wrong event cannot use the binding. The host must also invalidate on resize or frame resource replacement and prevent old resources from being relabeled with a new generation.
- Initialization checks the active renderer, device removal status, direct queue type and owning device. Transfer enforces a single node and retains COM references. ConfigureEvent requests queue access, command buffer flush and worker synchronization. Deliver Copy and Poll only inside that configured event. An integer event ID cannot prove the callback context or exclusive access.
- Each operation rechecks the registry, v7 table, renderer, device health and device and queue identities. A mismatch invalidates the binding until fresh initialization. SignalFailed can follow execution and is terminal for the binding. Service Transfer::Collect under safe queue access, including through teardown, and bound outstanding generations and cleanup retries. Retired signals may be retried. Never unload with outstanding work.

## Remaining ordering and submission work

The host must prove that both eye writes precede the event on this queue, fence other queues, and establish uniform actual subresource states and coherent Unity state tracking. Follow the [transfer contract](d3d12-transfer.md) for barriers, restoration, resource lifetime and formats. This path calls ExecuteCommandLists directly. It makes no Unity ExecuteCommandList state declarations and observes no Unity frame fence. Validate the event guarantees and state handoff in a controlled player before enabling it. Resolve MSAA, negotiate formats and handle resize, fullscreen and real device recovery separately.

Queued only records a successful signal request. Poll completion covers the copy fence alone. Keep frame identity, adapter matching, OpenVR queue and texture lifetime, and OpenXR acquisition, wait, write, release and end-frame ordering with the existing runtime owners. Runtime submission, consumption, failure cleanup and reuse still need independent proof.

## Evidence

Windows build 26300, CPU WARP 10.0.26100.10248, MSVC 14.29.30133, SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX. The scripted registry exercised renderer and version refusal, missing getter, copy queue refusal, event configuration, stale generations, wrong event, changed table and direct queue, loss of the device pointer, reset and shutdown. WARP readback verified unchanged sentinels after refusal, asymmetric RGBA8 stereo slices, and a changed eye after rebinding. A queue wait held work pending through reset while the check observed retained references and later collection. The existing Test-D3D12Transfer.ps1 also passed.

The registry, device events and missing device were scripted. No actual device removal, foreign-device queue, failed signal, debug-layer barrier validation, live Unity callback, game, hardware GPU, VR runtime or headset was exercised. No compatibility cell is qualified.
