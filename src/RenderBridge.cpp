#include <atomic>
#include <cstdint>
#include <d3d11.h>
#ifdef UGEVR_LEGACY_RENDER_EVENTS
#include <wrl/client.h>
#endif
#include <cstdio>
#include <string>
#include <mutex>
#include <condition_variable>
#include <chrono>
#include <vector>
#include <cmath>
#include <wincodec.h>
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "windowscodecs.lib")
#include "../vendor/openvr.h"
#include "NativeFrameContract.h"
#include "OpenVRHiddenAreaMesh.h"
#include "D3D11HiddenAreaDepth.h"
#include "D3D11SpatialUpscaler.h"
#include "EyeGpuTiming.h"
#include "D3D11PresentHook.h"
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
#include <memory>
#include "FixtureMirrorMatch.h"
#endif

#define EXPORT extern "C" __declspec(dllexport)

namespace {
std::atomic<bool> g_processTerminating{false};
SRWLOCK g_openVrDetachLock = SRWLOCK_INIT;
ugevr::OpenVrMask masks[2];
std::mutex maskMutex;
#ifdef UGEVR_NATIVE_CONTRACT_TEST
uint32_t testToken = 1;
vr::HmdVector2_t testVertices[] = {{{0, 0}}, {{1, 1}}, {{.25f, .75f}}};
#endif
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID reserved) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(module);
    } else if (reason == DLL_PROCESS_DETACH && reserved != nullptr) {
        // Process termination: mark terminating lock-free so static/RAII teardown
        // never acquires abandoned mutexes or calls FreeLibrary/COM Release under
        // the Windows loader lock.
        g_processTerminating.store(true, std::memory_order_release);
        ugevr::D3D11PresentHook::MarkProcessTerminating();
    }
    return TRUE;
}

#ifdef UGEVR_NATIVE_CONTRACT_TEST
EXPORT void TestRestartMasks() { std::lock_guard lock(maskMutex); ++testToken; }
#endif

EXPORT int __cdecl UgevrReadHiddenAreaMesh(int eye, float* pairs, int capacity, int* count, uint64_t* version) noexcept {
    if (eye < 0 || eye > 1) return ugevr::HiddenAreaMesh{}.Read(pairs, capacity, count, version);
    std::lock_guard lock(maskMutex);
#ifdef UGEVR_NATIVE_CONTRACT_TEST
    const auto& mesh = masks[eye].Update(testToken, [eye] {
        return eye ? vr::HiddenAreaMesh_t{} : vr::HiddenAreaMesh_t{testVertices, 1};
    });
#else
    const auto& mesh = masks[eye].Update(vr::VR_GetInitToken(), [eye] {
        auto system = vr::VRSystem();
        return system ? system->GetHiddenAreaMesh(static_cast<vr::EVREye>(eye), vr::k_eHiddenAreaMesh_Standard)
                      : vr::HiddenAreaMesh_t{};
    });
#endif
    return mesh.Read(pairs, capacity, count, version);
}

template<class T> struct WicObject {
    T* ptr = nullptr;
    ~WicObject() { if (ptr) ptr->Release(); }
};

// Called only by the evidence worker with a managed RGB24 snapshot. No render
// context, texture handle, compositor or Unity object crosses this boundary.
EXPORT HRESULT __cdecl WriteEyePng(const wchar_t* path, const BYTE* rgb, UINT length, UINT width, UINT height) {
    if (!path || !rgb || !width || !height || width > 16384 || height > 16384 ||
        length != width * height * 3) return E_INVALIDARG;
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    // Unity's Mono can initialize managed threads as STA. WIC works there too.
    if (FAILED(hr) && hr != RPC_E_CHANGED_MODE) return hr;
    struct Apartment {
        bool owned;
        ~Apartment() { if (owned) CoUninitialize(); }
    } apartment{SUCCEEDED(hr)};
    WicObject<IWICImagingFactory> factory;
    WicObject<IWICStream> stream;
    WicObject<IWICBitmapEncoder> encoder;
    WicObject<IWICBitmapFrameEncode> frame;
    WICPixelFormatGUID format = GUID_WICPixelFormat24bppBGR;
    if (FAILED(hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory.ptr))) ||
        FAILED(hr = factory.ptr->CreateStream(&stream.ptr)) ||
        FAILED(hr = stream.ptr->InitializeFromFilename(path, GENERIC_WRITE)) ||
        FAILED(hr = factory.ptr->CreateEncoder(GUID_ContainerFormatPng, nullptr, &encoder.ptr)) ||
        FAILED(hr = encoder.ptr->Initialize(stream.ptr, WICBitmapEncoderNoCache)) ||
        FAILED(hr = encoder.ptr->CreateNewFrame(&frame.ptr, nullptr)) ||
        FAILED(hr = frame.ptr->Initialize(nullptr)) ||
        FAILED(hr = frame.ptr->SetSize(width, height)) ||
        FAILED(hr = frame.ptr->SetPixelFormat(&format))) return hr;
    if (format != GUID_WICPixelFormat24bppBGR) return WINCODEC_ERR_UNSUPPORTEDPIXELFORMAT;
    BYTE row[16384 * 3];
    const UINT stride = width * 3;
    for (UINT y = height; y > 0; --y) {
        const BYTE* src = rgb + (y - 1) * stride;
        for (UINT i = 0; i < stride; i += 3) {
            row[i] = src[i + 2];
            row[i + 1] = src[i + 1];
            row[i + 2] = src[i];
        }
        if (FAILED(hr = frame.ptr->WritePixels(1, stride, stride, row))) return hr;
    }
    hr = frame.ptr->Commit();
    return FAILED(hr) ? hr : encoder.ptr->Commit();
}
static std::mutex stateMutex, mirrorMutex;
static ID3D11Texture2D* textures[2]{};
static uint64_t hudOverlayHandle{};
static ID3D11Texture2D* hudOverlayTexture{};
static bool hudOverlayDirty{};
static std::atomic<int> hudOverlayLastError{0};
static bool eyeTopDown{};
static float eyeBoundsU = 1.0f, eyeBoundsV = 1.0f;

EXPORT auto __cdecl UgevrGetHiddenAreaRenderEventFunc() noexcept {
    return &ugevr::HiddenAreaDepthEvent;
}

EXPORT int __cdecl UgevrPrepareHiddenAreaD3D11(int eye, int reversedZ) noexcept {
    if (static_cast<unsigned>(eye) >= 2 || static_cast<unsigned>(reversedZ) >= 2) return 0;
    std::scoped_lock lock(stateMutex, maskMutex);
    if (!textures[eye]) return 0;
    ID3D11Device* device = nullptr;
    textures[eye]->GetDevice(&device);
    if (!device) return 0;
    const bool ready = ugevr::PrepareHiddenAreaDepth(device, masks[eye].mesh, eye | (reversedZ << 1));
    device->Release();
    return ready ? 1 : 0;
}

EXPORT int __cdecl UgevrSpatialUpscalerAvailable() noexcept {
    return ugevr::IsSpatialUpscalerCompilerAvailable() ? 1 : 0;
}

EXPORT auto __cdecl UgevrGetSpatialUpscalerEventFunc() noexcept {
    return &ugevr::SpatialUpscaleEvent;
}

EXPORT int __cdecl UgevrStageSpatialUpscaleD3D11(int slot, void* source, void* destination,
                                                 float sharpness, int flags) noexcept {
    return ugevr::StageSpatialUpscale(slot, static_cast<ID3D11Texture2D*>(source),
                                      static_cast<ID3D11Texture2D*>(destination), sharpness, flags) ? 1 : 0;
}

