#include "../../src/OpenVRD3D12Mirror.h"
#include "../../src/OpenVRD3D12SceneInteraction.h"
#include "BrokerSession.h"
#include <cstring>
#include <cwchar>

using namespace ugevr::d3d12;

namespace {
std::atomic<vr::IVRCompositor*> explicitTimingRuntime{};
std::atomic<uint64_t> explicitTimingFrame{}, handedOffFrame{};
std::atomic<int> explicitTimingCode{-1};
constexpr wchar_t loaderPath[] =
    LR"(X:\UGEVR\private-runtime-candidates\SteamVR-il2cpp-provider-free\bin\win64\openvr_api.dll)";
constexpr char serial[] = "unityvr-diagnostic-simulated-hmd-001";
constexpr char appKey[] = "system.generated.d3d12openvrfixture.exe";

struct Scene {
    bool attempted{}, initCalled{}, entered{}, closing{}, copyQueued{}, captureTerminal{}, baselineRead{};
    DWORD issuer{};
    HANDLE file{INVALID_HANDLE_VALUE};
    HMODULE loader{};
    uint32_t token{}, baseline{};
    decltype(&vr::VR_GetInitToken) readToken{};
    decltype(&vr::VR_ShutdownInternal) shutdown{};
    vr::IVRCompositor* compositor{};
    vr::IVRSystem* system{};
    BrokerSession brokerSession{};
    uint32_t brokerPid{};
    SceneInteraction interaction;
    float lastHeadX{};
    OpenVRD3D12Mirror mirror;
    OpenVRD3D12Mirror::Evidence evidence{};
};

// Keep unresolved runtime and mirror state alive through process teardown.
Scene& State() {
    static auto* state = new Scene;
    return *state;
}

template<class Function>
Function Symbol(HMODULE module, const char* name) noexcept {
    return reinterpret_cast<Function>(GetProcAddress(module, name));
}

bool ClientCurrent(const Scene& state) noexcept {
    return state.entered && !state.closing && state.token && state.readToken() == state.token;
}

bool BrokerCurrent(const Scene& state, vr::IVRSystem* system) noexcept {
    return system && state.brokerSession.MatchesCurrent(*system, state.brokerPid,
        [&state] { return ClientCurrent(state); });
}

bool Current(const Scene& state) noexcept {
    return state.brokerPid ? BrokerCurrent(state, state.system) : ClientCurrent(state);
}

bool OnIssuer(const Scene& state) noexcept {
    return state.issuer == GetCurrentThreadId();
}


}

bool SceneUsesExplicitTiming(vr::IVRCompositor* compositor) noexcept {
    return compositor && explicitTimingRuntime.load(std::memory_order_acquire) == compositor;
}

bool SceneAuthenticated() noexcept {
    const auto& state = State();
    return OnIssuer(state) && state.brokerPid && Current(state);
}

void SceneRecordTiming(OpenVRFrame frame, int code) noexcept {
    explicitTimingCode.store(code, std::memory_order_relaxed);
    explicitTimingFrame.store(frame.number, std::memory_order_release);
}

void SceneCompleteExplicitPair(vr::IVRCompositor* runtime, OpenVRFrame frame) noexcept {
    if (!SceneUsesExplicitTiming(runtime) ||
        explicitTimingFrame.load(std::memory_order_acquire) != frame.number ||
        explicitTimingCode.load(std::memory_order_relaxed) != vr::VRCompositorError_None ||
        handedOffFrame.load(std::memory_order_relaxed) >= frame.number) return;
    // Serialized queue issuer, after the last GPU work for this eye pair.
    runtime->PostPresentHandoff();
    handedOffFrame.store(frame.number, std::memory_order_release);
}

#define SCENE extern "C" __declspec(dllexport)

SCENE uint64_t UgevrSceneAdapterLuid(ID3D12Device* device) {
    if (!device) return 0;
    const auto luid = device->GetAdapterLuid();
    return (uint64_t{static_cast<uint32_t>(luid.HighPart)} << 32) | luid.LowPart;
}

