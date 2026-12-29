# How UGEVR runs a session

[User guide](user-guide.md) · [Developer guide](README.md) · [Verification limits](software-status.md)

![A session moves from the controller to a Unity backend, then through a graphics adapter to a VR runtime.](images/architecture.svg)

The controller owns the launch and cleanup. The game process owns camera changes and rendering. The graphics and VR adapters own the transfer and submission of each pair. The diagram shows responsibilities. A particular game may qualify for only one route.

## Before the first frame

1. **Inspect the build.** The desktop app and console use the [controller protocol](../controller/UGEVR.Controller/Protocol.cs). [Inspection](installed-player-inspection.md) identifies the executable, engine backend and installed loader. The controller rechecks the reviewed inputs at launch.
2. **Start the session.** The controller records the selected process and [deployment receipt](session-deployment.md). A profile supplies preferences. The selected adapter determines which operations are available.
3. **Resolve Mono settings once.** [Injector bindings](../src/Injector.PerformancePreset.cs) feed one [performance preset](../src/UnifiedPerformancePreset.cs) into [ResolvedSession](../src/ResolvedSession.cs). Restart-only settings stay fixed. A replacement performance owner can read the live dynamic resolution controls without rebinding the entire profile.
4. **Check ownership at use time.** Unity can replace the active render pipeline. A changed asset invalidates the existing hook selection. When the Steam Frame HDRP renderer owns stereo, the normal SRP coordinator leaves the layout and culling to it.

## One stereo pair

| Stage | Owner and invariant |
| --- | --- |
| Acquire | The runtime adapter obtains poses and eye targets. The [frame executor](../src/StereoFrameExecutor.cs) checks that the pair still owns its targets before rendering. |
| Prepare | [OpenVR](../src/Injector.OpenVREyes.cs) can borrow the selected camera. [OpenXR](../src/OpenXRPredictedCamera.cs) prepares predicted views. [SRP camera passes](../src/SrpCameraPass.cs) share private-eye setup and cleanup while HDRP retains independent temporal history per eye. |
| Draw | The [coordinator](../src/SrpCoordinatorRuntimeHost.cs) scopes rendering features to the pair. [Stereo reuse](../src/SrpStereoReuse.cs) admits a shared cull or shadow handoff only while the hooks and camera state remain valid. |
| Restore | Eye scopes release borrowed state even on failure. An executor copied from a retired pair cannot acquire the next pair's renderer hooks. |
| Submit and retire | [OpenVR](native-frame-contract.md) and [OpenXR](openxr-frame.md) have distinct submission contracts. [D3D12](d3d12-transfer.md) requires GPU synchronization before a resource can be reused. |

The [native IL2CPP coordinator](../src/Il2CppStereoCoordinator.cpp) works through supported engine calls. Its [runtime host](../src/Il2CppStereoRuntimeHost.cpp) manages pooled targets and GPU leases. It cannot assume that managed Mono hooks are available. The [desktop IL2CPP route](installed-player-inspection.md#experimental-native-il2cpp-sessions) uses the player's default graphics API (D3D11 or D3D12).

## Reading a fallback

Three observations answer different questions. Take counters from the same session and checkpoint.

| Evidence | What it tells you |
| --- | --- |
| `SRP_STEREO_REUSE_INSTALLED` | Which hooks were available at startup. |
| `singleContextPairs` and `singleContextFallbacks` | Whether both eyes completed inside one render context. |
| `cullHits`, `leftCullFallback`, `rightCullFallback` | Whether the second eye could reuse visibility. A completed pair can still require two culls. |

For example, `OcclusionCullingActive` means one eye's visibility could omit geometry visible to the other. The runtime can keep rendering both eyes separately within the same context. See [stereo rendering](srp-stereo-rendering.md) for eligibility and tradeoffs.

## Where to test a change

- Put shared policy and lifetime assertions in [ManagedBoundary](../tests/ManagedBoundary). Use the [pair fixture](../tests/ManagedBoundary/SrpPairFixture.cs) for standard views, host bindings and failure cases. The [allocation helper](../tests/ManagedBoundary/NoAllocations.cs) measures the warmed loop.
- Keep separate tests where interfaces actually differ. URP camera arrays and HDRP camera lists need different callback simulations. They share the same completion, cull count and allocation checks in [the single-context suite](../tests/ManagedBoundary/SrpSingleContextStereoChecks.cs).
- Keep the [standalone OpenXR recovery contract](../scripts/Test-OpenXRInjectorRecovery.ps1) and [native contracts](../tests/native) independent. They catch compiler, ABI and lifetime failures that a managed fixture cannot observe.
- Use [desktop acceptance checks](../tests/check_v1_desktop.py) for both platform modes, session authorization, inspection and profile changes. See [Contributing](../CONTRIBUTING.md) for prerequisites and commands.