EXPORT int __cdecl UgevrGetSpatialUpscalerStatus() noexcept {
    return ugevr::GetSpatialUpscalerStatus();
}
static std::vector<ID3D11Texture2D*> retired;
static std::string mirrorPath, rightMirrorPath;
static std::atomic<int> renderStage{0}, mirrorStatus{-1};
static NativeFrameDiagnostics diag=[] { NativeFrameDiagnostics value{}; value.size=sizeof(value); value.version=1; value.status=BridgeNotReady; value.poseWaitError=BridgeNotReady; value.leftSubmitError=value.rightSubmitError=BridgeNotReady; return value; }();
static uint64_t waitedGeneration{}, waitedFrame{}, waitedRevision{};
static uint64_t lastWaitGeneration{}, lastWaitFrame{};
static uint64_t validatedTextureRevision{};
static bool validatedTextureOk{};
static bool requestedValid{}, poseReady{};
// The next pose is never submittable until the producer explicitly claims it.
struct PoseHandoff {
    uint64_t generation{}, frame{}, revision{};
    bool complete{};
    int error{}, status{};
};
static PoseHandoff handoff;
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
static float fixturePose[12]{};
static uint64_t fixtureHandoffGeneration{}, fixtureHandoffFrame{};
static int fixtureHandoffError=BridgeNotReady;
static vr::TrackedDevicePose_t fixtureHandoffPose{};
static bool fixtureHandoffAvailable{}, fixturePoseReused{};
static uint32_t fixtureSubmitPresent{};
EXPORT int ReadFixturePoseOrigin(uint64_t generation,uint64_t frame) {
    std::lock_guard<std::mutex> lock(stateMutex);
    return generation==waitedGeneration && frame==waitedFrame && poseReady ? (fixturePoseReused ? 2 : 1) : 0;
}
EXPORT uint32_t ReadFixtureSubmitPresent(uint64_t generation,uint64_t frame) {
    std::lock_guard<std::mutex> lock(stateMutex);
    return generation==diag.completedSubmitGeneration && frame==diag.completedSubmitFrame ? fixtureSubmitPresent : 0;
}
static uint64_t fixtureMirrorTicket{};
static uint32_t fixtureMirrorLastPresent{}, fixtureMirrorValues[7]{};
static uint64_t fixtureReleasedCopyTicket{};
EXPORT int FixtureMirrorCopiesReleased(uint64_t ticket) {
    std::lock_guard<std::mutex> lock(stateMutex);
    return ticket && ticket==fixtureReleasedCopyTicket;
}
EXPORT int ReadFixtureMirrorObservation(uint64_t ticket,uint32_t* values,uint32_t count) {
    std::lock_guard<std::mutex> lock(stateMutex);
    if(!ticket || ticket!=fixtureMirrorTicket || !values || count!=7) return 0;
    for(unsigned i=0;i<count;++i) values[i]=fixtureMirrorValues[i];
    return 1;
}
#endif
static std::condition_variable poseCompletion;
static DWORD renderThread{};
static EyeGpuTiming eyeTiming;

static void __stdcall TimingEvent(int stage) {
    std::lock_guard<std::mutex> lock(stateMutex);
    if(stage<0 || (stage>=6 && stage<8) || stage>=16 || renderThread!=GetCurrentThreadId() || !poseReady ||
       !requestedValid || !textures[0] || waitedGeneration!=diag.generation ||
       waitedFrame!=diag.frame || waitedRevision!=diag.textureRevision) return;
    ID3D11Device* device=nullptr;
    textures[0]->GetDevice(&device);
    if(device) {
        eyeTiming.Mark(unsigned(stage),device,diag);
        device->Release();
    }
}
EXPORT void* GetEyeTimingEventFunc() { return (void*)&TimingEvent; }
EXPORT uint64_t ReadEyeGpuTiming(uint64_t generation,double* ms,unsigned length) {
    if(!ms || (length!=4 && length!=7)) return 0;
    std::lock_guard<std::mutex> lock(stateMutex);
    if(!eyeTiming.resultFrame || eyeTiming.resultGeneration!=generation || length!=eyeTiming.resultLength) return 0;
    for(unsigned i=0;i<length;++i) ms[i]=eyeTiming.milliseconds[i];
    uint64_t frame=eyeTiming.resultFrame;
    eyeTiming.resultFrame=0;
    return frame;
}

#ifdef UGEVR_NATIVE_CONTRACT_TEST
// The test DLL uses the real exported bridge and WARP textures. Only the runtime
// boundary is replaced, so no SteamVR process or global configuration is touched.
static int testWaitError{}, testLeftError{}, testRightError{};
static bool testRuntimeAvailable=true, testPoseValid=true;
static std::atomic<uint64_t> testWaitCalls{0}, testSubmitCalls{0}, testPostPresentHandoffCalls{0};
static std::atomic<uint64_t> testDrainFenceCalls{0}, testOpenVrDetachCalls{0};
static std::atomic<uint64_t> testReadbacks{0};
static void* testEyes[2]{};
static vr::VRTextureBounds_t testBounds[2]{};
// Synchronous inspection on the contract's render thread. Never retain COM references.
EXPORT int TestSubmittedEye(unsigned eye, void* texture, int topDown) {
    if(eye>=2 || testEyes[eye]!=texture) return 0;
    const auto& uv=testBounds[eye];
    return uv.uMin==0 && uv.uMax==1 && uv.vMin==(topDown ? 0 : 1) && uv.vMax==(topDown ? 1 : 0);
}
EXPORT int TestSubmittedEyeBounds(unsigned eye, void* texture, float uMin, float vMin, float uMax, float vMax) {
    if(eye>=2 || testEyes[eye]!=texture) return 0;
    const auto& uv=testBounds[eye];
    return std::fabs(uv.uMin-uMin)<1e-5f && std::fabs(uv.vMin-vMin)<1e-5f &&
           std::fabs(uv.uMax-uMax)<1e-5f && std::fabs(uv.vMax-vMax)<1e-5f;
}
EXPORT uint64_t TestReadbacks() { return testReadbacks.load(); }
static std::atomic<void (__cdecl*)(void*)> testPostPresentHandoffCallback{nullptr};
static std::atomic<void*> testPostPresentHandoffContext{nullptr};
static HANDLE testWaitEntered=CreateEvent(nullptr,TRUE,FALSE,nullptr);
static HANDLE testWaitRelease=CreateEvent(nullptr,TRUE,TRUE,nullptr);
static std::atomic<bool> testDelayHookInstall{false};
static HANDLE testHookInstallEntered=CreateEvent(nullptr,TRUE,FALSE,nullptr);
static HANDLE testHookInstallRelease=CreateEvent(nullptr,TRUE,TRUE,nullptr);
EXPORT void TestBlockNextWait() { ResetEvent(testWaitEntered); ResetEvent(testWaitRelease); }
EXPORT int TestWaitForBlockedWait(int timeout) { return WaitForSingleObject(testWaitEntered,timeout)==WAIT_OBJECT_0; }
EXPORT void TestUnblockWait() { SetEvent(testWaitRelease); }
EXPORT void TestBlockNextPresentHookInstall() {
    testDelayHookInstall.store(true, std::memory_order_release);
    ResetEvent(testHookInstallEntered);
    ResetEvent(testHookInstallRelease);
}
EXPORT int TestWaitForBlockedPresentHookInstall(int timeout) {
    return WaitForSingleObject(testHookInstallEntered,timeout)==WAIT_OBJECT_0;
}
EXPORT void TestUnblockPresentHookInstall() {
    testDelayHookInstall.store(false, std::memory_order_release);
    SetEvent(testHookInstallRelease);
}
EXPORT void TestConfigureRuntime(int available, int waitError, int validPose, int left, int right) {
    std::lock_guard<std::mutex> lock(stateMutex);
    testRuntimeAvailable=available!=0; testWaitError=waitError; testPoseValid=validPose!=0;
    testLeftError=left; testRightError=right;
}
EXPORT uint64_t TestGetRuntimeCalls(int submit) { return submit ? testSubmitCalls.load() : testWaitCalls.load(); }
EXPORT void TestSetPostPresentHandoffCallback(void (__cdecl* callback)(void*), void* context) {
    testPostPresentHandoffContext.store(context, std::memory_order_release);
    testPostPresentHandoffCallback.store(callback, std::memory_order_release);
}
EXPORT uint64_t TestGetPostPresentHandoffCalls() { return testPostPresentHandoffCalls.load(std::memory_order_acquire); }
EXPORT void TestResetPostPresentHandoffCalls() { testPostPresentHandoffCalls.store(0, std::memory_order_release); }
EXPORT uint64_t TestGetDrainFenceCalls() { return testDrainFenceCalls.load(std::memory_order_acquire); }
EXPORT void TestResetDrainFenceCalls() { testDrainFenceCalls.store(0, std::memory_order_release); }
EXPORT uint64_t TestGetOpenVrDetachCalls() { return testOpenVrDetachCalls.load(std::memory_order_acquire); }
EXPORT void TestResetOpenVrDetachCalls() { testOpenVrDetachCalls.store(0, std::memory_order_release); }
EXPORT void TestSetProcessTerminating(int terminating) {
    g_processTerminating.store(terminating != 0, std::memory_order_release);
}
#endif

static void InvokeRuntimePostPresentHandoff() {
#ifdef UGEVR_NATIVE_CONTRACT_TEST
    testPostPresentHandoffCalls.fetch_add(1, std::memory_order_acq_rel);
    if (auto cb = testPostPresentHandoffCallback.load(std::memory_order_acquire)) {
        cb(testPostPresentHandoffContext.load(std::memory_order_acquire));
    }
#elif !defined(UGEVR_IL2CPP_OPENVR_FIXTURE)
    if (auto* compositor = vr::VRCompositor()) {
        compositor->PostPresentHandoff();
    }
#endif
}

static ugevr::D3D11PresentHook& PresentHook() {
    auto& hook = ugevr::D3D11PresentHook::Instance();
    static const bool initialized = [&]() {
        hook.SetPostPresentHandoffCallback(&InvokeRuntimePostPresentHandoff);
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
        hook.SetEnabled(false);
#endif
        return true;
    }();
    (void)initialized;
    return hook;
}

#if defined(UGEVR_NATIVE_CONTRACT_TEST) || defined(UGEVR_IL2CPP_OPENVR_FIXTURE)
static constexpr bool PresentHookAutoDiscover = false;
#else
static constexpr bool PresentHookAutoDiscover = true;
#endif

