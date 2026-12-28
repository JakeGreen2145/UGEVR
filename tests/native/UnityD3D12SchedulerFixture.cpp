#include "D3D12Warp.h"
#include "../../src/UnityD3D12Plugin.h"
#include <IUnityGraphicsD3D12.h>
#include <cstddef>
#include <cstdlib>

static_assert(sizeof(PluginStatus) == 24 && offsetof(PluginStatus, callbackOutstanding) == 16);
static_assert(sizeof(RenderRequest) == 24 && offsetof(RenderRequest, token) == 16);
static_assert(sizeof(OpenVROutcome) == 40 && offsetof(PluginStatus, ownerPending) == 19);
static_assert(sizeof(Stereo) == 64 && offsetof(Texture, state) == 8);

namespace {
IUnityInterfaces registry{};
IUnityGraphics graphics{};
IUnityGraphicsD3D12v7 api{};
IUnityGraphicsD3D12v6 v6{};
IUnityGraphicsD3D12v5 v5{};
int version = 7;
IUnityGraphicsDeviceEventCallback notify;
ComPtr<ID3D12Device> device;
ComPtr<ID3D12CommandQueue> queue;
ComPtr<ID3D12Fence> gate;
Resource left, right, arrayTarget, first, second;
ULONG baseline;
constexpr int eventId = 0x12345;
}

#define FIXTURE extern "C" __declspec(dllexport)
FIXTURE IUnityInterfaces* Setup(ID3D12Resource** resources) {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    queue = Queue(device.Get());
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    left = Texture2D(device.Get());
    right = Texture2D(device.Get());
    arrayTarget = Texture2D(device.Get(), 2);
    first = Texture2D(device.Get());
    second = Texture2D(device.Get());
    Paint(device.Get(), queue.Get(), left.Get(), 0);
    Paint(device.Get(), queue.Get(), right.Get(), 2);
    Paint(device.Get(), queue.Get(), arrayTarget.Get(), 1);
    baseline = References(left.Get());
    unsigned index = 0;
    for (auto* resource : {left.Get(), right.Get(), arrayTarget.Get(), first.Get(), second.Get()})
        resources[index++] = resource;

    registry.GetInterface = [](UnityInterfaceGUID guid) -> IUnityInterface* {
        if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
        if (version == 7 && guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>()) return &api;
        if (version == 6 && guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v6>()) return &v6;
        if (version == 5 && guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v5>()) return &v5;
        return nullptr;
    };
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int count) { CHECK(count == 2); return eventId; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(!notify);
        notify = callback;
    };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback callback) {
        CHECK(notify && notify == callback);
        notify = nullptr;
    };
    api.GetDevice = [] { return device.Get(); };
    api.GetCommandQueue = [] { return queue.Get(); };
    api.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
        CHECK(id == eventId && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_Allow);
    };
    return &registry;
}

FIXTURE void ResetDevice() {
    CHECK(notify);
    notify(kUnityGfxDeviceEventBeforeReset);
    notify(kUnityGfxDeviceEventAfterReset);
}

FIXTURE void Block(unsigned value) { OK(queue->Wait(gate.Get(), value)); }
FIXTURE void Unblock(unsigned value) { OK(gate->Signal(value)); }

FIXTURE void CheckPixels(int targets) {
    if (targets == 2) {
        Verify(device.Get(), queue.Get(), first.Get(), 0, 0);
        Verify(device.Get(), queue.Get(), second.Get(), 0, 2);
    } else {
        Verify(device.Get(), queue.Get(), arrayTarget.Get(), 0, targets ? 0 : 1);
        Verify(device.Get(), queue.Get(), arrayTarget.Get(), 1, targets ? 2 : 1);
    }
}

FIXTURE void CheckUnload() {
    CHECK(!notify && References(left.Get()) == baseline);
}