SCENE int UgevrSceneEnableExplicitTiming() {
    auto& state = State();
    if (!OnIssuer(state) || !Current(state) || !state.compositor ||
        explicitTimingRuntime.load(std::memory_order_relaxed)) return 0;
    state.compositor->SetExplicitTimingMode(vr::VRCompositorTimingMode_Explicit_ApplicationPerformsPostPresentHandoff);
    explicitTimingRuntime.store(state.compositor, std::memory_order_release);
    return Current(state) ? 1 : 0;
}

SCENE int UgevrSceneTimingReceipt(uint64_t frame, int* code) {
    auto& state = State();
    if (!code || !OnIssuer(state) || !Current(state) ||
        handedOffFrame.load(std::memory_order_acquire) != frame ||
        explicitTimingFrame.load(std::memory_order_acquire) != frame) return 0;
    *code = explicitTimingCode.load(std::memory_order_relaxed);
    return 1;
}

namespace {
void RefuseBroker(Scene& state) noexcept {
    if (!ClientCurrent(state)) return;
    state.closing = true;
    state.shutdown();
    if (state.readToken() != state.token) state.initCalled = state.entered = false;
}

void* OpenScene(const wchar_t* path, const BrokerSession* session, uint32_t brokerPid) {
    auto& state = State();
    if (state.attempted || !path || _wcsicmp(path, loaderPath)) return nullptr;
    state.attempted = true;
    state.issuer = GetCurrentThreadId();
    if (session) {
        state.brokerSession = *session;
        state.brokerPid = brokerPid;
    }
    state.file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                             FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    BY_HANDLE_FILE_INFORMATION info{};
    wchar_t canonical[1024]{};
    if (state.file == INVALID_HANDLE_VALUE || !GetFileInformationByHandle(state.file, &info) ||
        info.nNumberOfLinks != 1 || (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)))
        return nullptr;
    const auto size = GetFinalPathNameByHandleW(state.file, canonical, ARRAYSIZE(canonical), FILE_NAME_NORMALIZED);
    if (size < 4 || size >= ARRAYSIZE(canonical) || std::wcsncmp(canonical, LR"(\\?\)", 4) ||
        _wcsicmp(canonical + 4, loaderPath)) return nullptr;
    state.loader = LoadLibraryExW(loaderPath, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!state.loader) return nullptr;
    const auto loaded = GetModuleFileNameW(state.loader, canonical, ARRAYSIZE(canonical));
    if (!loaded || loaded >= ARRAYSIZE(canonical) || _wcsicmp(canonical, loaderPath)) return nullptr;
    const auto init = Symbol<decltype(&vr::VR_InitInternal2)>(state.loader, "VR_InitInternal2");
    const auto generic = Symbol<decltype(&vr::VR_GetGenericInterface)>(state.loader, "VR_GetGenericInterface");
    state.readToken = Symbol<decltype(state.readToken)>(state.loader, "VR_GetInitToken");
    state.shutdown = Symbol<decltype(state.shutdown)>(state.loader, "VR_ShutdownInternal");
    if (!init || !generic || !state.readToken || !state.shutdown) return nullptr;
    vr::EVRInitError error = vr::VRInitError_Unknown;
    state.initCalled = true;
    state.token = init(&error, vr::VRApplication_Scene, nullptr);
    if (error != vr::VRInitError_None || !state.token || state.readToken() != state.token) return nullptr;
    state.entered = true;
    const auto getInterface = [&](const char* version) -> void* {
        error = vr::VRInitError_Unknown;
        auto* result = generic(version, &error);
        return error == vr::VRInitError_None ? result : nullptr;
    };
    auto* system = static_cast<vr::IVRSystem*>(getInterface(vr::IVRSystem_Version));
    if (session && !BrokerCurrent(state, system)) {
        RefuseBroker(state);
        return nullptr;
    }
    auto* apps = static_cast<vr::IVRApplications*>(getInterface(vr::IVRApplications_Version));
    auto* compositor = static_cast<vr::IVRCompositor*>(getInterface(vr::IVRCompositor_Version));
    char actualSerial[128]{}, actualKey[128]{};
    vr::ETrackedPropertyError property = vr::TrackedProp_Success;
    if (!system || !apps || !compositor ||
        apps->GetApplicationKeyByProcessId(GetCurrentProcessId(), actualKey, sizeof(actualKey)) != vr::VRApplicationError_None ||
        std::memcmp(actualKey, appKey, sizeof(appKey)) ||
        system->GetStringTrackedDeviceProperty(vr::k_unTrackedDeviceIndex_Hmd, vr::Prop_SerialNumber_String,
            actualSerial, sizeof(actualSerial), &property) != sizeof(serial) || property != vr::TrackedProp_Success ||
        std::memcmp(actualSerial, serial, sizeof(serial)) || !ClientCurrent(state)) return nullptr;
    if (session && !BrokerCurrent(state, system)) {
        RefuseBroker(state);
        return nullptr;
    }
    state.system = system;
    state.compositor = compositor;
    return compositor;
}
}