EXPORT int SetPresentHookEnabled(int enabled) {
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
    (void)enabled;
    return ugevr::PresentHookDisabled;
#else
    return PresentHook().SetEnabled(enabled != 0);
#endif
}

EXPORT int SetPresentHookPacingEnabled(int enabled) {
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
    (void)enabled;
    return 0;
#else
    return PresentHook().SetPacingOverrideEnabled(enabled != 0);
#endif
}

EXPORT int GetPresentHookPacingEnabled() {
    return PresentHook().IsPacingOverrideEnabled() ? 1 : 0;
}

EXPORT int GetPresentHookStatus() {
    return PresentHook().GetStatus();
}

#ifdef UGEVR_NATIVE_CONTRACT_TEST
EXPORT int TestInstallPresentHookOnSwapChain(void* swapChain) {
    return PresentHook().InstallOnSwapChain(static_cast<IDXGISwapChain*>(swapChain)) ? 1 : 0;
}
EXPORT int TestInstallImageBackedVtable(void** vtable) {
    return PresentHook().InstallImageBackedVtable(vtable) ? 1 : 0;
}
EXPORT void TestSetPresentHookTargetSwapChain(void* swapChain) {
    PresentHook().SetTargetSwapChain(static_cast<IDXGISwapChain*>(swapChain));
}
EXPORT void TestSetPresentHookCompanionWindow(void* hwnd) {
    PresentHook().SetCompanionWindow(static_cast<HWND>(hwnd));
}
EXPORT int TestIsPresentHookSelfPinned() {
    return PresentHook().IsSelfPinnedForExternalChain() ? 1 : 0;
}
EXPORT int TestInstallDummyPresentHook() {
    return PresentHook().InstallViaDummySwapChain() ? 1 : 0;
}
EXPORT uint64_t TestGetPresentHookDummyDiscoveries() {
    return PresentHook().GetDummyDiscoveryCount();
}
EXPORT void TestUninstallPresentHook() {
    PresentHook().Uninstall();
}
#endif

struct Runtime {
    vr::IVRCompositor* compositor{};
    bool Available() {
#ifdef UGEVR_NATIVE_CONTRACT_TEST
        return testRuntimeAvailable;
#else
        compositor=vr::VRCompositor(); return compositor!=nullptr;
#endif
    }
    int Wait(vr::TrackedDevicePose_t* hmdPose) {
#ifdef UGEVR_NATIVE_CONTRACT_TEST
        ++testWaitCalls;
        SetEvent(testWaitEntered); WaitForSingleObject(testWaitRelease,5000);
        hmdPose->bPoseIsValid=testPoseValid; hmdPose->bDeviceIsConnected=true;
        for(int i=0;i<3;++i) hmdPose->mDeviceToAbsoluteTracking.m[i][i]=1;
        return testWaitError;
#else
        return compositor->WaitGetPoses(hmdPose,1,nullptr,0);
#endif
    }
    int Submit(vr::EVREye eye, void* texture, bool topDown, float uScale, float vScale) {
        // Unity render targets use bottom-up UVs relative to OpenVR; XRPass renders top-down.
        vr::VRTextureBounds_t bounds = topDown
            ? vr::VRTextureBounds_t{0.f, 0.f, uScale, vScale}
            : vr::VRTextureBounds_t{0.f, vScale, uScale, 0.f};
        vr::Texture_t value{texture,vr::TextureType_DirectX,vr::ColorSpace_Auto};
#ifdef UGEVR_NATIVE_CONTRACT_TEST
        testEyes[eye]=value.handle;
        testBounds[eye]=bounds;
        ++testSubmitCalls; return eye==vr::Eye_Left ? testLeftError : testRightError;
#else
        return compositor->Submit(eye,&value,&bounds);
#endif
    }
};

static void Reject(int status) { diag.status=status; ++diag.rejectedEvents; }
static int PoseStatus(int error,const vr::TrackedDevicePose_t& pose) {
    if(error) return error;
    if(!pose.bPoseIsValid || !pose.bDeviceIsConnected) return BridgeInvalidPose;
    for(const auto& row:pose.mDeviceToAbsoluteTracking.m)
        for(float value:row) if(!std::isfinite(value)) return BridgeInvalidPose;
    return BridgeOk;
}
static void ReleaseRetired() {
    for(auto* texture:retired) texture->Release();
    retired.clear();
}
// Bounded D3D11 GPU completion fence executed on the Unity render thread during
// drain so all queued eye renders and OpenVR submissions finish before COM
// texture references are released or VR_Shutdown() disconnects the compositor.
static bool WaitForD3D11GpuIdle(ID3D11Texture2D* sampleTexture, uint32_t timeoutMs) {
    if(!sampleTexture || g_processTerminating.load(std::memory_order_acquire)) return false;
    ID3D11Device* device=nullptr;
    sampleTexture->GetDevice(&device);
    if(!device) return false;
    if(FAILED(device->GetDeviceRemovedReason())) { device->Release(); return false; }
    ID3D11DeviceContext* context=nullptr;
    device->GetImmediateContext(&context);
    if(!context) { device->Release(); return false; }
    D3D11_QUERY_DESC queryDesc{D3D11_QUERY_EVENT, 0};
    ID3D11Query* fence=nullptr;
    bool completed=false;
    if(SUCCEEDED(device->CreateQuery(&queryDesc, &fence)) && fence) {
        context->End(fence);
        context->Flush();
#ifdef UGEVR_NATIVE_CONTRACT_TEST
        testDrainFenceCalls.fetch_add(1, std::memory_order_acq_rel);
#endif
        const auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(timeoutMs);
        BOOL done=FALSE;
        HRESULT hr=context->GetData(fence, &done, sizeof(done), D3D11_ASYNC_GETDATA_DONOTFLUSH);
        while((hr==S_FALSE || (hr==S_OK && !done)) && std::chrono::steady_clock::now()<deadline) {
            SwitchToThread();
            hr=context->GetData(fence, &done, sizeof(done), D3D11_ASYNC_GETDATA_DONOTFLUSH);
        }
        completed=(hr==S_OK && done!=FALSE);
        fence->Release();
    } else {
        context->Flush();
    }
    context->Release();
    device->Release();
    return completed;
}

