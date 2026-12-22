#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

#ifndef XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D11
#endif
#ifndef XR_USE_GRAPHICS_API_D3D12
#define XR_USE_GRAPHICS_API_D3D12
#endif
#include "../../vendor/openxr/openxr.h"
#include "../../src/OpenXrDepthMotionAbi.h"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

XrExtensionProperties MakeExt(const char* name) {
    XrExtensionProperties p{XR_TYPE_EXTENSION_PROPERTIES};
    strncpy_s(p.extensionName, sizeof(p.extensionName), name, _TRUNCATE);
    p.extensionVersion = 1;
    return p;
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

} // namespace

int main() {
    HMODULE dll = LoadLibraryW(L"UgevrOpenXrDepthMotion.dll");
    Check(dll != nullptr, "LoadLibraryW(UgevrOpenXrDepthMotion.dll)");

    using IsEnvEnabledFn = int32_t(__cdecl*)();
    using Init11Fn = int32_t(__cdecl*)(void*, const UgevrDepthSubmitConfigAbi*);
    using Init12Fn = int32_t(__cdecl*)(void*, const UgevrDepthSubmitConfigAbi*);
    using ReadDiagFn = int32_t(__cdecl*)(UgevrDepthSubmitDiagnosticsAbi*);
    using ShutdownFn = int32_t(__cdecl*)(void*, uint32_t);
    using DiscoverFn = int32_t(__cdecl*)(const void*, uint32_t, UgevrDepthExtensionSupportAbi*);
    using Bind11Fn = int32_t(__cdecl*)(void*, const UgevrDepthSessionBindingAbi*);
    using Bind12Fn = int32_t(__cdecl*)(void*, void*, const UgevrDepthSessionBindingAbi*);
    using Assemble11Fn = int32_t(__cdecl*)(const UgevrDepthD3D11AssembleInputAbi*, void*, UgevrDepthAttachResultAbi*);
    using Assemble12Fn = int32_t(__cdecl*)(uint64_t, uint64_t, uint64_t, int64_t, void*, UgevrDepthAttachResultAbi*);
    using SessionDiagFn = int32_t(__cdecl*)(UgevrDepthSubmitDiagnosticsAbi*);
    using SessionShutdownFn = int32_t(__cdecl*)(void*, uint32_t);

    auto pIsEnvEnabled = RequireExport<IsEnvEnabledFn>(dll, "UgevrDepth_IsEnvEnabled");
    auto pInit11 = RequireExport<Init11Fn>(dll, "UgevrDepth_InitializeD3D11");
    auto pInit12 = RequireExport<Init12Fn>(dll, "UgevrDepth_InitializeD3D12");
    auto pReadDiag = RequireExport<ReadDiagFn>(dll, "UgevrDepth_ReadDiagnostics");
    auto pShutdown = RequireExport<ShutdownFn>(dll, "UgevrDepth_Shutdown");
    auto pDiscover = RequireExport<DiscoverFn>(dll, "UgevrDepth_DiscoverExtensions");
    auto pBind11 = RequireExport<Bind11Fn>(dll, "UgevrDepth_SessionBindD3D11");
    auto pBind12 = RequireExport<Bind12Fn>(dll, "UgevrDepth_SessionBindD3D12");
    auto pAssemble11 = RequireExport<Assemble11Fn>(dll, "UgevrDepth_SessionAssembleD3D11Layers");
    auto pAssemble12 = RequireExport<Assemble12Fn>(dll, "UgevrDepth_SessionAssembleD3D12Layers");
    auto pSessionDiag = RequireExport<SessionDiagFn>(dll, "UgevrDepth_SessionReadDiagnostics");
    auto pSessionShutdown = RequireExport<SessionShutdownFn>(dll, "UgevrDepth_SessionShutdown");
    (void)pInit12;

    // 1. Existing coordinator ABI compatibility check.
    (void)pIsEnvEnabled();
    UgevrDepthSubmitConfigAbi legacyCfg{};
    legacyCfg.structSize = sizeof(legacyCfg);
    legacyCfg.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    legacyCfg.enabled = 0u;
    Check(pInit11(nullptr, &legacyCfg) == UGEVR_DEPTH_OK, "Legacy disabled InitD3D11 remains OK");
    UgevrDepthSubmitDiagnosticsAbi legacyDiag{};
    legacyDiag.structSize = sizeof(legacyDiag);
    legacyDiag.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pReadDiag(&legacyDiag) == UGEVR_DEPTH_OK && legacyDiag.active == 0u, "Legacy ReadDiagnostics OK");
    Check(pShutdown(nullptr, 1000u) == UGEVR_DEPTH_OK, "Legacy Shutdown OK");

    // 2. Version-gating and struct-size checks on new extension discovery export.
    const XrExtensionProperties exts[] = {
        MakeExt(XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME),
        MakeExt(XR_FB_SPACE_WARP_EXTENSION_NAME),
    };
    UgevrDepthExtensionSupportAbi sup{};
    sup.structSize = 4u;
    sup.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pDiscover(exts, 2u, &sup) == UGEVR_DEPTH_STRUCT_SIZE_MISMATCH, "Discover rejects bad structSize");

    sup.structSize = sizeof(sup);
    sup.abiVersion = 99u;
    Check(pDiscover(exts, 2u, &sup) == UGEVR_DEPTH_UNSUPPORTED_VERSION, "Discover rejects bad abiVersion");

    sup.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pDiscover(exts, 2u, &sup) == UGEVR_DEPTH_OK &&
          sup.depthSupported == 1u && sup.spaceWarpSupported == 1u,
          "Discover detects depth + SpaceWarp extensions");

    // 3. D3D11 WARP session bind + layer assembly + stale-node unlinking via C-ABI.
    ComPtr<ID3D11Device> dev11;
    ComPtr<ID3D11DeviceContext> ctx11;
    D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;
    Check(SUCCEEDED(D3D11CreateDevice(
        nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, &fl, 1, D3D11_SDK_VERSION, &dev11, nullptr, &ctx11)),
        "D3D11CreateDevice WARP");

    UgevrDepthSessionBindingAbi bind11{};
    bind11.structSize = sizeof(bind11);
    bind11.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    bind11.optInEnabled = 1u;
    bind11.depthExtensionEnabled = 1u;
    bind11.spaceWarpExtensionEnabled = 1u;
    bind11.expectedWidth = 80u;
    bind11.expectedHeight = 64u;
    bind11.minSceneDrawCalls = 2u;
    bind11.xrSession = 0xA110ULL;
    bind11.depthSwapchain = 0xD110ULL;
    bind11.motionSwapchain = 0xE110ULL;

    Check(pBind11(nullptr, &bind11) == UGEVR_DEPTH_INIT_FAILED, "BindD3D11 fails closed on null device");
    Check(pBind11(dev11.Get(), &bind11) == UGEVR_DEPTH_OK, "BindD3D11 succeeds on WARP device");

    XrBaseInStructure unrelated11{XR_TYPE_UNKNOWN, nullptr};
    XrCompositionLayerProjectionView views11[2]{};
    for (int i = 0; i < 2; ++i) {
        views11[i].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views11[i].next = &unrelated11;
    }

    UgevrDepthD3D11AssembleInputAbi in11{};
    in11.structSize = sizeof(in11);
    in11.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    in11.depthImageReleasedForFrame = 1u;
    in11.motionImageReleasedForFrame = 1u;
    in11.activeSession = 0xA110ULL;
    in11.predictedDisplayTime = 123456;
    in11.depthRectW = 80;
    in11.depthRectH = 64;
    in11.motionRectW = 80;
    in11.motionRectH = 64;
    in11.deltaQw = 1.0f;
    for (int i = 0; i < 2; ++i) {
        in11.depthValid[i] = 1u;
        in11.depthWidth[i] = 80u;
        in11.depthHeight[i] = 64u;
        in11.nearMeters[i] = 0.1f;
        in11.farMeters[i] = 100.0f;
        in11.reversedZ[i] = 1u;
        in11.motionValid[i] = 1u;
        in11.motionWidth[i] = 80u;
        in11.motionHeight[i] = 64u;
        in11.motionDxgiFormat[i] = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
        in11.motionEncoding[i] = 4u; // MotionVectorEncoding::SpaceWarpRgba16F
    }

    UgevrDepthAttachResultAbi attach11{};
    attach11.structSize = sizeof(attach11);
    attach11.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pAssemble11(&in11, views11, &attach11) == UGEVR_DEPTH_OK &&
          attach11.depthAttached == 1u && attach11.spaceWarpAttached == 1u,
          "AssembleD3D11Layers attaches depth + SpaceWarp via C-ABI");
    Check(views11[0].next != &unrelated11 && views11[1].next != &unrelated11,
          "AssembleD3D11Layers prepends nodes ahead of unrelated tail");

    // Struct-size mismatch on reused views MUST unlink stale provider nodes while preserving unrelated tail!
    UgevrDepthAttachResultAbi badSizeRes = attach11;
    badSizeRes.structSize = 4u;
    Check(pAssemble11(&in11, views11, &badSizeRes) == UGEVR_DEPTH_STRUCT_SIZE_MISMATCH,
          "AssembleD3D11Layers rejects bad result structSize");
    Check(views11[0].next == &unrelated11 && views11[1].next == &unrelated11,
          "AssembleD3D11Layers struct-size mismatch strips stale nodes and preserves unrelated tail");

    // Re-attach, then test bad input structSize and bad abiVersion on the same reused views.
    Check(pAssemble11(&in11, views11, &attach11) == UGEVR_DEPTH_OK && attach11.depthAttached == 1u,
          "AssembleD3D11Layers re-attach succeeds before bad input size test");
    UgevrDepthD3D11AssembleInputAbi badInSize = in11;
    badInSize.structSize = 8u;
    Check(pAssemble11(&badInSize, views11, &attach11) == UGEVR_DEPTH_STRUCT_SIZE_MISMATCH,
          "AssembleD3D11Layers rejects bad input structSize");
    Check(views11[0].next == &unrelated11 && views11[1].next == &unrelated11,
          "AssembleD3D11Layers bad input structSize strips stale nodes and preserves unrelated tail");

    // Re-attach, then test wrong-session refusal.
    Check(pAssemble11(&in11, views11, &attach11) == UGEVR_DEPTH_OK && attach11.depthAttached == 1u,
          "AssembleD3D11Layers re-attach succeeds before wrong-session test");

    // Wrong session refusal unlinks stale nodes and preserves unrelated tail.
    UgevrDepthD3D11AssembleInputAbi wrong11 = in11;
    wrong11.activeSession = 0xBEEFULL;
    Check(pAssemble11(&wrong11, views11, &attach11) == UGEVR_DEPTH_NOT_READY &&
          attach11.depthAttached == 0u && attach11.spaceWarpAttached == 0u,
          "AssembleD3D11Layers wrong session fails closed");
    Check(views11[0].next == &unrelated11 && views11[1].next == &unrelated11,
          "AssembleD3D11Layers wrong session strips stale nodes and preserves unrelated tail");

    // Re-attach, shutdown, then verify inactive refusal also unlinks stale nodes.
    Check(pAssemble11(&in11, views11, &attach11) == UGEVR_DEPTH_OK && attach11.depthAttached == 1u,
          "AssembleD3D11Layers re-attach succeeds");
    UgevrDepthSubmitDiagnosticsAbi sDiag{};
    sDiag.structSize = sizeof(sDiag);
    sDiag.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pSessionDiag(&sDiag) == UGEVR_DEPTH_OK && sDiag.active == 1u &&
          sDiag.depthSubmissions == 4u && sDiag.spaceWarpSubmissions == 4u,
          "SessionReadDiagnostics reports active D3D11 submissions");
    Check(pSessionShutdown(nullptr, 5000u) == UGEVR_DEPTH_OK, "SessionShutdown D3D11 OK");
    Check(pAssemble11(&in11, views11, &attach11) == UGEVR_DEPTH_NOT_READY,
          "AssembleD3D11Layers after shutdown fails closed");
    Check(views11[0].next == &unrelated11 && views11[1].next == &unrelated11,
          "AssembleD3D11Layers after shutdown strips stale nodes and preserves unrelated tail");

    // 4. D3D12 WARP session bind + debug layer zero errors + assembly refusal + shutdown via C-ABI.
    ComPtr<ID3D12Debug> debug12;
    if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug12)))) {
        debug12->EnableDebugLayer();
    }
    ComPtr<IDXGIFactory4> factory;
    Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter> warp;
    Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))), "EnumWarpAdapter");
    ComPtr<ID3D12Device> dev12;
    Check(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev12))),
          "D3D12CreateDevice WARP");
    ComPtr<ID3D12InfoQueue> infoQueue;
    if (SUCCEEDED(dev12.As(&infoQueue))) {
        infoQueue->ClearStoredMessages();
    }

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> queue12;
    Check(SUCCEEDED(dev12->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue12))), "CreateCommandQueue");

    UgevrDepthSessionBindingAbi bind12 = bind11;
    bind12.xrSession = 0xD120ULL;
    bind12.depthSwapchain = 0xD122ULL;
    bind12.motionSwapchain = 0xD123ULL;
    Check(pBind12(dev12.Get(), nullptr, &bind12) == UGEVR_DEPTH_INIT_FAILED,
          "BindD3D12 fails closed on null submit queue");
    Check(pBind12(dev12.Get(), queue12.Get(), &bind12) == UGEVR_DEPTH_OK,
          "BindD3D12 succeeds on WARP device + submit queue");

    XrBaseInStructure unrelated12{XR_TYPE_UNKNOWN, nullptr};
    XrCompositionLayerProjectionView views12[2]{};
    for (int i = 0; i < 2; ++i) {
        views12[i].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views12[i].next = &unrelated12;
    }
    UgevrDepthAttachResultAbi attach12{};
    attach12.structSize = sizeof(attach12);
    attach12.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(pAssemble12(0xD120ULL, 1ULL, 1ULL, 654321, views12, &attach12) == UGEVR_DEPTH_NOT_READY &&
          attach12.depthAttached == 0u && views12[0].next == &unrelated12 && views12[1].next == &unrelated12,
          "AssembleD3D12Layers without staged frame fails closed cleanly and preserves unrelated tail");
    UgevrDepthAttachResultAbi badSize12 = attach12;
    badSize12.structSize = 4u;
    Check(pAssemble12(0xD120ULL, 1ULL, 1ULL, 654321, views12, &badSize12) == UGEVR_DEPTH_STRUCT_SIZE_MISMATCH &&
          views12[0].next == &unrelated12 && views12[1].next == &unrelated12,
          "AssembleD3D12Layers struct-size mismatch fails closed and preserves unrelated tail");
    Check(pSessionShutdown(nullptr, 5000u) == UGEVR_DEPTH_OK, "SessionShutdown D3D12 OK");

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
    std::printf("D3D12 debug layer: zero errors\n");

    FreeLibrary(dll);
    std::printf("OpenXrDepthMotionSessionProviderAbiContract: ALL PASSED\n");
    return 0;
}
