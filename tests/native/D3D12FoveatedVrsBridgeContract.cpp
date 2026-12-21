#include "../../src/D3D12FoveatedVrsBridge.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dxgi1_4.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::vrs;
using ugevr::depth::CapturePassKind;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

ULONG RefCount(IUnknown* obj) {
    obj->AddRef();
    return obj->Release();
}

struct SinkSpy {
    int setRateCalls = 0;
    int setImageCalls = 0;
    ID3D12Resource* lastImage = nullptr;
};

VrsCommandSink MakeSpySink(SinkSpy& spy) {
    VrsCommandSink s{};
    s.context = &spy;
    s.setShadingRate = [](void* ctx, D3D12_SHADING_RATE, const D3D12_SHADING_RATE_COMBINER*) {
        static_cast<SinkSpy*>(ctx)->setRateCalls++;
    };
    s.setShadingRateImage = [](void* ctx, ID3D12Resource* img) {
        auto* sp = static_cast<SinkSpy*>(ctx);
        sp->setImageCalls++;
        sp->lastImage = img;
    };
    return s;
}

bool gAdvertiseEyeGaze = false;
XrBool32 gSystemSupportsEyeGaze = XR_FALSE;

XrResult XRAPI_CALL FakeEnumExtensions(const char*, uint32_t cap, uint32_t* count, XrExtensionProperties* out) {
    *count = gAdvertiseEyeGaze ? 2u : 1u;
    if (cap) {
        out[0] = {XR_TYPE_EXTENSION_PROPERTIES};
        strcpy_s(out[0].extensionName, "XR_KHR_D3D12_enable");
        if (gAdvertiseEyeGaze && cap >= 2) {
            out[1] = {XR_TYPE_EXTENSION_PROPERTIES};
            strcpy_s(out[1].extensionName, XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME);
        }
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL FakeGetSystemProperties(XrInstance, XrSystemId, XrSystemProperties* props) {
    if (props && props->next) {
        auto* gaze = static_cast<XrSystemEyeGazeInteractionPropertiesEXT*>(props->next);
        if (gaze->type == XR_TYPE_SYSTEM_EYE_GAZE_INTERACTION_PROPERTIES_EXT) {
            gaze->supportsEyeGazeInteraction = gSystemSupportsEyeGaze;
        }
    }
    return XR_SUCCESS;
}

struct WarpD3D12 {
    ComPtr<ID3D12Device> device;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12InfoQueue> infoQueue;

    WarpD3D12() {
        ComPtr<ID3D12Debug> debug;
        if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug))) && debug) {
            debug->EnableDebugLayer();
        }
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGIAdapter> adapter;
        Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "DXGI factory");
        Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&adapter))), "WARP adapter");
        Check(SUCCEEDED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))), "D3D12 WARP device");
        (void)device.As(&infoQueue);
        D3D12_COMMAND_QUEUE_DESC qd{};
        qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        Check(SUCCEEDED(device->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue))), "Direct queue");
    }

    UINT64 DebugErrorCount() const {
        if (!infoQueue) return 0;
        return infoQueue->GetNumStoredMessagesAllowedByRetrievalFilter();
    }

    void ExecuteAndWait(ID3D12GraphicsCommandList* list) {
        Check(SUCCEEDED(list->Close()), "Close cmdList");
        ID3D12CommandList* lists[] = {list};
        queue->ExecuteCommandLists(1, lists);
        ComPtr<ID3D12Fence> fence;
        Check(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "CreateFence");
        Check(SUCCEEDED(queue->Signal(fence.Get(), 1)), "Signal fence");
        const auto start = GetTickCount64();
        while (fence->GetCompletedValue() == 0) {
            Check(GetTickCount64() - start < 5000, "GPU fence timeout");
            Sleep(1);
        }
    }
};