// Idempotent, fail-closed OpenVR detach & shutdown for hosts that own the
// OpenVR session. Requires all bridge eye textures to be drained (Event 3)
// before calling ClearLastSubmittedFrame() and VR_Shutdown() so SteamVR's
// compositor releases DXGI shared handles promptly without lingering processes.
EXPORT int __cdecl UgevrDetachOpenVrRuntime() noexcept {
    if(g_processTerminating.load(std::memory_order_acquire)) return BridgeProcessTerminating;
    {
        std::lock_guard<std::mutex> lock(stateMutex);
        if(textures[0] || textures[1] || !retired.empty()) return BridgeNotReady;
    }
#ifndef UGEVR_IL2CPP_OPENVR_FIXTURE
    PresentHook().ClearPendingHandoff();
#endif
    {
        std::lock_guard<std::mutex> maskLock(maskMutex);
        masks[0]={};
        masks[1]={};
    }
    AcquireSRWLockExclusive(&g_openVrDetachLock);
    int result=BridgeOk;
#ifdef UGEVR_NATIVE_CONTRACT_TEST
    {
        std::lock_guard<std::mutex> lock(stateMutex);
        if(testRuntimeAvailable) {
            testRuntimeAvailable=false;
            testOpenVrDetachCalls.fetch_add(1, std::memory_order_acq_rel);
        }
    }
#else
    if(vr::VR_GetInitToken()!=0u) {
        if(auto* compositor=vr::VRCompositor()) {
            compositor->ClearLastSubmittedFrame();
        }
        vr::VR_Shutdown();
    }
#endif
    ReleaseSRWLockExclusive(&g_openVrDetachLock);
    return result;
}
static bool ValidTextures(ID3D11Device** output) {
    if(!textures[0] || !textures[1] || textures[0]==textures[1]) return false;
    if(validatedTextureRevision==diag.textureRevision && diag.textureRevision!=0) {
        if(!validatedTextureOk) return false;
        ID3D11Device* left=nullptr;
        textures[0]->GetDevice(&left);
        if(!left) return false;
        *output=left;
        return true;
    }
    ID3D11Device* left=nullptr; ID3D11Device* right=nullptr;
    textures[0]->GetDevice(&left); textures[1]->GetDevice(&right);
    bool valid=left && right && left==right;
    D3D11_TEXTURE2D_DESC desc[2]{};
    for(int i=0;i<2;++i) {
        textures[i]->GetDesc(&desc[i]);
        valid=valid && desc[i].Width && desc[i].Height && desc[i].ArraySize==1 &&
            desc[i].MipLevels==1 && desc[i].SampleDesc.Count==1 &&
            (desc[i].BindFlags & D3D11_BIND_RENDER_TARGET)!=0;
        auto format=desc[i].Format;
        valid=valid && (format==DXGI_FORMAT_R8G8B8A8_UNORM || format==DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ||
            format==DXGI_FORMAT_R8G8B8A8_TYPELESS || format==DXGI_FORMAT_B8G8R8A8_UNORM ||
            format==DXGI_FORMAT_B8G8R8A8_UNORM_SRGB || format==DXGI_FORMAT_B8G8R8A8_TYPELESS);
    }
    valid=valid && desc[0].Width==desc[1].Width && desc[0].Height==desc[1].Height && desc[0].Format==desc[1].Format;
    validatedTextureRevision=diag.textureRevision;
    validatedTextureOk=valid;
    if(right) right->Release();
    if(!valid) { if(left) left->Release(); return false; }
    *output=left; return true;
}
#ifdef UGEVR_LEGACY_RENDER_EVENTS
// The legacy D3D11 host supplies live COM interfaces. A view and a resource
// have different vtables. Resolve a view to its resource before retaining it
// or dispatching any texture methods. Never reinterpret arbitrary handles.
static Microsoft::WRL::ComPtr<ID3D11Texture2D> LegacyTexture(void* handle) {
    using Microsoft::WRL::ComPtr;
    ComPtr<ID3D11Texture2D> texture;
    if (!handle) return texture;
    auto* unknown = static_cast<IUnknown*>(handle);
    if (SUCCEEDED(unknown->QueryInterface(IID_PPV_ARGS(&texture)))) return texture;
    ComPtr<ID3D11ShaderResourceView> view;
    if (FAILED(unknown->QueryInterface(IID_PPV_ARGS(&view)))) return {};
    D3D11_SHADER_RESOURCE_VIEW_DESC desc{};
    view->GetDesc(&desc);
    if (desc.ViewDimension != D3D11_SRV_DIMENSION_TEXTURE2D ||
        desc.Texture2D.MostDetailedMip != 0 || desc.Texture2D.MipLevels != 1) return {};
    ComPtr<ID3D11Resource> resource;
    view->GetResource(&resource);
    if (!resource || FAILED(resource.As(&texture))) return {};
    return texture;
}
#endif
EXPORT void SetEyeTextures(void* left, void* right) {
#ifdef UGEVR_LEGACY_RENDER_EVENTS
    auto l = LegacyTexture(left), r = LegacyTexture(right);
    auto* a = l.Get(); auto* b = r.Get();
    if (!a || !b) a = b = nullptr;
#else
    auto* a=static_cast<ID3D11Texture2D*>(left); auto* b=static_cast<ID3D11Texture2D*>(right);
#endif
    std::lock_guard<std::mutex> lock(stateMutex);
    if(a==textures[0] && b==textures[1]) return;
    // The caller must pass live COM pointers. AddRef is safe here; immediate
    // context operations and all bridge-owned Releases occur in RenderEvent.
    if(a) a->AddRef(); if(b) b->AddRef();
    for(auto* texture:textures) if(texture) retired.push_back(texture);
    handoff={}; poseCompletion.notify_all();
    textures[0]=a; textures[1]=b; ++diag.textureRevision; poseReady=false;
}
EXPORT void SetHudOverlayTexture(uint64_t handle, void* texture) {
#ifdef UGEVR_LEGACY_RENDER_EVENTS
    auto resolved = LegacyTexture(texture);
    auto* next = resolved.Get();
#else
    auto* next=static_cast<ID3D11Texture2D*>(texture);
#endif
    std::lock_guard<std::mutex> lock(stateMutex);
    if(next!=hudOverlayTexture) {
        if(next) next->AddRef();
        if(hudOverlayTexture) retired.push_back(hudOverlayTexture);
        hudOverlayTexture=next;
    }
    hudOverlayHandle=handle;
    hudOverlayDirty=handle!=0 && next!=nullptr;
    if(!hudOverlayDirty) hudOverlayLastError.store(0, std::memory_order_release);
}
EXPORT int GetLastHudOverlayError() {
    return hudOverlayLastError.load(std::memory_order_acquire);
}
EXPORT void SetEyeTextureTopDown(int topDown) {
    std::lock_guard<std::mutex> lock(stateMutex);
    eyeTopDown=topDown!=0;
}
EXPORT void SetEyeTextureBounds(float uScale, float vScale) {
    std::lock_guard<std::mutex> lock(stateMutex);
    eyeBoundsU=(std::isfinite(uScale) && uScale>0.f && uScale<=1.f) ? uScale : 1.0f;
    eyeBoundsV=(std::isfinite(vScale) && vScale>0.f && vScale<=1.f) ? vScale : 1.0f;
}
EXPORT void SetFrameState(uint64_t generation, uint64_t frame) {
    std::lock_guard<std::mutex> lock(stateMutex);
    requestedValid=generation && frame && generation>diag.completedDrainGeneration && generation>=diag.generation &&
        (generation!=diag.generation || frame>=diag.frame);
    if(!requestedValid || generation!=diag.generation || frame!=diag.frame) {
        handoff={}; poseReady=false;
        poseCompletion.notify_all();
    }
    if(!requestedValid) { Reject(BridgeStaleFrame); return; }
    diag.generation=generation; diag.frame=frame;
}

// Returns 0 while pending, -1 for a stale claim, 1 for an acknowledged
// callback (including tracking loss or runtime failure, as for event 0).
EXPORT int ClaimNextPose(uint64_t generation,uint64_t frame,int timeoutMs) {
    if(!generation || !frame || timeoutMs<0 || timeoutMs>15) return -1;
    std::unique_lock<std::mutex> lock(stateMutex);
    auto current=[&] {
        return requestedValid && handoff.generation==generation && handoff.frame==frame &&
            diag.generation==generation && diag.frame==frame-1 && handoff.revision==diag.textureRevision &&
            diag.completedSubmitGeneration==generation && diag.completedSubmitFrame==diag.frame &&
            diag.status==BridgeOk && !diag.leftSubmitError && !diag.rightSubmitError;
    };
    if(timeoutMs) poseCompletion.wait_for(lock,std::chrono::milliseconds(timeoutMs),
        [&]{ return !current() || handoff.complete; });
    if(!current()) return -1;
    if(!handoff.complete) return 0;
    diag.frame=frame;
    diag.completedPoseGeneration=generation; diag.completedPoseFrame=frame;
    diag.poseWaitError=handoff.error;
    poseReady=handoff.status==BridgeOk;
    if(poseReady) {
        waitedGeneration=generation; waitedFrame=frame; waitedRevision=handoff.revision;
    } else Reject(handoff.status);
    handoff={};
    poseCompletion.notify_all();
    return 1;
}

