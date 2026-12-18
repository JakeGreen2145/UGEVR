# OpenVR D3D12 submission for #44

Run the isolated x64 check from the repository root with Visual Studio C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenVRD3D12Submission.ps1
```

## Frame owner contract

Keep one serialized `ugevr::d3d12::OpenVRSubmission` per generation and a longer-lived `OpenVRLease` for its single submission slot. Supply the actual single-node device and direct queue. The existing frame owner retains responsibility for runtime selection, adapter matching, pose waits, current generation, texture revision, presentation and shutdown. This adapter never initializes or looks up OpenVR. It makes no handoff call before Present.

1. After ordering both rendered eyes on the bound queue, call `Queue` with that queue and the waited generation, frame number and texture revision. All three must be nonzero. Frame numbers must increase within the generation, including across revision changes. Use two distinct single-slice destinations in COPY_SOURCE state. This is the adapter's explicit handoff convention pending runtime validation. The [transfer contract](d3d12-transfer.md) governs device identity, source states, formats, heap lifetime and barriers.
2. On `Queued`, keep the targets exclusive. Call `Submit` with the owner's **current** identity and borrowed `vr::IVRCompositor*`. A pending copy, missing runtime or mismatched identity produces no eye calls. Bound polling to the owner's frame budget. If superseded, call `Discard` with the original queued identity until complete or tear down the generation. A discarded frame stays consumed. Signal failure or device loss stops this adapter permanently.
3. Only confirmed completion enables submission. Each eye gets its copied resource and the bound queue in `D3D12TextureData_t` with single-node mask zero. The adapter uses automatic color space, vertically flipped full bounds and default flags. It consumes the frame before calling left then right, preserving both errors even when left fails. Only two successes yield `Submitted`. Never retry a rejected pair. The owner must recheck current identity after foreign calls before crediting the frame.
4. Both submitted and rejected pairs keep both targets and the queue in the caller's lease. The owner must keep the lease and backing heaps alive across adapter destruction. Call `Retire` with the submitted identity **only after independent confirmation that runtime and GPU use have ended**. It checks identity and guards against retirement during submission. It cannot detect compositor release. Neither copy completion nor a successful Submit proves safe reuse. Without that evidence, keep the slot held and stop. Never destroy the adapter during a call.
5. For teardown before submission, use `Transfer::Collect()` as described in the transfer contract. It handles abandoned copies only. Do not unload with outstanding calls, copies or leases.

## Evidence boundary

The scripted compositor checks descriptor fields and reads asymmetric red and green RGBA8 patterns from the actual submitted resources on CPU WARP. Blue sentinels verify refused copies left both destinations untouched. The check covers queue and binding refusals, gated completion, stale identities, discard, duplicate and reentrant calls, each partial failure, lease retention and gated teardown. The executable has a 30-second timeout.

No live compositor, Unity, game, hardware GPU or headset was exercised. Separate-device mismatch, device removal, signal failure, runtime state and format compatibility, and a real compositor retirement mechanism remain unverified. The main bridge and build are unchanged. No compatibility cell changes status.