void TestEnvParsingAndEyeGazeNegotiation() {
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", nullptr);
    Check(ReadVrsModeFromEnvironment() == FoveationPreset::Off, "Unset env defaults to Off");
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", L"conservative");
    Check(ReadVrsModeFromEnvironment() == FoveationPreset::Conservative, "Parse conservative");
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", L"BALANCED");
    Check(ReadVrsModeFromEnvironment() == FoveationPreset::Balanced, "Parse case-insensitive balanced");
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", L"performance");
    Check(ReadVrsModeFromEnvironment() == FoveationPreset::Performance, "Parse performance");
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", L"invalid-mode");
    Check(ReadVrsModeFromEnvironment() == FoveationPreset::Off, "Invalid mode fails closed to Off");
    SetEnvironmentVariableW(L"UGEVR_D3D12_VRS_MODE", nullptr);

    const auto inst = reinterpret_cast<XrInstance>(uintptr_t{1});
    const auto sys = static_cast<XrSystemId>(2);

    // Off preset never negotiates eye gaze even if runtime supports it.
    gAdvertiseEyeGaze = true;
    gSystemSupportsEyeGaze = XR_TRUE;
    auto offNeg = NegotiateOpenXrEyeGaze(FoveationPreset::Off, FakeEnumExtensions, FakeGetSystemProperties, inst, sys);
    Check(!offNeg.active && !offNeg.extensionAdvertised, "Off preset skips eye-gaze negotiation");

    // Balanced preset with supported runtime enables ETFR.
    auto onNeg = NegotiateOpenXrEyeGaze(FoveationPreset::Balanced, FakeEnumExtensions, FakeGetSystemProperties, inst, sys);
    Check(onNeg.extensionAdvertised && onNeg.systemSupported && onNeg.active, "Supported runtime activates eye gaze");

    // Runtime advertises extension but system reports supportsEyeGazeInteraction=FALSE -> falls back to FFR.
    gSystemSupportsEyeGaze = XR_FALSE;
    auto noSysNeg = NegotiateOpenXrEyeGaze(FoveationPreset::Balanced, FakeEnumExtensions, FakeGetSystemProperties, inst, sys);
    Check(noSysNeg.extensionAdvertised && !noSysNeg.systemSupported && !noSysNeg.active,
          "Unsupported system falls back to FFR");

    // Runtime does not advertise extension -> falls back to FFR.
    gAdvertiseEyeGaze = false;
    auto noExtNeg = NegotiateOpenXrEyeGaze(FoveationPreset::Balanced, FakeEnumExtensions, FakeGetSystemProperties, inst, sys);
    Check(!noExtNeg.extensionAdvertised && !noExtNeg.active, "Missing extension falls back to FFR");
}