// Only acknowledge the callback. The caller still checks status, tracking
// validity and the current texture revision before rendering/submitting.
EXPORT int WaitForPoseCompletion(uint64_t generation,uint64_t frame,int timeoutMs) {
    if(!generation || !frame || timeoutMs<0 || timeoutMs>15) return 0;
    const auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(timeoutMs);
    std::unique_lock<std::mutex> lock(stateMutex);
    auto current=[&]{return requestedValid && diag.generation==generation && diag.frame==frame;};
    auto completed=[&]{return diag.completedPoseGeneration==generation && diag.completedPoseFrame==frame;};
    if(timeoutMs) poseCompletion.wait_until(lock,deadline,[&]{return !current() || completed();});
    return current() && completed();
}
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
EXPORT int ReadFixtureHandoff(uint64_t generation,uint64_t frame) {
    std::lock_guard<std::mutex> lock(stateMutex);
    if(fixtureHandoffGeneration!=generation || fixtureHandoffFrame!=frame) return 0;
    return fixtureHandoffError==0 ? 1 : -1;
}
EXPORT int ReadFixturePose(uint64_t generation,uint64_t frame,float* output,uint32_t count) {
    std::lock_guard<std::mutex> lock(stateMutex);
    if(!output || count!=12 || !requestedValid || !poseReady || generation!=waitedGeneration ||
       frame!=waitedFrame || waitedRevision!=diag.textureRevision || diag.status!=BridgeOk) return 0;
    for(unsigned i=0;i<count;++i) output[i]=fixturePose[i];
    return 1;
}
#endif
EXPORT int GetNativeFrameDiagnostics(NativeFrameDiagnostics* output, uint32_t size) {
    if(!output || size<sizeof(NativeFrameDiagnostics)) return 0;
    std::lock_guard<std::mutex> lock(stateMutex); *output=diag; return 1;
}
#define GETTER(name, field, type) EXPORT type name() { std::lock_guard<std::mutex> lock(stateMutex); return diag.field; }
GETTER(GetPoseWaitError,poseWaitError,int)
GETTER(GetBridgeStatus,status,int)
GETTER(GetCompletedPoseFrame,completedPoseFrame,uint64_t)
GETTER(GetCompletedPoseGeneration,completedPoseGeneration,uint64_t)
GETTER(GetCompletedSubmitFrame,completedSubmitFrame,uint64_t)
GETTER(GetCompletedSubmitGeneration,completedSubmitGeneration,uint64_t)
GETTER(GetCompletedDrainGeneration,completedDrainGeneration,uint64_t)
// Drain completion alone does not prove the D3D11 queue reached the fence.
static uint64_t fencedDrainGeneration{};
EXPORT uint64_t GetFencedDrainGeneration() {
    std::lock_guard<std::mutex> lock(stateMutex);
    return fencedDrainGeneration;
}
GETTER(GetSubmittedFrames,submittedPairs,uint64_t)
EXPORT int GetSubmitError(int eye) { std::lock_guard<std::mutex> lock(stateMutex); return eye==0 ? diag.leftSubmitError : diag.rightSubmitError; }
EXPORT int GetRenderStage() { return renderStage.load(); }
EXPORT int GetMirrorStatus() { return mirrorStatus.load(); }
static uint64_t nextTicket=0, pendingTicket=0, mirrorGeneration=0, mirrorFrame=0;
EXPORT void RequestStereoMirrorCapture(const char* left, const char* right) {
    std::lock_guard<std::mutex> lock(mirrorMutex);
    if(pendingTicket) return;
    mirrorPath=left ? left : "";
    rightMirrorPath=right ? right : "";
}
EXPORT void RequestMirrorCapture(const char* path) { RequestStereoMirrorCapture(path,nullptr); }
// Only CPU-owned data crosses from the render event to the evidence worker.
struct Bitmap {
    std::string path;
    D3D11_TEXTURE2D_DESC desc{};
    std::vector<uint32_t> pixels;
    int Write() const {
        const auto& d=desc;
        FILE* metadata=nullptr;
        if(!fopen_s(&metadata,(path+".txt").c_str(),"w")) {
            fprintf(metadata,"width=%u height=%u format=%u arraySize=%u mipLevels=%u sampleCount=%u\n",
                d.Width,d.Height,d.Format,d.ArraySize,d.MipLevels,d.SampleDesc.Count);
            fclose(metadata);
        }
        FILE* file=nullptr;
        if(fopen_s(&file,path.c_str(),"wb")) return -4;
        BITMAPFILEHEADER fh{}; BITMAPINFOHEADER ih{};
        fh.bfType=0x4d42; fh.bfOffBits=sizeof(fh)+sizeof(ih); fh.bfSize=fh.bfOffBits+d.Width*d.Height*4;
        ih.biSize=sizeof(ih); ih.biWidth=d.Width; ih.biHeight=-(LONG)d.Height;
        ih.biPlanes=1; ih.biBitCount=32; ih.biCompression=BI_RGB;
        bool ok=fwrite(&fh,sizeof(fh),1,file)==1 && fwrite(&ih,sizeof(ih),1,file)==1 &&
            fwrite(pixels.data(),sizeof(uint32_t),pixels.size(),file)==pixels.size();
        return fclose(file)==0 && ok ? 0 : -4;
    }
};
using BitmapBatch=std::vector<Bitmap>;
static int ReadTexture(ID3D11Device* device,ID3D11Texture2D* source,const std::string& path,BitmapBatch& batch) {
    D3D11_TEXTURE2D_DESC desc; source->GetDesc(&desc);
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
    if(desc.Width<64 || desc.Height<64 || uint64_t(desc.Width)*desc.Height>((32u<<20)-64u)/4u)
        return BridgeInvalidTextures;
#endif
    bool rgba=desc.Format==DXGI_FORMAT_R8G8B8A8_TYPELESS || desc.Format==DXGI_FORMAT_R8G8B8A8_UNORM || desc.Format==DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    bool bgra=desc.Format==DXGI_FORMAT_B8G8R8A8_TYPELESS || desc.Format==DXGI_FORMAT_B8G8R8A8_UNORM || desc.Format==DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
    if(!rgba && !bgra) return -(int)desc.Format-1000;
    try {
        batch.emplace_back();
        batch.back().path=path;
        batch.back().desc=desc;
        batch.back().pixels.resize(size_t(desc.Width)*desc.Height);
    } catch(...) { return -6; }
    desc.Usage=D3D11_USAGE_STAGING; desc.BindFlags=0; desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ; desc.MiscFlags=0;
    ID3D11Texture2D* staging=nullptr;
    if(FAILED(device->CreateTexture2D(&desc,nullptr,&staging))) return -6;
    ID3D11DeviceContext* context=nullptr; device->GetImmediateContext(&context);
    context->CopyResource(staging,source);
#ifdef UGEVR_NATIVE_CONTRACT_TEST
    ++testReadbacks;
#endif
    D3D11_MAPPED_SUBRESOURCE mapped;
    HRESULT result=context->Map(staging,0,D3D11_MAP_READ,0,&mapped);
    if(SUCCEEDED(result)) {
        auto* dst=batch.back().pixels.data();
        for(UINT y=0;y<desc.Height;++y) {
            const auto* row=reinterpret_cast<const uint32_t*>(static_cast<const BYTE*>(mapped.pData)+size_t(y)*mapped.RowPitch);
            for(UINT x=0;x<desc.Width;++x) {
                const uint32_t p=row[x];
                const uint32_t bgr=rgba ? ((p&0xffu)<<16)|(p&0xff00u)|((p>>16)&0xffu) : p;
                *dst++=bgr|0xff000000u;
            }
        }
        context->Unmap(staging,0);
    }
    staging->Release();
    context->Release();
    return SUCCEEDED(result) ? 0 : -5;
}

static std::condition_variable mirrorReady;
static bool staged=false;
static BitmapBatch stagedImages;
static int stagedResult;
EXPORT uint64_t BeginDeferredMirrorCapture(const char* left,const char* right,uint64_t generation,uint64_t frame) {
    std::lock_guard<std::mutex> lock(mirrorMutex);
    if(pendingTicket || !mirrorPath.empty() || !left || !*left) return 0;
    mirrorPath=left;
    rightMirrorPath=right ? right : "";
    mirrorGeneration=generation;
    mirrorFrame=frame;
    staged=false;
    mirrorStatus=BridgeNotReady;
    return pendingTicket=++nextTicket;
}
static int WriteBatch(const BitmapBatch& batch) {
    try {
        for(const auto& image:batch) if(image.Write()) return -4;
        return 0;
    } catch(...) { return -4; }
}
static void FinishMirror(uint64_t ticket,int result,BitmapBatch& batch) {
    // Legacy direct requests retain synchronous completion.
    if(!ticket) { mirrorStatus=result ? result : WriteBatch(batch); return; }
    std::lock_guard<std::mutex> lock(mirrorMutex);
    if(ticket!=pendingTicket) return;
    stagedImages.swap(batch);
    stagedResult=result;
    staged=true;
    mirrorReady.notify_one();
}
EXPORT int WriteDeferredMirrorCapture(uint64_t ticket) {
    BitmapBatch batch;
    std::unique_lock<std::mutex> lock(mirrorMutex);
    if(!ticket || ticket!=pendingTicket) return BridgeNotReady;
    bool ready=mirrorReady.wait_for(lock,std::chrono::seconds(3),[ticket]{return staged || pendingTicket!=ticket;});
    if(ticket!=pendingTicket) return BridgeNotReady;
    if(!ready) { mirrorPath.clear(); rightMirrorPath.clear(); }
    pendingTicket=0;
    batch.swap(stagedImages);
    int result=ready ? stagedResult : BridgeNotReady;
    lock.unlock();
    if(!result) result=WriteBatch(batch);
    mirrorStatus=result;
    return result;
}
#ifdef UGEVR_NATIVE_CONTRACT_TEST
EXPORT int TestStageTexture(ID3D11Device* device,ID3D11Texture2D* texture,uint64_t ticket) {
    BitmapBatch batch;
    std::string path;
    { std::lock_guard<std::mutex> lock(mirrorMutex); path.swap(mirrorPath); }
    int result=ReadTexture(device,texture,path,batch);
    FinishMirror(ticket,result,batch);
    return result;
}
#elif !defined(UGEVR_IL2CPP_OPENVR_FIXTURE)
static int SaveMirror(Runtime& runtime,ID3D11Device* device,vr::EVREye eye,const std::string& path,BitmapBatch& batch) {
    ID3D11ShaderResourceView* view=nullptr;
    auto error=runtime.compositor->GetMirrorTextureD3D11(eye,device,(void**)&view);
    if(error!=vr::VRCompositorError_None || !view) return error ? (int)error : BridgeNotReady;
    ID3D11Resource* resource=nullptr; view->GetResource(&resource);
    ID3D11Texture2D* source=nullptr;
    if(resource) { resource->QueryInterface(__uuidof(ID3D11Texture2D),(void**)&source); resource->Release(); }
    int result=source ? ReadTexture(device,source,path,batch) : BridgeInvalidTextures;
    if(source) source->Release();
    runtime.compositor->ReleaseMirrorTextureD3D11(view);
    return result;
}
#endif
#if defined(UGEVR_IL2CPP_OPENVR_FIXTURE) && !defined(UGEVR_NATIVE_CONTRACT_TEST)
static uint32_t FixturePresent(vr::IVRCompositor& compositor,bool presented=true) {
    const auto pid=GetCurrentProcessId();
    if(!compositor.CanRenderScene() || compositor.GetCurrentSceneFocusProcess()!=pid ||
       compositor.GetLastFrameRenderer()!=pid) return 0;
    vr::Compositor_FrameTiming timing{};
    timing.m_nSize=sizeof(timing);
    return compositor.GetFrameTiming(&timing) && (!presented || timing.m_nNumFramePresents) ? timing.m_nFrameIndex : 0;
}
static FixtureEyeCode FixtureCode(const Bitmap& image) {
    return ReadFixtureEyeCode(image.pixels.data(),image.desc.Width,image.desc.Height);
}
struct FixtureStagedEye {
    vr::IVRCompositor& compositor;
    ID3D11ShaderResourceView* view{};
    ID3D11Texture2D* source{};
    ID3D11Texture2D* staging{};
    D3D11_TEXTURE2D_DESC desc{};
    bool rgba{};