namespace {
using namespace vr;
constexpr auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
OpenVRFrame expected{};
void* joinedToken;
bool released, stale;
unsigned calls;
bool live;
ULONG targetBaseline;

struct Script final : IVRCompositor {
    EVRCompositorError Submit(EVREye eye, const Texture_t* texture, const VRTextureBounds_t* bounds,
                              EVRSubmitFlags flags) override {
        CHECK(calls < 2 && eye == (calls ? Eye_Right : Eye_Left));
        CHECK(texture->eType == TextureType_DirectX12 && texture->eColorSpace == ColorSpace_Auto);
        CHECK(bounds->uMin == 0 && bounds->uMax == 1 && bounds->vMin == 1 && bounds->vMax == 0);
        CHECK(flags == Submit_Default);
        auto* data = static_cast<D3D12TextureData_t*>(texture->handle);
        if (!live) CHECK(data->m_pResource == (calls ? second.Get() : first.Get()));
        CHECK(data->m_pCommandQueue == queue.Get() && data->m_nNodeMask == 0);
        Verify(device.Get(), queue.Get(), data->m_pResource, 0, calls ? 2 : 0, source);
        ++calls;
        return expected.number == 3 && calls == 1 ? VRCompositorError_InvalidTexture : VRCompositorError_None;
    }
    // Every other IVRCompositor_029 call violates frame ownership.
#pragma warning(push)
#pragma warning(disable:4100)
    void SetTrackingSpace( ETrackingUniverseOrigin eOrigin ) override { std::abort(); }
    ETrackingUniverseOrigin GetTrackingSpace() override { std::abort(); }
    EVRCompositorError WaitGetPoses( VR_ARRAY_COUNT( unRenderPoseArrayCount ) TrackedDevicePose_t* pRenderPoseArray, uint32_t unRenderPoseArrayCount, VR_ARRAY_COUNT( unGamePoseArrayCount ) TrackedDevicePose_t* pGamePoseArray, uint32_t unGamePoseArrayCount ) override {
        CHECK(live && unRenderPoseArrayCount == 1 && unGamePoseArrayCount == 0);
        pRenderPoseArray->bPoseIsValid = pRenderPoseArray->bDeviceIsConnected = true;
        pRenderPoseArray->mDeviceToAbsoluteTracking.m[0][3] = 0.75f;
        return VRCompositorError_None;
    }
    EVRCompositorError GetLastPoses( VR_ARRAY_COUNT( unRenderPoseArrayCount ) TrackedDevicePose_t* pRenderPoseArray, uint32_t unRenderPoseArrayCount, VR_ARRAY_COUNT( unGamePoseArrayCount ) TrackedDevicePose_t* pGamePoseArray, uint32_t unGamePoseArrayCount ) override { std::abort(); }
    EVRCompositorError GetLastPoseForTrackedDeviceIndex( TrackedDeviceIndex_t unDeviceIndex, TrackedDevicePose_t *pOutputPose, TrackedDevicePose_t *pOutputGamePose ) override { std::abort(); }
    EVRCompositorError GetSubmitTexture( Texture_t *pOutTexture, bool *pNeedsFlush, EVRCompositorTextureUsage eUsage, const Texture_t *pTexture, const VRTextureBounds_t *pBounds = 0, EVRSubmitFlags nSubmitFlags = Submit_Default ) override { std::abort(); }
    EVRCompositorError SubmitWithArrayIndex( EVREye eEye, const Texture_t *pTexture, uint32_t unTextureArrayIndex, const VRTextureBounds_t *pBounds = 0, EVRSubmitFlags nSubmitFlags = Submit_Default ) override { std::abort(); }
    void ClearLastSubmittedFrame() override { std::abort(); }
    void PostPresentHandoff() override { CHECK(live && calls == 2); }
    bool GetFrameTiming( Compositor_FrameTiming *pTiming, uint32_t unFramesAgo = 0 ) override { std::abort(); }
    uint32_t GetFrameTimings( VR_ARRAY_COUNT( nFrames ) Compositor_FrameTiming *pTiming, uint32_t nFrames ) override { std::abort(); }
    float GetFrameTimeRemaining() override { std::abort(); }
    void GetCumulativeStats( Compositor_CumulativeStats *pStats, uint32_t nStatsSizeInBytes ) override { std::abort(); }
    void FadeToColor( float fSeconds, float fRed, float fGreen, float fBlue, float fAlpha, bool bBackground = false ) override { std::abort(); }
    HmdColor_t GetCurrentFadeColor( bool bBackground = false ) override { std::abort(); }
    void FadeGrid( float fSeconds, bool bFadeGridIn ) override { std::abort(); }
    float GetCurrentGridAlpha() override { std::abort(); }
    EVRCompositorError SetSkyboxOverride( VR_ARRAY_COUNT( unTextureCount ) const Texture_t *pTextures, uint32_t unTextureCount ) override { std::abort(); }
    void ClearSkyboxOverride() override { std::abort(); }
    void CompositorBringToFront() override { std::abort(); }
    void CompositorGoToBack() override { std::abort(); }
    void CompositorQuit() override { std::abort(); }
    bool IsFullscreen() override { std::abort(); }
    uint32_t GetCurrentSceneFocusProcess() override { std::abort(); }
    uint32_t GetLastFrameRenderer() override { std::abort(); }
    bool CanRenderScene() override { std::abort(); }
    void ShowMirrorWindow() override { std::abort(); }
    void HideMirrorWindow() override { std::abort(); }
    bool IsMirrorWindowVisible() override { std::abort(); }
    void CompositorDumpImages() override { std::abort(); }
    bool ShouldAppRenderWithLowResources() override { std::abort(); }
    void ForceInterleavedReprojectionOn( bool bOverride ) override { std::abort(); }
    void ForceReconnectProcess() override { std::abort(); }
    void SuspendRendering( bool bSuspend ) override { std::abort(); }
    vr::EVRCompositorError GetMirrorTextureD3D11( vr::EVREye eEye, void *pD3D11DeviceOrResource, void **ppD3D11ShaderResourceView ) override { std::abort(); }
    void ReleaseMirrorTextureD3D11( void *pD3D11ShaderResourceView ) override { std::abort(); }
    vr::EVRCompositorError GetMirrorTextureGL( vr::EVREye eEye, vr::glUInt_t *pglTextureId, vr::glSharedTextureHandle_t *pglSharedTextureHandle ) override { std::abort(); }
    bool ReleaseSharedGLTexture( vr::glUInt_t glTextureId, vr::glSharedTextureHandle_t glSharedTextureHandle ) override { std::abort(); }
    void LockGLSharedTextureForAccess( vr::glSharedTextureHandle_t glSharedTextureHandle ) override { std::abort(); }
    void UnlockGLSharedTextureForAccess( vr::glSharedTextureHandle_t glSharedTextureHandle ) override { std::abort(); }
    uint32_t GetVulkanInstanceExtensionsRequired( VR_OUT_STRING() char *pchValue, uint32_t unBufferSize ) override { std::abort(); }
    uint32_t GetVulkanDeviceExtensionsRequired( VkPhysicalDevice_T *pPhysicalDevice, VR_OUT_STRING() char *pchValue, uint32_t unBufferSize ) override { std::abort(); }
    void SetExplicitTimingMode( EVRCompositorTimingMode eTimingMode ) override { std::abort(); }
    EVRCompositorError SubmitExplicitTimingData() override { std::abort(); }
    bool IsMotionSmoothingEnabled() override { std::abort(); }
    bool IsMotionSmoothingSupported() override { std::abort(); }
    bool IsCurrentSceneFocusAppLoading() override { std::abort(); }
    EVRCompositorError SetStageOverride_Async( const char *pchRenderModelPath, const HmdMatrix34_t *pTransform = 0, const Compositor_StageRenderSettings *pRenderSettings = 0, uint32_t nSizeOfRenderSettings = 0 ) override { std::abort(); }
    void ClearStageOverride() override { std::abort(); }
    bool GetCompositorBenchmarkResults( Compositor_BenchmarkResults *pBenchmarkResults, uint32_t nSizeOfBenchmarkResults ) override { std::abort(); }
    EVRCompositorError GetLastPosePredictionIDs( uint32_t *pRenderPosePredictionID, uint32_t *pGamePosePredictionID ) override { std::abort(); }
    EVRCompositorError GetPosesForFrame( uint32_t unPosePredictionID, VR_ARRAY_COUNT( unPoseArrayCount ) TrackedDevicePose_t* pPoseArray, uint32_t unPoseArrayCount ) override { std::abort(); }
#pragma warning(pop)
} script, replacement;

OpenVROwner host{
    nullptr,
    [](void*, OpenVRFrame frame, ID3D12CommandQueue* direct) -> IVRCompositor* {
        CHECK(frame == expected && direct == queue.Get());
        return stale ? &replacement : &script;
    },
    [](void*, void* token) { return token && token == joinedToken; },
    [](void*, OpenVRFrame frame) {
        CHECK(frame == expected && calls == 2 && References(first.Get()) > targetBaseline);
        return released;
    }
};
}

