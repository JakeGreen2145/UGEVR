#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

#include "../../src/D3D12FoveatedVrsAbi.h"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

template <typename Fn>
Fn RequireExport(HMODULE mod, const char* name) {
    FARPROC proc = GetProcAddress(mod, name);
    if (!proc) {
        std::fprintf(stderr, "FAIL: missing export %s\n", name);
        std::exit(1);
    }
    return reinterpret_cast<Fn>(proc);
}

void WaitQueueIdle12(ID3D12CommandQueue* queue, ID3D12Fence* fence, uint64_t target) {
    HANDLE evt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    Check(evt != nullptr, "CreateEventW");
    Check(SUCCEEDED(queue->Signal(fence, target)), "Queue->Signal");
    DWORD waitResult = WAIT_OBJECT_0;
    if (fence->GetCompletedValue() < target) {
        Check(SUCCEEDED(fence->SetEventOnCompletion(target, evt)), "SetEventOnCompletion");
        waitResult = WaitForSingleObject(evt, 5000);
    }
    CloseHandle(evt);
    Check(waitResult == WAIT_OBJECT_0, "WaitForSingleObject returned WAIT_OBJECT_0");
    const uint64_t completed = fence->GetCompletedValue();
    Check(completed != UINT64_MAX && completed >= target, "Fence completed value reached target");
}

} // namespace