SCENE void* UgevrSceneOpen(const wchar_t* path) {
    return OpenScene(path, nullptr, 0);
}

// The owned controller must supply its sealed broker expectations. This entry
// authenticates the runtime before handing the compositor to the Scene.
SCENE void* UgevrSceneOpenAuthenticated(const wchar_t* path, const char* nonce, uint32_t nonceSize, uint32_t brokerPid) {
    BrokerSession session{};
    if (!nonce || nonceSize != session.nonce.size() || !brokerPid) return nullptr;
    std::memcpy(session.nonce.data(), nonce, session.nonce.size());
    return session.Valid() ? OpenScene(path, &session, brokerPid) : nullptr;
}

SCENE void* UgevrSceneCurrent() {
    const auto& state = State();
    return Current(state) ? state.compositor : nullptr;
}

SCENE int UgevrSceneIdentity(uint32_t* pid, uint64_t* created) {
    const auto& state = State();
    FILETIME creation{}, exit{}, kernel{}, user{};
    if (!pid || !created || !OnIssuer(state) || !Current(state) || !state.compositor ||
        !GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user)) return 0;
    *pid = GetCurrentProcessId();
    *created = (uint64_t{creation.dwHighDateTime} << 32) | creation.dwLowDateTime;
    return 1;
}

SCENE int UgevrSceneReadPrepare(OpenVRD3D12Mirror::PrepareDiagnostic* output) {
    const auto& state = State();
    static_assert(sizeof(OpenVRD3D12Mirror::PrepareDiagnostic) == 76);
    if (!output || !OnIssuer(state)) return 0;
    *output = state.mirror.LastPrepare();
    return 1;
}

SCENE int UgevrScenePaceTimed(double* waitMs) {
    if (waitMs) *waitMs = -1;
    auto& state = State();
    if (!OnIssuer(state) || !Current(state) || !state.compositor) return 0;
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount]{};
    LARGE_INTEGER frequency{}, before{}, after{};
    const bool clock = waitMs && QueryPerformanceFrequency(&frequency) && frequency.QuadPart > 0 &&
        QueryPerformanceCounter(&before);
    const auto result = state.compositor->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
    if (clock && QueryPerformanceCounter(&after) && after.QuadPart >= before.QuadPart)
        *waitMs = double(after.QuadPart - before.QuadPart) * 1000 / double(frequency.QuadPart);
    const auto& pose = poses[vr::k_unTrackedDeviceIndex_Hmd];
    if (result == vr::VRCompositorError_None && pose.bPoseIsValid)
        state.lastHeadX = pose.mDeviceToAbsoluteTracking.m[0][3];
    return result == vr::VRCompositorError_None && pose.bPoseIsValid && pose.bDeviceIsConnected &&
           Current(state) && state.compositor->GetCurrentSceneFocusProcess() == GetCurrentProcessId();
}

SCENE int UgevrScenePace() { return UgevrScenePaceTimed(nullptr); }

struct SceneInputStatus {
    float raw, relative;
    uint32_t pressed, moved, recentered, released;
};