FIXTURE OpenVROwner* PrepareFrame(uint64_t generation, unsigned number) {
    if (!targetBaseline) {
        Paint(device.Get(), queue.Get(), first.Get(), 1);
        Paint(device.Get(), queue.Get(), second.Get(), 1);
        Commands setup(device.Get());
        D3D12_RESOURCE_BARRIER transitions[2]{};
        transitions[0].Transition = {first.Get(), 0, rt, source};
        transitions[1].Transition = {second.Get(), 0, rt, source};
        setup.list->ResourceBarrier(2, transitions);
        setup.Run(queue.Get());
        targetBaseline = References(first.Get());
    }
    CHECK(References(first.Get()) == targetBaseline);
    expected = {generation, number, 7};
    joinedToken = nullptr;
    released = stale = false;
    calls = 0;
    static OpenVROwner unsupported{nullptr, host.current, host.joined, nullptr};
    return number ? &host : &unsupported;
}

FIXTURE void CheckFrame(unsigned count, void* token, int release, int superseded) {
    CHECK(calls == count);
    joinedToken = token;
    released = release != 0;
    stale = superseded != 0;
}

FIXTURE void FinishCopy() { Commands(device.Get()).Run(queue.Get()); }

void GetXRBinding(ID3D12Device*& gpu, ID3D12CommandQueue*& direct, ID3D12Resource*& l, ID3D12Resource*& r) {
    gpu = device.Get();
    direct = queue.Get();
    l = left.Get();
    r = right.Get();
}