void TestLiveBridgeWarpUploadUiResetAndDrawFenceLifetime() {
    WarpD3D12 warp;
    const XrFovf asymFov{-0.9f, 0.7f, 0.8f, -0.8f};

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");

    // 1. Default Off or Tier-2-unsupported bridge is a strict no-op (zero VRS commands).
    D3D12VrsCapabilities noVrs{};
    D3D12FoveatedVrsBridge noVrsBridge(warp.device.Get(), FoveationPreset::Balanced, &noVrs);
    Check(!noVrsBridge.IsActive(), "Unsupported Tier-2 device keeps bridge inactive");
    GazeSample gaze{};
    gaze.valid = true;
    Check(!noVrsBridge.PrepareEye(cmd.Get(), 0, 512, 512, asymFov, gaze, 1), "PrepareEye no-op when unsupported");
    SinkSpy spy{};
    auto sink = MakeSpySink(spy);
    Check(!noVrsBridge.ApplyForPass(nullptr, 0, CapturePassKind::SceneOpaque, 2, &sink), "ApplyForPass no-op when unsupported");
    Check(!noVrsBridge.ApplyForPass(nullptr, 0, CapturePassKind::UiOverlay, 0, &sink), "UiOverlay reset no-op when unsupported");
    Check(spy.setRateCalls == 0 && spy.setImageCalls == 0, "Zero VRS commands issued on unsupported device");

    // 2. Active Tier-2 VRS bridge with ETFR + asymmetric FFR fallback.
    D3D12VrsCapabilities tier2Caps{};
    tier2Caps.tier = D3D12_VARIABLE_SHADING_RATE_TIER_2;
    tier2Caps.tileSize = 16;
    tier2Caps.additionalShadingRatesSupported = true;
    tier2Caps.tier2Supported = true;
    D3D12FoveatedVrsBridge bridge(warp.device.Get(), FoveationPreset::Balanced, &tier2Caps);
    Check(bridge.IsActive(), "Tier-2 bridge active in Balanced mode");

    // Eye-gaze negotiation active -> valid gaze uses ETFR; invalid gaze falls back to FFR.
    EyeGazeNegotiationResult etfrOn{true, true, true};
    bridge.SetEyeGazeNegotiation(etfrOn);
    GazeSample validGaze{};
    validGaze.valid = true;
    validGaze.pose.orientation = {0.0f, std::sin(-0.15f), 0.0f, std::cos(-0.15f)};
    Check(bridge.PrepareEye(cmd.Get(), 0, 512, 512, asymFov, validGaze, 10), "PrepareEye 0 with ETFR");
    Check(bridge.Status().eyeUsedEtfr[0], "Eye 0 used ETFR");

    GazeSample invalidGaze{};
    invalidGaze.valid = false;
    Check(bridge.PrepareEye(cmd.Get(), 1, 512, 512, asymFov, invalidGaze, 10), "PrepareEye 1 with FFR fallback");
    Check(!bridge.Status().eyeUsedEtfr[1], "Eye 1 fell back cleanly to FFR");

    ComPtr<ID3D12Resource> eye0Sri = bridge.PreparedSri(0);
    Check(eye0Sri != nullptr, "Eye 0 SRI resource prepared");

    // SceneOpaque binds SRI at draw fence 15; UiOverlay forces 1x1 reset (null SRI)!
    Check(bridge.ApplyForPass(nullptr, 0, CapturePassKind::SceneOpaque, 15, &sink) &&
          spy.lastImage == eye0Sri.Get(), "SceneOpaque bound eye 0 SRI at draw fence 15");
    Check(bridge.ApplyForPass(nullptr, 0, CapturePassKind::UiOverlay, 0, &sink) &&
          spy.lastImage == nullptr, "UiOverlay forced 1x1 full-rate reset (null SRI)");

    // Execute upload fence 10 and retire fence 10, then resize eye 0 at fence 11 ->
    // earlier eye0Sri stays alive until draw fence 15 retires!
    warp.ExecuteAndWait(cmd.Get());
    bridge.RetireCompleted(10);

    ComPtr<ID3D12CommandAllocator> alloc2;
    ComPtr<ID3D12GraphicsCommandList> cmd2;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc2))), "alloc2");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc2.Get(), nullptr, IID_PPV_ARGS(&cmd2))), "cmd2");
    Check(bridge.PrepareEye(cmd2.Get(), 0, 256, 256, asymFov, validGaze, 11), "Resize eye 0 SRI at fence 11");
    warp.ExecuteAndWait(cmd2.Get());
    bridge.RetireCompleted(11);
    Check(RefCount(eye0Sri.Get()) > 1, "Draw-bound eye0Sri stays alive after upload+resize fences until draw fence 15");

    bridge.RetireCompleted(15);
    Check(RefCount(eye0Sri.Get()) == 1, "eye0Sri released once draw fence 15 retires");
    Check(bridge.Status().inFlightResources == 0, "Zero in-flight resources remain after fence 15");

    // 3. Stale-SRI invalidation regression: after eye 0 has a valid 256x256 SRI prepared,
    //    a subsequent failed PrepareEye (e.g. invalid 0x0 dimensions) MUST invalidate eye 0
    //    so ApplyForPass(SceneOpaque) refuses to bind the stale 256x256 SRI!
    Check(bridge.PreparedSri(0) != nullptr, "Eye 0 has prepared 256x256 SRI before failed PrepareEye");
    Check(!bridge.PrepareEye(cmd2.Get(), 0, 0, 0, asymFov, validGaze, 16), "PrepareEye fails on 0x0 dims");
    Check(bridge.PreparedSri(0) == nullptr && !bridge.Status().eyePrepared[0],
          "Failed PrepareEye invalidated prior eye 0 SRI");
    const int prevImageCalls = spy.setImageCalls;
    Check(!bridge.ApplyForPass(nullptr, 0, CapturePassKind::SceneOpaque, 17, &sink) &&
          spy.setImageCalls == prevImageCalls,
          "ApplyForPass(SceneOpaque) refuses to bind stale SRI after PrepareEye failure");

    // 4. Steady-state unchanged FFR/ETFR PrepareEye skips redundant upload & barriers,
    //    while an invalid FOV still invalidates the cached eye SRI.
    Check(bridge.Status().inFlightResources == 0, "Zero in-flight before steady-state cache test");
    Check(bridge.PrepareEye(cmd2.Get(), 1, 512, 512, asymFov, invalidGaze, 18),
          "Unchanged FFR eye 1 hits prepared SRI cache");
    Check(bridge.Status().inFlightResources == 0,
          "Cache-hit PrepareEye skips redundant GPU upload and staging allocation");
    const XrFovf badFov{0.5f, -0.5f, 0.8f, -0.8f};
    Check(!bridge.PrepareEye(cmd2.Get(), 1, 512, 512, badFov, invalidGaze, 19) &&
          bridge.PreparedSri(1) == nullptr,
          "Invalid FOV still fails closed and invalidates cached FFR eye SRI");

    // 5. Discarded/unsubmitted command list regression: if PrepareEye records an upload
    //    at fence 20 and the command list is discarded without retiring fence 20, the next
    //    identical PrepareEye MUST re-record the upload on a fresh COPY_DEST texture so
    //    no barrier transitions from SHADING_RATE_SOURCE on an unsubmitted COPY_DEST resource!
    ComPtr<ID3D12CommandAllocator> allocDiscard;
    ComPtr<ID3D12GraphicsCommandList> cmdDiscard;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocDiscard))), "allocDiscard");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocDiscard.Get(), nullptr, IID_PPV_ARGS(&cmdDiscard))), "cmdDiscard");
    Check(bridge.PrepareEye(cmdDiscard.Get(), 1, 512, 512, asymFov, invalidGaze, 20),
          "Record eye 1 upload on command list that will be discarded");
    ComPtr<ID3D12Resource> sriDiscarded = bridge.PreparedSri(1);
    const size_t inFlightAfterDiscard = bridge.Status().inFlightResources;
    Check(sriDiscarded != nullptr && inFlightAfterDiscard > 0,
          "First upload queued in-flight resources at fence 20");
    // Discard cmdDiscard without submitting or calling RetireCompleted(20).
    cmdDiscard.Reset();
    allocDiscard.Reset();

    const UINT64 debugBeforeRetry = warp.DebugErrorCount();
    ComPtr<ID3D12CommandAllocator> allocRetry;
    ComPtr<ID3D12GraphicsCommandList> cmdRetry;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocRetry))), "allocRetry");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocRetry.Get(), nullptr, IID_PPV_ARGS(&cmdRetry))), "cmdRetry");
    Check(bridge.PrepareEye(cmdRetry.Get(), 1, 512, 512, asymFov, invalidGaze, 21),
          "Retry identical PrepareEye after discarded command list");
    ComPtr<ID3D12Resource> sriRetry = bridge.PreparedSri(1);
    Check(sriRetry != nullptr && sriRetry.Get() != sriDiscarded.Get(),
          "Retry allocates a fresh COPY_DEST eye texture instead of reusing abandoned state");
    Check(bridge.Status().inFlightResources > inFlightAfterDiscard,
          "Retry re-recorded GPU upload because prior upload fence 20 never completed");

    // Execute cmdRetry on WARP and verify zero D3D12 debug layer barrier errors.
    warp.ExecuteAndWait(cmdRetry.Get());
    Check(warp.DebugErrorCount() == debugBeforeRetry,
          "Retry command list executed cleanly with zero D3D12 debug layer errors");
    bridge.RetireCompleted(21);
    Check(bridge.Status().inFlightResources == 0, "Fence 21 retirement cleared in-flight resources");
    Check(bridge.PrepareEye(cmdRetry.Get(), 1, 512, 512, asymFov, invalidGaze, 22) &&
          bridge.Status().inFlightResources == 0,
          "Cache hit activates cleanly once upload fence 21 has completed");

    // 6. Explicit DiscardPendingEyeUpload invalidates cached eye SRI cleanly.
    bridge.DiscardPendingEyeUpload(1);
    Check(bridge.PreparedSri(1) == nullptr && !bridge.Status().eyePrepared[1],
          "DiscardPendingEyeUpload clears cached eye SRI");

    // 7. Discard -> failed validation -> valid retry regression: an intervening failed
    //    PrepareEye() after a discarded command list MUST still invalidate the uploader's
    //    abandoned eye texture so the subsequent valid retry allocates a fresh COPY_DEST SRI!
    ComPtr<ID3D12CommandAllocator> allocDiscard2;
    ComPtr<ID3D12GraphicsCommandList> cmdDiscard2;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocDiscard2))), "allocDiscard2");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocDiscard2.Get(), nullptr, IID_PPV_ARGS(&cmdDiscard2))), "cmdDiscard2");
    Check(bridge.PrepareEye(cmdDiscard2.Get(), 1, 512, 512, asymFov, invalidGaze, 23),
          "Record eye 1 upload on second discarded command list");
    ComPtr<ID3D12Resource> sriDiscarded2 = bridge.PreparedSri(1);
    cmdDiscard2.Reset();
    allocDiscard2.Reset();

    const UINT64 debugBeforeRetry2 = warp.DebugErrorCount();
    ComPtr<ID3D12CommandAllocator> allocRetry2;
    ComPtr<ID3D12GraphicsCommandList> cmdRetry2;
    Check(SUCCEEDED(warp.device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocRetry2))), "allocRetry2");
    Check(SUCCEEDED(warp.device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocRetry2.Get(), nullptr, IID_PPV_ARGS(&cmdRetry2))), "cmdRetry2");
    // Intervening validation failure (0x0 dims) between discard and retry:
    Check(!bridge.PrepareEye(cmdRetry2.Get(), 1, 0, 0, asymFov, invalidGaze, 24) &&
          bridge.PreparedSri(1) == nullptr,
          "Intervening invalid PrepareEye fails closed and invalidates unretired uploader state");
    Check(bridge.PrepareEye(cmdRetry2.Get(), 1, 512, 512, asymFov, invalidGaze, 25),
          "Valid retry after intervening failed PrepareEye succeeds");
    ComPtr<ID3D12Resource> sriRetry2 = bridge.PreparedSri(1);
    Check(sriRetry2 != nullptr && sriRetry2.Get() != sriDiscarded2.Get(),
          "Valid retry after discard -> invalid prep allocates a fresh COPY_DEST eye texture");
    warp.ExecuteAndWait(cmdRetry2.Get());
    Check(warp.DebugErrorCount() == debugBeforeRetry2,
          "Retry after discard -> invalid prep executed cleanly with zero D3D12 debug errors");
    bridge.RetireCompleted(25);
    Check(bridge.Status().inFlightResources == 0, "Fence 25 retirement cleared all in-flight resources");
}

} // namespace

int main() {
    TestEnvParsingAndEyeGazeNegotiation();
    TestLiveBridgeWarpUploadUiResetAndDrawFenceLifetime();
    std::printf("D3D12FoveatedVrsBridgeContract: ALL PASSED\n");
    return 0;
}