int main() {
    HMODULE dll = LoadLibraryW(L"UgevrD3D12VrsAbiTest.dll");
    Check(dll != nullptr, "LoadLibraryW(UgevrD3D12VrsAbiTest.dll)");

    using GetAbiVersionFn = uint32_t(__cdecl*)();
    using InitFn = int32_t(__cdecl*)(void*, const UgevrVrsInitConfigAbi*);
    using PrepareEyeFn = int32_t(__cdecl*)(void*, const UgevrVrsPrepareEyeAbi*);
    using BindEyeFn = int32_t(__cdecl*)(void*, uint32_t, uint32_t, uint64_t);
    using NotifyFenceFn = int32_t(__cdecl*)(uint64_t, uint64_t*);
    using DiscardUploadFn = int32_t(__cdecl*)(uint32_t);
    using InvalidateEyeFn = int32_t(__cdecl*)(uint32_t);
    using ShutdownFn = int32_t(__cdecl*)(uint64_t);
    using ReadDiagFn = int32_t(__cdecl*)(UgevrVrsDiagnosticsAbi*);

    auto pGetVersion = RequireExport<GetAbiVersionFn>(dll, "UgevrVrs_GetAbiVersion");
    auto pInit = RequireExport<InitFn>(dll, "UgevrVrs_Initialize");
    auto pPrepare = RequireExport<PrepareEyeFn>(dll, "UgevrVrs_PrepareEye");
    auto pBind = RequireExport<BindEyeFn>(dll, "UgevrVrs_BindEye");
    auto pNotify = RequireExport<NotifyFenceFn>(dll, "UgevrVrs_NotifyCompletedFence");
    auto pDiscard = RequireExport<DiscardUploadFn>(dll, "UgevrVrs_DiscardPendingEyeUpload");
    auto pInvalidate = RequireExport<InvalidateEyeFn>(dll, "UgevrVrs_InvalidateEye");
    auto pShutdown = RequireExport<ShutdownFn>(dll, "UgevrVrs_Shutdown");
    auto pReadDiag = RequireExport<ReadDiagFn>(dll, "UgevrVrs_ReadDiagnostics");

    Check(pGetVersion() == UGEVR_VRS_ABI_VERSION, "GetAbiVersion == 1");

    // 1. ABI mismatch and struct-size gating.
    UgevrVrsInitConfigAbi badCfg{};
    badCfg.structSize = 8u;
    badCfg.abiVersion = UGEVR_VRS_ABI_VERSION;
    Check(pInit(nullptr, &badCfg) == UGEVR_VRS_STRUCT_SIZE_MISMATCH, "Init rejects bad structSize");

    badCfg.structSize = sizeof(badCfg);
    badCfg.abiVersion = 99u;
    Check(pInit(nullptr, &badCfg) == UGEVR_VRS_UNSUPPORTED_VERSION, "Init rejects bad abiVersion");

    UgevrVrsDiagnosticsAbi diag{};
    diag.structSize = 4u;
    diag.abiVersion = UGEVR_VRS_ABI_VERSION;
    Check(pReadDiag(&diag) == UGEVR_VRS_STRUCT_SIZE_MISMATCH, "ReadDiagnostics rejects bad structSize");
    diag.structSize = sizeof(diag);
    diag.abiVersion = 99u;
    Check(pReadDiag(&diag) == UGEVR_VRS_UNSUPPORTED_VERSION, "ReadDiagnostics rejects bad abiVersion");

    // 2. Real D3D12 WARP device + debug layer.
    ComPtr<ID3D12Debug> debug;
    if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)))) {
        debug->EnableDebugLayer();
    }
    ComPtr<IDXGIFactory4> factory;
    Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter> warp;
    Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))), "EnumWarpAdapter");
    ComPtr<ID3D12Device> dev;
    Check(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev))),
          "D3D12CreateDevice WARP");
    ComPtr<ID3D12InfoQueue> infoQueue;
    if (SUCCEEDED(dev.As(&infoQueue))) {
        infoQueue->ClearStoredMessages();
    }

    D3D12_FEATURE_DATA_D3D12_OPTIONS6 opts6{};
    const bool warpSupportsTier2 =
        SUCCEEDED(dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS6, &opts6, sizeof(opts6))) &&
        opts6.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER_2 &&
        opts6.ShadingRateImageTileSize >= 4u;

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> queue;
    Check(SUCCEEDED(dev->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue))), "CreateCommandQueue");

    ComPtr<ID3D12Fence> fence;
    Check(SUCCEEDED(dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "CreateFence");

    ComPtr<ID3D12CommandAllocator> alloc;
    Check(SUCCEEDED(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))),
          "CreateCommandAllocator");
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))),
          "CreateCommandList");
    ComPtr<ID3D12GraphicsCommandList5> cmd5;
    Check(SUCCEEDED(cmd.As(&cmd5)), "QueryInterface ID3D12GraphicsCommandList5");

    // 2b. Without capabilities override, non-Tier-2 WARP fails closed (active == 0, PrepareEye == NOT_ACTIVE).
    if (!warpSupportsTier2) {
        UgevrVrsInitConfigAbi nativeCfg{};
        nativeCfg.structSize = sizeof(nativeCfg);
        nativeCfg.abiVersion = UGEVR_VRS_ABI_VERSION;
        nativeCfg.preset = 2u;
        Check(pInit(dev.Get(), &nativeCfg) == UGEVR_VRS_OK, "Init with native caps succeeds (inactive on non-Tier-2)");
        diag.abiVersion = UGEVR_VRS_ABI_VERSION;
        Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.active == 0u && diag.tier2Supported == 0u,
              "Non-Tier-2 device fails closed with active == 0");
        Check(pShutdown(0u) == UGEVR_VRS_OK, "Shutdown inactive native-caps bridge OK");
    }

    // 3. Initialize with Balanced preset + ETFR enabled (using native WARP caps if Tier-2, else simulated override).
    UgevrVrsInitConfigAbi cfg{};
    cfg.structSize = sizeof(cfg);
    cfg.abiVersion = UGEVR_VRS_ABI_VERSION;
    cfg.preset = 2u; // Balanced
    cfg.eyeGazeExtensionAdvertised = 1u;
    cfg.eyeGazeSystemSupported = 1u;
    cfg.eyeGazeActive = 1u;
    if (!warpSupportsTier2) {
        cfg.useCapabilitiesOverride = 1u;
        cfg.overrideTier2Supported = 1u;
        cfg.overrideAdditionalRatesSupported = 1u;
        cfg.overrideTileSize = 16u;
    }

    Check(pInit(nullptr, &cfg) == UGEVR_VRS_INVALID_ARGUMENT, "Init rejects null device when preset != Off");
    Check(pInit(dev.Get(), &cfg) == UGEVR_VRS_OK, "Init succeeds on WARP device");

    diag.abiVersion = UGEVR_VRS_ABI_VERSION;
    Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.active == 1u && diag.eyeGazeActive == 1u,
          "ReadDiagnostics reports active ETFR-capable VRS bridge");

    // 4. Prepare eye 0 (ETFR) and eye 1 (asymmetric FFR fallback when gazeValid == 0).
    UgevrVrsPrepareEyeAbi prep0{};
    prep0.structSize = sizeof(prep0);
    prep0.abiVersion = UGEVR_VRS_ABI_VERSION;
    prep0.eyeIndex = 0u;
    prep0.renderWidth = 256u;
    prep0.renderHeight = 256u;
    prep0.gazeValid = 1u;
    prep0.fovAngleLeft = -0.8f;
    prep0.fovAngleRight = 0.7f;
    prep0.fovAngleUp = 0.75f;
    prep0.fovAngleDown = -0.75f;
    prep0.gazeOriX = 0.0f;
    prep0.gazeOriY = 0.05f;
    prep0.gazeOriZ = 0.0f;
    prep0.gazeOriW = 0.998749f;
    prep0.uploadCompletionFenceValue = 10u;

    UgevrVrsPrepareEyeAbi badEye = prep0;
    badEye.eyeIndex = 2u;
    Check(pPrepare(cmd.Get(), &badEye) == UGEVR_VRS_INVALID_ARGUMENT, "PrepareEye rejects eyeIndex >= 2");

    Check(pPrepare(cmd.Get(), &prep0) == UGEVR_VRS_OK, "PrepareEye 0 (ETFR) succeeds");

    UgevrVrsPrepareEyeAbi prep1 = prep0;
    prep1.eyeIndex = 1u;
    prep1.gazeValid = 0u; // FFR fallback
    prep1.uploadCompletionFenceValue = 10u;
    Check(pPrepare(cmd.Get(), &prep1) == UGEVR_VRS_OK, "PrepareEye 1 (FFR fallback) succeeds");

    Check(pReadDiag(&diag) == UGEVR_VRS_OK &&
          diag.eyePrepared[0] == 1u && diag.eyeUsedEtfr[0] == 1u &&
          diag.eyePrepared[1] == 1u && diag.eyeUsedEtfr[1] == 0u &&
          diag.inFlightResources > 0u,
          "Diagnostics reflect ETFR eye 0, FFR eye 1, and in-flight upload resources");

    // BindEye input validation + fail-closed checks (always exercised even when WARP lacks native Tier-2).
    Check(pBind(nullptr, 0u, 2u, 15u) == UGEVR_VRS_INVALID_ARGUMENT, "BindEye rejects null cmdList5");
    Check(pBind(cmd5.Get(), 2u, 2u, 15u) == UGEVR_VRS_INVALID_ARGUMENT, "BindEye rejects eyeIndex >= 2");
    Check(pBind(cmd5.Get(), 0u, 99u, 15u) == UGEVR_VRS_INVALID_ARGUMENT, "BindEye rejects invalid passKind");
    Check(pBind(cmd5.Get(), 0u, 2u, 0u) == UGEVR_VRS_FAILED, "BindEye SceneOpaque rejects drawCompletionFenceValue == 0");

    // Bind eye 0 on SceneOpaque (passKind=2) and reset to 1x1 on UiOverlay (passKind=5) when WARP natively supports Tier-2.
    if (warpSupportsTier2) {
        Check(pBind(cmd5.Get(), 0u, 2u, 15u) == UGEVR_VRS_OK, "BindEye 0 SceneOpaque succeeds on WARP Tier-2");
        Check(pBind(cmd5.Get(), 0u, 5u, 0u) == UGEVR_VRS_OK, "BindEye 0 UiOverlay 1x1 reset succeeds");
    }

    // Execute upload command list on WARP queue and wait for fence 15.
    Check(SUCCEEDED(cmd->Close()), "Close cmd");
    ID3D12CommandList* lists[] = {cmd.Get()};
    queue->ExecuteCommandLists(1, lists);
    WaitQueueIdle12(queue.Get(), fence.Get(), 15u);

    // Device-removed sentinel (UINT64_MAX) MUST be rejected and NEVER retire pending work!
    uint64_t remaining = 0u;
    Check(pNotify(UINT64_MAX, &remaining) == UGEVR_VRS_INVALID_ARGUMENT && remaining > 0u,
          "NotifyCompletedFence(UINT64_MAX) rejects device-removed sentinel without retiring work");
    Check(pShutdown(UINT64_MAX) == UGEVR_VRS_INVALID_ARGUMENT,
          "Shutdown(UINT64_MAX) rejects device-removed sentinel without destroying bridge");
    Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.active == 1u && diag.inFlightResources > 0u,
          "Bridge remains active with in-flight work intact after UINT64_MAX refusal");

    // Shutdown with incomplete fence (5 < 10) MUST refuse while resources remain in-flight!
    Check(pShutdown(5u) == UGEVR_VRS_IN_FLIGHT_WORK, "Shutdown refuses while fence 10/15 is unretired");

    // Notify fence 15 completed -> all in-flight resources retire!
    remaining = 999u;
    Check(pNotify(15u, &remaining) == UGEVR_VRS_OK && remaining == 0u,
          "NotifyCompletedFence(15) retires all in-flight resources");

    // 5. Discarded-upload retry regression: prepare eye 0 on a command list that is reset without submission,
    //    call DiscardPendingEyeUpload(0), then prepare again cleanly and submit with zero D3D12 debug errors!
    Check(SUCCEEDED(alloc->Reset()), "Reset alloc");
    Check(SUCCEEDED(cmd->Reset(alloc.Get(), nullptr)), "Reset cmd for discarded upload");

    prep0.renderWidth = 320u;
    prep0.renderHeight = 240u;
    prep0.uploadCompletionFenceValue = 20u;
    Check(pPrepare(cmd.Get(), &prep0) == UGEVR_VRS_OK, "PrepareEye 0 on soon-to-be-discarded cmdList");

    // Discard command list without submitting!
    Check(SUCCEEDED(cmd->Close()), "Close discarded cmd");
    Check(SUCCEEDED(alloc->Reset()), "Reset alloc after discard");
    Check(SUCCEEDED(cmd->Reset(alloc.Get(), nullptr)), "Reset cmd for retry upload");

    Check(pDiscard(0u) == UGEVR_VRS_OK, "DiscardPendingEyeUpload(0) succeeds");
    Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.eyePrepared[0] == 0u,
          "DiscardPendingEyeUpload clears eye 0 prepared state");

    // Retire the discarded fence slot and re-prepare cleanly on fresh COPY_DEST resource.
    Check(pNotify(20u, &remaining) == UGEVR_VRS_OK, "Notify discarded fence slot");
    prep0.uploadCompletionFenceValue = 25u;
    Check(pPrepare(cmd.Get(), &prep0) == UGEVR_VRS_OK, "Retry PrepareEye 0 succeeds cleanly after discard");

    Check(SUCCEEDED(cmd->Close()), "Close retry cmd");
    queue->ExecuteCommandLists(1, lists);
    WaitQueueIdle12(queue.Get(), fence.Get(), 25u);

    // InvalidateEye clears prepared state cleanly.
    Check(pInvalidate(1u) == UGEVR_VRS_OK, "InvalidateEye(1) succeeds");
    Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.eyePrepared[1] == 0u, "InvalidateEye(1) cleared eye 1");

    // Clean shutdown after fence 25 retires all resources.
    Check(pShutdown(25u) == UGEVR_VRS_OK, "Shutdown(25) succeeds after GPU completion");
    Check(pReadDiag(&diag) == UGEVR_VRS_OK && diag.active == 0u && diag.inFlightResources == 0u,
          "Post-shutdown diagnostics report inactive and zero in-flight");

    // 6. FreeLibrary() unload-while-in-flight regression:
    //    Record a fresh PrepareEye upload (fence 30), confirm Shutdown(0) refuses with
    //    UGEVR_VRS_IN_FLIGHT_WORK, unload the DLL BEFORE submitting the command list,
    //    then execute the command list on WARP and wait for fence 30 with ZERO D3D12 errors!
    Check(pInit(dev.Get(), &cfg) == UGEVR_VRS_OK, "Re-init for unload-while-in-flight test");
    Check(SUCCEEDED(alloc->Reset()), "Reset alloc for unload test");
    Check(SUCCEEDED(cmd->Reset(alloc.Get(), nullptr)), "Reset cmd for unload test");
    prep0.uploadCompletionFenceValue = 30u;
    Check(pPrepare(cmd.Get(), &prep0) == UGEVR_VRS_OK, "PrepareEye 0 for unload-while-in-flight test");
    Check(SUCCEEDED(cmd->Close()), "Close cmd for unload test");
    Check(pShutdown(0u) == UGEVR_VRS_IN_FLIGHT_WORK, "Shutdown(0) refuses while fence 30 is unsubmitted");

    // Unload DLL while GPU copy is still pending! Zero static destructors must preserve GPU custody.
    Check(FreeLibrary(dll) != 0, "FreeLibrary while SRI is in flight");
    dll = nullptr;

    queue->ExecuteCommandLists(1, lists);
    WaitQueueIdle12(queue.Get(), fence.Get(), 30u);

    if (infoQueue) {
        const UINT64 count = infoQueue->GetNumStoredMessagesAllowedByRetrievalFilter();
        for (UINT64 i = 0; i < count; ++i) {
            SIZE_T len = 0;
            infoQueue->GetMessage(i, nullptr, &len);
            if (len > 0) {
                std::vector<uint8_t> buf(len);
                auto* msg = reinterpret_cast<D3D12_MESSAGE*>(buf.data());
                if (SUCCEEDED(infoQueue->GetMessage(i, msg, &len))) {
                    std::fprintf(stderr, "D3D12[%u]: %s\n", static_cast<unsigned>(msg->Severity), msg->pDescription);
                }
            }
        }
        Check(count == 0, "D3D12 debug layer reported zero errors");
    }
    std::printf("D3D12 debug layer: zero errors (warpSupportsTier2=%d)\n", warpSupportsTier2 ? 1 : 0);

    std::printf("D3D12FoveatedVrsAbiContract: ALL PASSED\n");
    return 0;
}