    ~FixtureStagedEye() {
        if(g_processTerminating.load(std::memory_order_acquire)) return;
        if(staging) staging->Release();
        if(source) source->Release();
        if(view) compositor.ReleaseMirrorTextureD3D11(view);
    }

    int Prepare(ID3D11Device* device,vr::EVREye eye) {
        auto error=compositor.GetMirrorTextureD3D11(eye,device,(void**)&view);
        if(error!=vr::VRCompositorError_None || !view) return error ? (int)error : BridgeNotReady;
        ID3D11Resource* resource=nullptr;
        view->GetResource(&resource);
        if(!resource) return BridgeInvalidTextures;
        const HRESULT typed=resource->QueryInterface(__uuidof(ID3D11Texture2D),(void**)&source);
        resource->Release();
        if(FAILED(typed) || !source) return BridgeInvalidTextures;
        ID3D11Device* owner=nullptr;
        source->GetDevice(&owner);
        const bool sameDevice=owner==device;
        if(owner) owner->Release();
        source->GetDesc(&desc);
        if(!sameDevice || desc.Width<64 || desc.Height<64 || desc.ArraySize!=1 || desc.MipLevels!=1 ||
           desc.SampleDesc.Count!=1 || uint64_t(desc.Width)*desc.Height>((32u<<20)-64u)/4u)
            return BridgeInvalidTextures;
        rgba=desc.Format==DXGI_FORMAT_R8G8B8A8_TYPELESS || desc.Format==DXGI_FORMAT_R8G8B8A8_UNORM ||
             desc.Format==DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        const bool bgra=desc.Format==DXGI_FORMAT_B8G8R8A8_TYPELESS || desc.Format==DXGI_FORMAT_B8G8R8A8_UNORM ||
                        desc.Format==DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
        if(!rgba && !bgra) return BridgeInvalidTextures;
        auto readable=desc;
        readable.Usage=D3D11_USAGE_STAGING;
        readable.BindFlags=0;
        readable.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        readable.MiscFlags=0;
        return SUCCEEDED(device->CreateTexture2D(&readable,nullptr,&staging)) && staging ? 0 : BridgeInvalidTextures;
    }

    int ReadCompleted(ID3D11DeviceContext& context,const std::string& path,BitmapBatch& batch) const {
        Bitmap image;
        try {
            image.path=path;
            image.desc=desc;
            image.pixels.resize(size_t(desc.Width)*desc.Height);
        } catch(...) { return -6; }
        D3D11_MAPPED_SUBRESOURCE mapped{};
        // The query already completed. A blocking map here would hide an
        // unexpected staging ownership or ordering error.
        if(FAILED(context.Map(staging,0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped))) return -5;
        const bool readable=mapped.pData && mapped.RowPitch>=uint64_t(desc.Width)*4;
        if(readable) {
            auto* output=image.pixels.data();
            for(UINT y=0;y<desc.Height;++y) {
                const auto* row=reinterpret_cast<const uint32_t*>(static_cast<const BYTE*>(mapped.pData)+size_t(y)*mapped.RowPitch);
                for(UINT x=0;x<desc.Width;++x) {
                    const uint32_t p=row[x];
                    const uint32_t bgr=rgba ? ((p&0xffu)<<16)|(p&0xff00u)|((p>>16)&0xffu) : p;
                    *output++=bgr|0xff000000u;
                }
            }
        }
        context.Unmap(staging,0);
        if(!readable) return -5;
        try { batch.push_back(std::move(image)); } catch(...) { return -6; }
        return 0;
    }
};

struct FixtureMirrorCopies {
    FixtureStagedEye left,right;
    ID3D11DeviceContext* context{};
    ID3D11Query* completion{};
    const uint64_t ticket;

    FixtureMirrorCopies(vr::IVRCompositor& compositor,uint64_t value):
        left{compositor},right{compositor},ticket(value) {}
    ~FixtureMirrorCopies() {
        if(g_processTerminating.load(std::memory_order_acquire)) return;
        if(completion) completion->Release();
        if(context) context->Release();
    }
    int Prepare(ID3D11Device* device) {
        int result=left.Prepare(device,vr::Eye_Left);
        if(!result) result=right.Prepare(device,vr::Eye_Right);
        if(result) return result;
        if(left.source==right.source || left.desc.Width!=right.desc.Width || left.desc.Height!=right.desc.Height)
            return BridgeInvalidTextures;
        device->GetImmediateContext(&context);
        D3D11_QUERY_DESC eventQuery{D3D11_QUERY_EVENT,0};
        return context && SUCCEEDED(device->CreateQuery(&eventQuery,&completion)) && completion ? 0 : BridgeInvalidTextures;
    }
    void Queue() {
        context->CopyResource(left.staging,left.source);
        context->CopyResource(right.staging,right.source);
        context->End(completion);
        context->Flush();
    }
    HRESULT Poll() const {
        BOOL complete=FALSE;
        auto result=context->GetData(completion,&complete,sizeof(complete),D3D11_ASYNC_GETDATA_DONOTFLUSH);
        return result==S_OK && !complete ? S_FALSE : result;
    }
};