SCENE int UgevrSceneInteraction(SceneInputStatus* output) {
    auto& state = State();
    if (!output || !OnIssuer(state) || !Current(state) || !state.system) return -1;
    if (state.compositor->GetCurrentSceneFocusProcess() != GetCurrentProcessId()) return -2;
    const auto index = state.system->GetTrackedDeviceIndexForControllerRole(vr::TrackedControllerRole_RightHand);
    constexpr char expected[] = "unityvr-diagnostic-right";
    char actual[sizeof(expected)]{};
    vr::ETrackedPropertyError error = vr::TrackedProp_Success;
    vr::VRControllerState_t hand{};
    if (index == vr::k_unTrackedDeviceIndexInvalid) return -3;
    if (state.system->GetStringTrackedDeviceProperty(index, vr::Prop_SerialNumber_String,
            actual, sizeof(actual), &error) != sizeof(expected) ||
        error != vr::TrackedProp_Success || std::memcmp(actual, expected, sizeof(expected))) return -4;
    if (!state.system->GetControllerState(index, &hand, sizeof(hand))) return -5;
    const bool pressed = (hand.ulButtonPressed & vr::ButtonMaskFromId(vr::k_EButton_SteamVR_Trigger)) != 0;
    auto& interaction = state.interaction;
    if (!interaction.Sample(state.lastHeadX, pressed)) return -6;
    sceneVisual.store(interaction.Visual(), std::memory_order_release);
    *output = {interaction.raw, interaction.relative, pressed, interaction.moved,
               interaction.recentered, interaction.released};
    return 1;
}

struct ScenePresentation {
    uint32_t timing, pid, focus, renderer, canRender, index, presents;
    float grid, fade;
    double systemTime;
};
static_assert(sizeof(ScenePresentation) == 48);

struct SceneGpuTiming {
    float preSubmitGpuMs, compositorGpuMs, totalRenderGpuMs, submitCpuMs;
};
struct SceneTimedPresentation {
    ScenePresentation presentation;
    SceneGpuTiming gpu;
};
static_assert(sizeof(SceneTimedPresentation) == 64);

static int ReadScenePresentation(ScenePresentation* output, SceneGpuTiming* gpu) {
    auto& state = State();
    if (!output || !OnIssuer(state) || !Current(state) || !state.compositor) return 0;
    auto& compositor = *state.compositor;
    vr::Compositor_FrameTiming timing{};
    timing.m_nSize = sizeof(timing);
    const auto valid = compositor.GetFrameTiming(&timing);
    *output = {valid ? 1u : 0u, GetCurrentProcessId(), compositor.GetCurrentSceneFocusProcess(),
               compositor.GetLastFrameRenderer(), compositor.CanRenderScene() ? 1u : 0u,
               valid ? timing.m_nFrameIndex : 0u, valid ? timing.m_nNumFramePresents : 0u,
               compositor.GetCurrentGridAlpha(), compositor.GetCurrentFadeColor().a,
               valid ? timing.m_flSystemTimeInSeconds : 0.0};
    if (gpu) *gpu = {valid ? timing.m_flPreSubmitGpuMs : -1.f,
               valid ? timing.m_flCompositorRenderGpuMs : -1.f,
               valid ? timing.m_flTotalRenderGpuMs : -1.f,
               valid ? timing.m_flSubmitFrameMs : -1.f};
    return Current(state);
}

SCENE int UgevrScenePresentation(ScenePresentation* output) {
    return ReadScenePresentation(output, nullptr);
}

SCENE int UgevrScenePresentationTimed(SceneTimedPresentation* output, uint32_t size) {
    if (!output || size != sizeof(SceneTimedPresentation)) return 0;
    return ReadScenePresentation(&output->presentation, &output->gpu);
}

