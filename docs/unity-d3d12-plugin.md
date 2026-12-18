# Opt-in Unity D3D12 native plugin for #44

Run the standalone x64 check with Visual Studio C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-UnityD3D12Adapter.ps1 -PluginPath .\UgevrUnityD3D12.dll
```

Omit `-PluginPath` for temporary builds only. The destination must be a new file in an existing directory. The script downloads and verifies the three [pinned Unity headers](unity-d3d12-adapter.md) once per run and copies the DLL out only after both contract executables pass. The shared build, injector and bridge do not install or load it. Review the header licensing notes before packaging.

## Native host contract

Use [UnityD3D12Plugin.h](../src/UnityD3D12Plugin.h) with the same MSVC x64 ABI. The functions have C linkage and return native structures by value. No managed binding is supplied.

1. Serialize UnityPluginLoad and UnityPluginUnload. Keep the Unity registry and core graphics interface valid through unregistration. Load reserves one event ID, registers a device callback and handles late initialization. Each Initialize or AfterReset gets a new generation. Shutdown and BeforeReset invalidate bindings and drop any staged texture references. A zero generation means no submissions are permitted. The generation and token counters belong to this module instance.
2. Read UgevrD3D12Status. Supply its nonzero generation and a live Stereo to UgevrD3D12Copy. Keep the textures valid during the call. The plugin snapshots the descriptor and takes COM references. A null callback means refusal. The status result describes the last binding or delivered operation, so check the returned request independently. Serialize producers and associate each frame with its original generation.
3. Schedule the returned callback, eventId and token together exactly once via IssuePluginEventAndData. The token is an opaque integer carried in a pointer-sized field. Never dereference or free it. Only a matching event consumes the ticket. One outstanding ticket is allowed, including across reset. A canceled generation's callback can retire its ticket without accessing Unity. If delivery is impossible, use UgevrD3D12Cancel with that exact token only after proving the event was never issued or its command stream was discarded.
4. After delivery, Queued requires a fresh UgevrD3D12Poll ticket delivered the same way. Repeat on Pending with a bounded host deadline. Complete covers only the copy fence. A lost binding or signal failure requires recovery. Treat retirement as cleanup only. The plugin blocks new copies while work remains in flight or requires retirement.
5. Call UgevrD3D12Drain(false) to collect retired work after reset. For shutdown, stop producers, drain Unity's command stream and call UgevrD3D12Drain(true) before unloading. This seals requests and retires live work. Retry within a host deadline. False means keep the DLL loaded. The call never waits for a fence. Even after true, join any callbacks before unloading and guarantee that unregistration quiesces device notifications. A status flag cannot prove that Unity has returned from a callback.

The void UnityPluginUnload hook cannot prevent a host from dropping its loader reference. It unregisters, discards borrowed registry pointers and disables callbacks. Clean unload releases the plugin's extra loader reference. If a ticket or unretired copy remains, the plugin deliberately keeps that reference for process lifetime and refuses reload. Without further safe collection, retired GPU resources can also remain until process exit. This fallback is a contract violation, never a successful shutdown. Never reuse pointers or tokens after unload.

## Queue and state limits

The host must prove safe thread and exclusive queue access for initialization, device transitions, render events and teardown. Collection can retry a failed signal on the **old** queue, so it also requires exclusive access to every retired queue. If that cannot be established, stop and retain the module. No worker thread collects resources.

Follow the [adapter](unity-d3d12-adapter.md) and [transfer](d3d12-transfer.md) contracts. Declare the actual uniform states of all participating textures. Zero means COMMON and cannot stand for unknown. A COM reference cannot pin a placed heap or prevent Unity from reusing or transitioning its contents. Prove eye-write ordering, synchronize other queues, maintain residency, prevent aliasing or reuse and keep Unity's own state tracking coherent. Invalidate on resize or replacement and never relabel stale textures. The DLL cannot infer these facts or authenticate the rendering thread. Do not enable this path in a player without controlled validation.

## Isolated evidence

MSVC 14.29.30133, Windows SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX, CPU WARP 10.0.26100.10248. The plugin executable loads the DLL dynamically and resolves all seven exports. A scripted registry exercises missing reservation support, invalid IDs, registration, reset, queue replacement, shutdown and unregistration. The checks cover stale and duplicate callbacks, rejected states, unchanged sentinel bytes, asymmetric stereo readback, pending and completed polls, gated retirement, clean unload and a forced unload with a pending poll and blocked copy.

No Unity player, hardware GPU, game, VR runtime or headset was used. The test invokes callbacks directly. Live Unity scheduling, barrier validation, real device removal, signal failure, runtime submission and compatibility cells remain unverified.