// A timed out query does not authorize releasing an OpenVR mirror view.
// Only a later render-thread poll of its original event can release it.
static std::unique_ptr<FixtureMirrorCopies> fixturePendingCopies;
static void ReconcileFixtureCopies() {
    if(fixturePendingCopies && fixturePendingCopies->Poll()==S_OK) {
        const auto ticket=fixturePendingCopies->ticket;
        fixturePendingCopies.reset();
        fixtureReleasedCopyTicket=ticket;
    }
}
static int CaptureFixtureMirror(Runtime& runtime,ID3D11Device* device,const std::string& left,
                                const std::string& right,uint64_t ticket,BitmapBatch& batch) {
    if(!ticket || right.empty() || !runtime.compositor) return BridgeNotReady;
    fixtureMirrorTicket=ticket;
    for(auto& value:fixtureMirrorValues) value=0;
    int result=ReadTexture(device,textures[0],left+"-submitted.bmp",batch);
    if(!result) result=ReadTexture(device,textures[1],right+"-submitted.bmp",batch);
    if(result) return result;
    auto sourceLeft=FixtureCode(batch[0]), sourceRight=FixtureCode(batch[1]);
    fixtureMirrorValues[2]=sourceLeft.green;
    fixtureMirrorValues[3]=sourceRight.green;
    if(!FixtureEyePair(sourceLeft,sourceRight)) return FixtureMirrorInvalid;
    if(fixturePendingCopies) return FixtureMirrorCopiesHeld;
    std::unique_ptr<FixtureMirrorCopies> pair;
    try { pair=std::make_unique<FixtureMirrorCopies>(*runtime.compositor,ticket); } catch(...) { return -6; }
    result=pair->Prepare(device);
    if(result) return result;
    const auto before=FixturePresent(*runtime.compositor);
    if(before<=fixtureMirrorLastPresent) return FixtureMirrorNoPresent;
    fixtureMirrorLastPresent=before;
    fixtureMirrorValues[0]=before;
    const auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(25);
    pair->Queue();
    HRESULT completed=pair->Poll();
    while(completed==S_FALSE && std::chrono::steady_clock::now()<deadline) {
        SwitchToThread();
        completed=pair->Poll();
    }
    if(completed!=S_OK) {
        fixturePendingCopies=std::move(pair);
        return FixtureMirrorCopiesHeld;
    }
    // Read the focused presentation before mapping or converting either eye.
    fixtureMirrorValues[1]=FixturePresent(*runtime.compositor);
    fixtureMirrorValues[6]=1;
    if(std::chrono::steady_clock::now()>=deadline) return FixtureMirrorLateCompletion;
    result=pair->left.ReadCompleted(*pair->context,left,batch);
    if(!result) result=pair->right.ReadCompleted(*pair->context,right,batch);
    pair.reset();
    if(result) return result;
    auto mirrorLeft=FixtureCode(batch[2]), mirrorRight=FixtureCode(batch[3]);
    fixtureMirrorValues[4]=mirrorLeft.green;
    fixtureMirrorValues[5]=mirrorRight.green;

    // A shader, driver or producer rewrite must not qualify under these
    // texture identities. Re-read the held inputs after both mirror copies.
    BitmapBatch originalAfter;
    result=ReadTexture(device,textures[0],"",originalAfter);
    if(!result) result=ReadTexture(device,textures[1],"",originalAfter);
    if(result) return result;
    if(batch[0].pixels!=originalAfter[0].pixels || batch[1].pixels!=originalAfter[1].pixels)
        return FixtureMirrorInvalid;
    if(fixtureMirrorValues[1]!=before) return FixtureMirrorChangedPresent;
    return FixtureMirrorMatches(sourceLeft,sourceRight,mirrorLeft,mirrorRight)
        ? BridgeOk : FixtureMirrorWrongCode;
}
#endif
static void CaptureMirror(Runtime& runtime) {
    std::string path,right; uint64_t ticket; BitmapBatch batch;
    {
        std::lock_guard<std::mutex> lock(mirrorMutex);
        ticket=pendingTicket;
        if(ticket && (mirrorGeneration!=diag.generation || mirrorFrame!=diag.frame)) return;
        path.swap(mirrorPath);
        right.swap(rightMirrorPath);
    }
    if(path.empty()) return;
    if(!textures[0] || !textures[1] || diag.status!=BridgeOk || !diag.submittedPairs ||
        diag.completedSubmitGeneration!=diag.generation || diag.completedSubmitFrame!=diag.frame ||
        waitedRevision!=diag.textureRevision || diag.leftSubmitError || diag.rightSubmitError) {
        FinishMirror(ticket,BridgeNotReady,batch); return;
    }
#ifdef UGEVR_NATIVE_CONTRACT_TEST
    FinishMirror(ticket,BridgeRuntimeUnavailable,batch);
#else
    ID3D11Device* device=nullptr; textures[0]->GetDevice(&device);
    if(!device) { FinishMirror(ticket,BridgeInvalidTextures,batch); return; }
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
    int saved=CaptureFixtureMirror(runtime,device,path,right,ticket,batch);
#else
    int saved=ReadTexture(device,textures[0],path+"-submitted.bmp",batch);
    if(!saved && !right.empty()) saved=ReadTexture(device,textures[1],right+"-submitted.bmp",batch);
    if(!saved) saved=SaveMirror(runtime,device,vr::Eye_Left,path,batch);
    if(!saved && !right.empty()) saved=SaveMirror(runtime,device,vr::Eye_Right,right,batch);
#endif
    device->Release();
    FinishMirror(ticket,saved,batch);
#endif
}
#ifdef UGEVR_LEGACY_RENDER_EVENTS
static void RenderEventLocked(int eventId, std::unique_lock<std::mutex>& lock) {
#else
static void __stdcall RenderEvent(int eventId) {
    std::unique_lock<std::mutex> lock(stateMutex);
#endif
#if defined(UGEVR_IL2CPP_OPENVR_FIXTURE) && !defined(UGEVR_NATIVE_CONTRACT_TEST)
    constexpr int finalEvent=5;
#elif defined(UGEVR_IL2CPP_OPENVR_FIXTURE)
    constexpr int finalEvent=4;
#else
    const bool prefetch=eventId==SubmitAndWaitForNextPose;
    if(prefetch) eventId=1;
    constexpr int finalEvent=3;
#endif
    if(eventId<0 || eventId>finalEvent) { Reject(BridgeUnknownEvent); return; }
    const DWORD thread=GetCurrentThreadId();
    if(renderThread && renderThread!=thread) { Reject(BridgeWrongRenderThread); return; }
    renderThread=thread;
#if defined(UGEVR_IL2CPP_OPENVR_FIXTURE) && !defined(UGEVR_NATIVE_CONTRACT_TEST)
    if(eventId==5) { ReconcileFixtureCopies(); return; }
    if(eventId==3) { ReconcileFixtureCopies(); }
    if(fixturePendingCopies) { Reject(BridgeNotReady); return; }
#endif
    if(eventId==3) {
        // Wait for queued GPU work referencing active or retired eye textures to
        // complete BEFORE releasing COM references or publishing BridgeDrained.
        ID3D11Texture2D* fenceSample=textures[0] ? textures[0] : (textures[1] ? textures[1] : (!retired.empty() ? retired.back() : nullptr));
        const auto drainingGeneration=diag.generation;
        bool fenced=false;
        if(fenceSample) {
            fenceSample->AddRef();
            lock.unlock();
            fenced=WaitForD3D11GpuIdle(fenceSample, 250u);
            lock.lock();
            fenceSample->Release();
        }
#ifndef UGEVR_IL2CPP_OPENVR_FIXTURE
        PresentHook().OnDrain();
#endif
        handoff={};
        eyeTiming.Drain();
        ugevr::ResetHiddenAreaDepth();
        ugevr::ResetSpatialUpscaler();
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
        fixtureHandoffAvailable=false;
#endif
        ReleaseRetired();
        for(auto*& texture:textures) { if(texture) texture->Release(); texture=nullptr; }
        if(hudOverlayTexture) { hudOverlayTexture->Release(); hudOverlayTexture=nullptr; }
        hudOverlayHandle=0; hudOverlayDirty=false; hudOverlayLastError.store(0, std::memory_order_release); eyeTopDown=false;
        eyeBoundsU=1.0f; eyeBoundsV=1.0f;
        validatedTextureRevision=0; validatedTextureOk=false;
        ++diag.textureRevision; poseReady=false; requestedValid=false;
        fencedDrainGeneration=fenced && drainingGeneration==diag.generation ? drainingGeneration : 0;
        diag.completedDrainGeneration=diag.generation; diag.status=BridgeDrained;
        poseCompletion.notify_all();
        {
            std::lock_guard<std::mutex> mirrorLock(mirrorMutex);
            mirrorPath.clear();
            rightMirrorPath.clear();
            if(pendingTicket && !staged) {
                stagedImages.clear();
                stagedResult=BridgeDrained;
                staged=true;
                mirrorReady.notify_all();
            }
        }
        renderStage=30; return;
    }
    ReleaseRetired();
    struct Completion {
        int event; uint64_t generation, frame;
        void PublishSubmit() {
            diag.completedSubmitGeneration=generation; diag.completedSubmitFrame=frame;
            event=-1;
        }
        ~Completion() {
            if(event==0) {
                diag.completedPoseGeneration=generation; diag.completedPoseFrame=frame;
                poseCompletion.notify_all();
            }
            if(event==1) PublishSubmit();
        }
    } completion{eventId,diag.generation,diag.frame};
    if(eventId==1) {
        diag.leftSubmitError=diag.rightSubmitError=BridgeNotReady;
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
        fixtureSubmitPresent=0;
#endif
    }
    if(eventId==0) {
        if(eyeTiming.next) eyeTiming.Collect();
        // Legacy callers retain their original signatures but must set frame
        // identity through the additive API to receive verified transport.
        diag.poseWaitError=BridgeNotReady;
    }
    if(!requestedValid) { Reject(BridgeStaleFrame); return; }
    Runtime runtime;
    if(!runtime.Available()) {
        if(eventId==0) diag.poseWaitError=BridgeRuntimeUnavailable;
        Reject(BridgeRuntimeUnavailable); poseReady=false; return;
    }
    if(eventId==0) {
        poseReady=false;
        PresentHook().ClearPendingHandoff();
        if(lastWaitGeneration==diag.generation && lastWaitFrame>=diag.frame) { Reject(BridgeDuplicateFrame); return; }
        ID3D11Device* device=nullptr;
        if(!ValidTextures(&device)) { Reject(BridgeInvalidTextures); return; }
        struct DeviceGuard {
            ID3D11Device* ptr;
            ~DeviceGuard() { if(ptr) ptr->Release(); }
        } deviceGuard{device};
        auto removed=device->GetDeviceRemovedReason();
        if(FAILED(removed)) { Reject(BridgeDeviceRemoved); return; }
        const uint64_t generation=diag.generation, frame=diag.frame, revision=diag.textureRevision;
        lastWaitGeneration=generation; lastWaitFrame=frame;
        vr::TrackedDevicePose_t hmdPose{};
        renderStage=10;
        // Do not hold the producer mutex during the runtime pacing call. Updates
        // invalidate this result, and COM refs remain owned until a render event.
        int error=0;
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
        fixturePoseReused=fixtureHandoffAvailable && fixtureHandoffGeneration==generation &&
                          fixtureHandoffFrame+1==frame;
        fixtureHandoffAvailable=false;
        if(fixturePoseReused) hmdPose=fixtureHandoffPose;
        else
#endif
        {
            lock.unlock(); error=runtime.Wait(&hmdPose); lock.lock();
        }
        diag.poseWaitError=error;
        renderStage=11;
        if(generation!=diag.generation || frame!=diag.frame || revision!=diag.textureRevision || !requestedValid) { Reject(BridgeStaleFrame); return; }
        const int status=PoseStatus(error,hmdPose);
        if(status!=BridgeOk) { Reject(status); return; }
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
        waitedGeneration=generation; waitedFrame=frame; waitedRevision=revision;
        for(unsigned i=0;i<12;++i) fixturePose[i]=hmdPose.mDeviceToAbsoluteTracking.m[i/4][i%4];
#else
        const bool delayInstall=
#ifdef UGEVR_NATIVE_CONTRACT_TEST
            testDelayHookInstall.exchange(false, std::memory_order_acq_rel);
#else
            false;
#endif
        if(PresentHook().NeedsInstall(PresentHookAutoDiscover) || delayInstall) {
            lock.unlock();
#ifdef UGEVR_NATIVE_CONTRACT_TEST
            if(delayInstall) {
                SetEvent(testHookInstallEntered);
                WaitForSingleObject(testHookInstallRelease, INFINITE);
            }
#endif
            PresentHook().EnsureInstalledAndActive(device, thread, PresentHookAutoDiscover);
            lock.lock();
            if(generation!=diag.generation || frame!=diag.frame || revision!=diag.textureRevision || !requestedValid) {
                Reject(BridgeStaleFrame); return;
            }
        } else {
            PresentHook().ActivateIfInstalled(device, thread);
        }
        waitedGeneration=generation; waitedFrame=frame; waitedRevision=revision;
#endif
        poseReady=true; diag.status=BridgeOk; return;
    }
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
    if(eventId==4) {
        const auto generation=diag.generation, frame=diag.frame, revision=diag.textureRevision;
        if(diag.completedSubmitGeneration!=generation || diag.completedSubmitFrame!=frame ||
           diag.status!=BridgeOk || diag.leftSubmitError || diag.rightSubmitError ||
           (fixtureHandoffGeneration==generation && fixtureHandoffFrame==frame)) {
            Reject(BridgeStaleFrame); return;
        }
        // Yield the previous presentation after the owner-thread pacing gate.
        // The returned pose is reserved for the exact next scored pair.
        vr::TrackedDevicePose_t hmdPose{};
        lock.unlock();
        const int result=runtime.Wait(&hmdPose);
        lock.lock();
        if(diag.generation!=generation || diag.frame!=frame || diag.textureRevision!=revision || !requestedValid) {
            Reject(BridgeStaleFrame); return;
        }
        fixtureHandoffGeneration=generation;
        fixtureHandoffFrame=frame;
        fixtureHandoffError=result;
        fixtureHandoffAvailable=result==0;
        if(fixtureHandoffAvailable) fixtureHandoffPose=hmdPose;
        if(result!=0) Reject(result);
        return;
    }
    if(eventId==2 && (fixtureHandoffGeneration!=diag.generation || fixtureHandoffFrame!=diag.frame ||
                      fixtureHandoffError!=0)) { Reject(BridgeStaleFrame); return; }
#endif
    if(eventId==2) { CaptureMirror(runtime); return; }
#ifndef UGEVR_IL2CPP_OPENVR_FIXTURE
    if(prefetch && diag.frame==UINT64_MAX) { Reject(BridgeStaleFrame); return; }
#endif
    if(!poseReady || waitedGeneration!=diag.generation || waitedFrame!=diag.frame || waitedRevision!=diag.textureRevision) { Reject(BridgeStaleFrame); return; }
    // Consume even a partially failed pair. Retrying one eye under this pose
    // could produce an AlreadySubmitted result or a temporally mixed pair.
    poseReady=false;
    if(ugevr::ConsumeSpatialUpscalePairFailure()) {
        PresentHook().ClearPendingHandoff();
        diag.leftSubmitError=0;
        diag.rightSubmitError=0;
        Reject(BridgeSpatialUpscaleFailed);
        return;
    }
    ID3D11Device* device=nullptr;
    if(!ValidTextures(&device)) { Reject(BridgeInvalidTextures); return; }
    if(FAILED(device->GetDeviceRemovedReason())) { device->Release(); Reject(BridgeDeviceRemoved); return; }
    ID3D11DeviceContext* context=nullptr; device->GetImmediateContext(&context);
    if(!context) { device->Release(); Reject(BridgeInvalidTextures); return; }
    renderStage=1;
    // Submit the original eye resources. Only an explicit mirror capture stages pixels.
    const uint64_t generation=diag.generation, frame=diag.frame, revision=diag.textureRevision;
    auto* left=textures[0]; auto* right=textures[1];
    bool submitTopDown=eyeTopDown;
    float submitBoundsU=eyeBoundsU, submitBoundsV=eyeBoundsV;
    uint64_t hudHandle=0;
    ID3D11Texture2D* hudTex=nullptr;
    if(hudOverlayDirty && hudOverlayHandle && hudOverlayTexture) {
        hudHandle=hudOverlayHandle;
        hudTex=hudOverlayTexture;
        hudOverlayDirty=false;
    }
    // Setters retain replaced references in retired until this render callback
    // returns. Releasing the mutex keeps status/stop polling responsive even if
    // a foreign runtime Submit blocks. There is no safe forced DLL unload.
    PresentHook().ClearPendingHandoff();
    lock.unlock();
#ifndef UGEVR_IL2CPP_OPENVR_FIXTURE
    PresentHook().EnsureInstalledAndActive(device, thread, PresentHookAutoDiscover);
#endif
    // Publish Unity's queued writes before the compositor can read either eye.
    context->Flush(); renderStage=2;
    int leftResult=runtime.Submit(vr::Eye_Left,left,submitTopDown,submitBoundsU,submitBoundsV); renderStage=3;
    int rightResult=runtime.Submit(vr::Eye_Right,right,submitTopDown,submitBoundsU,submitBoundsV); renderStage=4;
#if !defined(UGEVR_NATIVE_CONTRACT_TEST) && !defined(UGEVR_IL2CPP_OPENVR_FIXTURE)
    if(hudHandle && hudTex) {
        if(auto* ov=vr::VROverlay()) {
            vr::Texture_t hudValue{hudTex,vr::TextureType_DirectX,vr::ColorSpace_Gamma};
            hudOverlayLastError.store(static_cast<int>(ov->SetOverlayTexture(hudHandle,&hudValue)), std::memory_order_release);
        } else {
            hudOverlayLastError.store(static_cast<int>(vr::VROverlayError_UnknownOverlay), std::memory_order_release);
        }
    }
#endif
#if defined(UGEVR_IL2CPP_OPENVR_FIXTURE) && !defined(UGEVR_NATIVE_CONTRACT_TEST)
    const uint32_t submitPresent=!leftResult && !rightResult ? FixturePresent(*runtime.compositor,false) : 0;
#endif
    // Submit and overlay updates can enqueue more work on this context. Dispatch
    // it before another wait or handoff. Neither flush replaces the drain fence.
    // Desktop Present has not run yet. Non-prefetched submits queue
    // PostPresentHandoff to run on the D3D11 Present hook strictly after
    // origPresent returns; prefetched submits invoke WaitGetPoses below.
    context->Flush(); context->Release(); device->Release(); renderStage=5;
    lock.lock();
    diag.leftSubmitError=leftResult; diag.rightSubmitError=rightResult;
#if defined(UGEVR_IL2CPP_OPENVR_FIXTURE) && !defined(UGEVR_NATIVE_CONTRACT_TEST)
    fixtureSubmitPresent=submitPresent;
#endif
    diag.status=leftResult ? leftResult : rightResult;
    if(diag.status==BridgeOk) ++diag.submittedPairs;
    else ++diag.rejectedEvents;
    if(generation!=diag.generation || frame!=diag.frame || revision!=diag.textureRevision || !requestedValid) Reject(BridgeStaleFrame);
    if(eyeTiming.Complete() && eyeTiming.generation==generation && eyeTiming.frame==frame &&
       eyeTiming.revision==revision && diag.status==BridgeOk) eyeTiming.submitted=true;
#ifndef UGEVR_IL2CPP_OPENVR_FIXTURE
    if(!prefetch) {
        if(diag.status==BridgeOk) PresentHook().QueuePostPresentHandoff();
        else PresentHook().ClearPendingHandoff();
        return;
    }
    PresentHook().ClearPendingHandoff();
    if(diag.status!=BridgeOk) return;
    // Publish the submit separately. The next wait cannot overwrite its status.
    completion.PublishSubmit();
    if(eyeTiming.next) eyeTiming.Collect();
    lastWaitGeneration=generation; lastWaitFrame=frame+1;
    handoff={generation,frame+1,revision};
    vr::TrackedDevicePose_t pose{};
    renderStage=10;
    lock.unlock();
    const int error=runtime.Wait(&pose);
    lock.lock();
    renderStage=11;
    if(handoff.generation!=generation || handoff.frame!=frame+1 || handoff.revision!=revision) return;
    handoff.error=error;
    handoff.status=PoseStatus(error,pose);
    handoff.complete=true;
    poseCompletion.notify_all();
#endif
}
#ifdef UGEVR_LEGACY_RENDER_EVENTS
#include "LegacyRenderEvents.inl"
#else
EXPORT void* GetRenderEventFunc() { return (void*)&RenderEvent; }
#endif