SCENE int UgevrSceneArm(ID3D12Device* device, const OpenVRFrame* frame, uint32_t minimumPresent,
                       uint32_t* baseline) {
    auto& state = State();
    if (!OnIssuer(state) || !Current(state) || !state.compositor || !device || !frame || state.mirror.HasViews())
        return 0;
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) return 0;
    // Only the scored frame may arm, after this process's warmup is
    // actually presented and before the scored request is queued.
    ScenePresentation presentation{};
    if (!baseline || !minimumPresent || frame->number != SceneScoredFrame || state.baselineRead ||
        !UgevrScenePresentation(&presentation) || !presentation.timing || !presentation.canRender ||
        !presentation.presents || presentation.index < minimumPresent ||
        presentation.focus != presentation.pid || presentation.renderer != presentation.pid ||
        !(presentation.grid >= 0 && presentation.grid <= .01f && presentation.fade >= 0 && presentation.fade <= .01f))
        return 0;
    state.baselineRead = true;
    state.baseline = presentation.index;
    *baseline = state.baseline;
    const auto ticks = (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime;
    return state.mirror.PrepareSceneDiagnostic(*state.compositor, device->GetAdapterLuid(), GetCurrentProcessId(), ticks, *frame) ? 1 : -1;
}

struct SceneMirrorReceipt {
    uint32_t width, height, priorPresent, present, afterCopies, afterRead, leftFormat, rightFormat, pid;
    uint64_t processCreated, openingQpc, closingQpc, qpcFrequency;
};
static_assert(sizeof(SceneMirrorReceipt) == 72);

SCENE int UgevrSceneObserve(SceneMirrorReceipt* receipt) {
    auto& state = State();
    using Result = OpenVRD3D12Mirror::Result;
    if (!OnIssuer(state) || !Current(state) || !state.mirror.HasViews() || state.captureTerminal ||
        !receipt) return -1;
    bool queuedNow = false;
    if (!state.copyQueued) {
        ScenePresentation presentation{};
        if (!UgevrScenePresentation(&presentation) || !presentation.timing || !presentation.canRender ||
            !presentation.presents || presentation.index <= state.baseline ||
            presentation.focus != presentation.pid || presentation.renderer != presentation.pid ||
            !(presentation.grid >= 0 && presentation.grid <= .01f && presentation.fade >= 0 && presentation.fade <= .01f))
            return 0;
        const auto queued = state.mirror.StartSceneDiagnostic(state.baseline);
        if (queued != Result::Pending) return 0;
        state.copyQueued = true;
        queuedNow = true;
    }
    const auto finish = [&] { return state.mirror.Finish(state.evidence); };
    const auto result = queuedNow ? PollSameIssuer(finish, std::chrono::steady_clock::now,
        [] { SwitchToThread(); }, std::chrono::microseconds(2000), Result::Pending) : finish();
    if (result == Result::Pending) return 0;
    if (result == Result::Held) return -2;
    state.copyQueued = false;
    state.captureTerminal = true;
    if (result != Result::Complete) return -1;
    const auto& eye = state.evidence;
    *receipt = {eye.width, eye.height, state.baseline, eye.presentedIndex, eye.afterCopies, eye.afterRead,
                static_cast<uint32_t>(eye.formats[0]), static_cast<uint32_t>(eye.formats[1]), eye.process, eye.processCreated,
                eye.openingQpc, eye.closingQpc, eye.qpcFrequency};
    return 1;
}

SCENE int UgevrSceneReadCapture(OpenVRD3D12Mirror::CaptureDiagnostic* output) {
    const auto& state = State();
    static_assert(sizeof(OpenVRD3D12Mirror::CaptureDiagnostic) == 136);
    if (!output || !OnIssuer(state)) return 0;
    *output = state.mirror.LastCapture();
    return 1;
}

SCENE int UgevrSceneRead(unsigned eye, uint8_t* pixels, unsigned length) {
    const auto& state = State();
    if (!OnIssuer(state) || eye > 1 || !pixels || !length || state.evidence.pixels[eye].size() != length) return 0;
    std::memcpy(pixels, state.evidence.pixels[eye].data(), length);
    return 1;
}

SCENE int UgevrSceneClose() {
    auto& state = State();
    if (!OnIssuer(state)) return 0;
    if (!state.initCalled) return 1;
    if (!ClientCurrent(state) || state.copyQueued ||
        !state.mirror.ReleaseUnqueued(state.compositor)) return 0;
    const bool clearFrame = state.compositor && Current(state);
    state.closing = true;
    explicitTimingRuntime.store(nullptr, std::memory_order_release);
    if (clearFrame) state.compositor->ClearLastSubmittedFrame();
    state.shutdown();
    return state.readToken() != state.token;
}