FIXTURE void HideQueue(int hidden) {
    api.GetCommandQueue = hidden ? +[]() -> ID3D12CommandQueue* { return nullptr; } : +[] { return queue.Get(); };
}

namespace {
ComPtr<ID3D12Fence> unityFence;
UINT64 nextFence = 1;
Resource aux[4], resized[2];
}

FIXTURE vr::IVRCompositor* LiveSetup(ID3D12Resource** output, int interfaceVersion) {
    live = true;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&unityFence)));
    api.GetFrameFence = [] { return unityFence.Get(); };
    api.GetNextFrameFenceValue = [] { return nextFence; };
    api.ExecuteCommandList = [](ID3D12GraphicsCommandList* list, int n, UnityGraphicsD3D12ResourceState* states) {
        CHECK(n == 2 || n == 6);
        for (int i = 0; i < n; ++i) {
            CHECK(states[i].expected == states[i].current);
            CHECK(states[i].expected == (i < 2 ? source : D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE));
        }
        ID3D12CommandList* lists[]{list};
        queue->ExecuteCommandLists(1, lists);
        OK(queue->Signal(unityFence.Get(), nextFence));
        return nextFence++;
    };
    version = interfaceVersion;
    v6.GetDevice = v5.GetDevice = api.GetDevice;
    v6.GetCommandQueue = v5.GetCommandQueue = api.GetCommandQueue;
    v6.GetFrameFence = v5.GetFrameFence = api.GetFrameFence;
    v6.GetNextFrameFenceValue = v5.GetNextFrameFenceValue = api.GetNextFrameFenceValue;
    v6.ExecuteCommandList = v5.ExecuteCommandList = api.ExecuteCommandList;
    v6.ConfigureEvent = api.ConfigureEvent;
    Commands setup(device.Get());
    for (unsigned i = 0; i < 6; ++i) {
        auto& resource = i < 4 ? aux[i] : resized[i-4];
        resource = Texture2D(device.Get(), 1, i < 4 ? width : width+1, i < 2 ? DXGI_FORMAT_R32_TYPELESS :
            i < 4 ? DXGI_FORMAT_R16G16_FLOAT : DXGI_FORMAT_R8G8B8A8_UNORM);
        output[i] = resource.Get();
        D3D12_RESOURCE_BARRIER b{};
        b.Transition = {output[i], 0, rt, i < 4 ? D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE : source};
        setup.list->ResourceBarrier(1, &b);
    }
    setup.Run(queue.Get());
    return &script;
}

FIXTURE void LiveTransition(int restore) {
    Commands setup(device.Get());
    for (auto* resource : {left.Get(), right.Get()}) {
        D3D12_RESOURCE_BARRIER b{};
        b.Transition = {resource, 0, restore ? source : rt, restore ? rt : source};
        setup.list->ResourceBarrier(1, &b);
    }
    setup.Run(queue.Get());
}
