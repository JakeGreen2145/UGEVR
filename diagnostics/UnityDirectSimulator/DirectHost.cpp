#include "../../src/OpenXRD3D11Instance.h"
#include "../../src/OpenXRD3D11Handoff.h"
#include "Projection.h"
#include "../../src/OpenXRActionMailbox.h"
#include <d3d11_1.h>
#include <atomic>
#include <mutex>
#include <string>

namespace ugevr::openxr {
class DirectSimulatorAccess {
public:
    static SessionDispatch& Dispatch(D3D11Instance& xr) noexcept { return xr.core.api; }
    static XrInstance Instance(const D3D11Instance& xr) noexcept { return xr.core.instance; }
    static void StopSession(D3D11Instance& xr) noexcept { if (xr.session) xr.session->Stop(); }
    static void AllowRuntimeSharedColorCopy(D3D11Instance& xr) noexcept {
        xr.session->binding.runtimeSharedColorCopy = true;
    }
    static RunningStereo Stereo(const D3D11Instance& xr) noexcept {
        return xr.session ? xr.session->binding : RunningStereo{};
    }
    static Report Predict(D3D11Instance& xr, uint64_t generation, uint64_t number,
                          std::array<XrView, 2>& views) noexcept {
        return xr.session->Predict(generation, number, views);
    }
    static StereoReport Finish(D3D11Instance& xr, const Frame& frame, StereoSource* source) noexcept {
        return xr.session->Observe(xr.session->frame->Finish(frame, source));
    }
};
}

namespace {
using namespace ugevr::openxr;
using namespace ugevr::openxr::direct;
using Microsoft::WRL::ComPtr;

// Khronos loader negotiation interface 1, Windows x64.
struct LoaderInfo { int32_t type; uint32_t version; size_t size; uint32_t minInterface, maxInterface; XrVersion minApi, maxApi; };
struct RuntimeRequest { int32_t type; uint32_t version; size_t size; uint32_t interfaceVersion; XrVersion api; PFN_xrGetInstanceProcAddr get; };
static_assert(sizeof(LoaderInfo) == 40 && sizeof(RuntimeRequest) == 40);
using Negotiate = XrResult (XRAPI_PTR*)(const LoaderInfo*, RuntimeRequest*);
using TakeJoint = int32_t (XRAPI_PTR*)(uint64_t, int64_t, uint64_t, uint32_t, uint8_t*, uint32_t, uint32_t*, uint32_t*);
using Drained = int32_t (XRAPI_PTR*)();
using OpenObserver = int32_t (XRAPI_PTR*)(uint64_t, uint32_t, uint64_t);
struct ObserverIdentity { uint64_t connection; uint32_t pid; uint64_t creation; };
std::array<ObserverIdentity, 2> observers{};
OpenObserver openObserver{};
Drained observerReady{}, closeObserver{};
bool observerMode{};

template<class Check>
bool AwaitObserver(Check check) {
    const auto started = GetTickCount64();
    do {
        const auto status = check();
        if (status != 0) return status == 1;
        Sleep(1);
    } while (GetTickCount64() - started < 3000);
    return false;
}
constexpr unsigned frameCount = 5, steamFrameCount = 90;
constexpr uint32_t jointCapacity = 4096 * 2048;

struct Result {
    int32_t phase, failure;
    uint32_t generation, sequence, image, width, height;
    uint64_t session, swapchain;
    int64_t time;
    double nearDisparity, farDisparity;
    uint32_t samples[4];
    int32_t color, space, sessionDestroy, instance, drained;
};
static_assert(sizeof(Result) == 112);

bool steamXR{};
DXGI_FORMAT steamColorFormat = DXGI_FORMAT_UNKNOWN;
constexpr int32_t notCalled = INT32_MAX, inCall = INT32_MAX - 1;
std::atomic<int32_t> steamState{}, steamBegin{notCalled}, steamFirstWait{notCalled};
std::atomic<uint32_t> steamWaitEntered{}, steamWaitCompleted{}, steamRenderAllowed{};
PFN_xrBeginSession originalBegin{};
PFN_xrWaitFrame originalWait{};
PFN_xrLocateViews originalLocate{};
std::optional<XrTime> trackedDisplayTime;
uint64_t steamAttempt{};
bool steamWarmup{};
struct FrameDiagnostic {
    const char* step{};
    int32_t xr{}, state{}, outcome{}, wait{}, begin{}, locate{}, acquire{}, imageWait{}, retry{}, release{}, end{};
    int32_t input{}, transfer{};
};
FrameDiagnostic frameDiagnostic{};

void DiagnoseFrame(const StereoReport& frame, const SessionStatus& session) {
    const auto& p = frame.protocol;
    const auto code = [](std::optional<int32_t> result) { return result.value_or(notCalled); };
    frameDiagnostic = {nullptr, notCalled, session.state, static_cast<int32_t>(p.outcome), code(p.wait),
        code(p.begin), code(p.locate), code(p.acquire), code(p.imageWait), code(p.retry), code(p.release),
        code(p.end), session.inputFailure.value_or(static_cast<XrResult>(notCalled)),
        frame.transfer ? static_cast<int32_t>(*frame.transfer) : notCalled};
    auto record = [](const char* step, int32_t xr) {
        if (!frameDiagnostic.step && xr != XR_SUCCESS && xr != notCalled) {
            frameDiagnostic.step = step;
            frameDiagnostic.xr = xr;
        }
    };
    record("xrWaitFrame", frameDiagnostic.wait);
    if (p.begin != XR_FRAME_DISCARDED) record("xrBeginFrame", frameDiagnostic.begin);
    record("xrLocateViews", frameDiagnostic.locate);
    record("OpenXR action sample", frameDiagnostic.input);
    record("xrAcquireSwapchainImage", frameDiagnostic.acquire);
    record("xrWaitSwapchainImage", frameDiagnostic.imageWait);
    record("xrWaitSwapchainImage (cleanup)", frameDiagnostic.retry);
    if (!frameDiagnostic.step && p.outcome == Outcome::WriteFailed)
        frameDiagnostic.step = "D3D11 stereo write";
    record("xrReleaseSwapchainImage", frameDiagnostic.release);
    record("xrEndFrame", frameDiagnostic.end);
    if (!frameDiagnostic.step)
        frameDiagnostic.step = p.outcome == Outcome::ViewsUnavailable ? "stereo view validity" : "frame acceptance";
}

XrResult XRAPI_CALL LogSteamBegin(XrSession session, const XrSessionBeginInfo* info) {
    steamState.store(XR_SESSION_STATE_READY);
    steamBegin.store(inCall);
    const auto result = originalBegin(session, info);
    steamBegin.store(result);
    return result;
}

XrResult XRAPI_CALL LogSteamWait(XrSession session, const XrFrameWaitInfo* info, XrFrameState* state) {
    const bool first = steamFirstWait.load() == notCalled;
    if (first) steamFirstWait.store(inCall);
    ++steamWaitEntered;
    const auto result = originalWait(session, info, state);
    if (first) steamFirstWait.store(result);
    if (XR_SUCCEEDED(result) && state->shouldRender == XR_TRUE) ++steamRenderAllowed;
    ++steamWaitCompleted;
    return result;
}

XrResult XRAPI_CALL ObserveSteamViews(XrSession session, const XrViewLocateInfo* info, XrViewState* state,
                                    uint32_t capacity, uint32_t* count, XrView* views) {
    trackedDisplayTime.reset();
    const auto result = originalLocate(session, info, state, capacity, count, views);
    constexpr auto position = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_POSITION_TRACKED_BIT;
    if (result == XR_SUCCESS && *count == 2 && (state->viewStateFlags & position) == position)
        trackedDisplayTime = info->displayTime;
    return result;
}
struct InitDiagnostic {
    const char* call{};
    int32_t xr{};
    uint32_t win32{};
    int32_t hresult{};
};
InitDiagnostic initDiagnostic{};
bool InitRefused(const char* call, XrResult xr = XR_SUCCESS, DWORD win32 = 0, HRESULT hr = S_OK) {
    initDiagnostic = {call, xr, win32, hr};
    return false;
}

const char* SessionFailureCall(Stage stage) {
    switch (stage) {
    case Stage::Requirements: return "xrGetD3D11GraphicsRequirementsKHR";
    case Stage::Device: return "D3D11 adapter/feature level";
    case Stage::Session: return "xrCreateSession";
    case Stage::Formats: return "xrEnumerateSwapchainFormats / requested format";
    case Stage::Space: return "xrCreateReferenceSpace";
    case Stage::Color: return "xrCreateSwapchain";
    case Stage::Configuration: return "session configuration / xrAttachSessionActionSets";
    default: return "CreateSession";
    }
}

ActionMailbox actions;
struct SteamSample {
    float headX{}, relativeX{}, trigger{};
    uint32_t active{}, moved{}, recentered{}, released{}, positionTracked{};
};
SteamSample sample{};
bool headAnchored{}, armed{}, heldTrigger{};
XrVector3f headAnchor{};

struct Renderer final : StereoSource {
    ComPtr<ID3D11DeviceContext1> context;
    std::array<ComPtr<ID3D11Texture2D>, 2> textures;
    std::array<ComPtr<ID3D11RenderTargetView>, 2> targets;
    uint32_t width{}, height{};
    unsigned sequence{};
    HRESULT createResult = S_OK;
    std::array<std::array<Position, 2>, 2> projected{};

    bool Create(ID3D11Device* device, uint32_t w, uint32_t h, DXGI_FORMAT format) {
        if (w < 128 || h < 128 || w > 2048 || h > 2048) {
            createResult = E_INVALIDARG;
            return false;
        }
        width = w;
        height = h;
        ComPtr<ID3D11DeviceContext> immediate;
        device->GetImmediateContext(&immediate);
        createResult = immediate ? immediate.As(&context) : E_POINTER;
        if (FAILED(createResult)) return false;
        const D3D11_TEXTURE2D_DESC desc{w, h, 1, 1, format,
            {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0};
        for (unsigned eye = 0; eye < 2; ++eye) {
            createResult = device->CreateTexture2D(&desc, nullptr, &textures[eye]);
            if (FAILED(createResult)) return false;
            createResult = device->CreateRenderTargetView(textures[eye].Get(), nullptr, &targets[eye]);
            if (FAILED(createResult)) return false;
        }
        return true;
    }

    void Clear(unsigned eye, Pixel pixel, const D3D11_RECT* rectangle = nullptr) noexcept {
        const float rgba[] = {pixel.r / 255.f, pixel.g / 255.f, pixel.b / 255.f, pixel.a / 255.f};
        if (rectangle) context->ClearView(targets[eye].Get(), rgba, rectangle, 1);
        else context->ClearRenderTargetView(targets[eye].Get(), rgba);
    }

    bool Locate(const std::array<XrView, 2>& views, const Frame* keyed = nullptr) noexcept {
        const auto left = views[0].pose.position, right = views[1].pose.position;
        const XrVector3f center{(left.x + right.x) / 2, (left.y + right.y) / 2, (left.z + right.z) / 2};
        auto origin = center;
        if (steamXR && !steamWarmup) {
            const bool tracked = keyed && trackedDisplayTime == keyed->displayTime;
            trackedDisplayTime.reset();
            if (tracked && !headAnchored) { headAnchor = center; headAnchored = true; }
            const auto input = actions.active;
            sample.headX = center.x;
            sample.relativeX = headAnchored ? center.x - headAnchor.x : 0.f;
            sample.positionTracked = tracked;
            const bool same = keyed && ActionMailbox::Same(input.frame, *keyed);
            sample.active = same;
            sample.trigger = same ? input.hands[1].trigger : 0.f;
            sample.moved |= tracked && std::abs(sample.relativeX) >= .05f;
            if (same && sample.trigger < .25f) {
                armed = tracked;
                if (heldTrigger) sample.released = 1;
                heldTrigger = false;
            }
            if (same && tracked && armed && !heldTrigger && sample.trigger > .65f) {
                heldTrigger = true;
                armed = false;
                if (sample.moved) {
                    sample.recentered = 1;
                    sample.released = 0;
                    headAnchor = center;
                    sample.relativeX = 0;
                }
            }
            if (!same || !tracked) armed = false;
            if (!same) heldTrigger = false;
            if (headAnchored) origin = headAnchor;
        }
        const XrVector3f world[] = {{origin.x, origin.y + .13f, origin.z - .6f},
                                    {origin.x, origin.y - .52f, origin.z - 2.4f}};
        for (unsigned eye = 0; eye < 2; ++eye) {
            for (unsigned marker = 0; marker < 2; ++marker) {
                if (!Project(views[eye], world[marker], projected[eye][marker])) return false;
            }
        }
        return true;
    }

    Eyes Render(const Frame& frame, const std::array<XrView, 2>& views) noexcept override {
        if (!Locate(views, &frame)) return {};
        for (unsigned eye = 0; eye < 2; ++eye) {
            Clear(eye, Background(sequence, eye));
            if (steamXR) {
                const D3D11_RECT hud{static_cast<LONG>(width * 3 / 8), static_cast<LONG>(height / 16),
                                     static_cast<LONG>(width * 5 / 8), static_cast<LONG>(height / 8)};
                Clear(eye, sample.recentered && sample.released ? Pixel{0, 255, 0, 255} : Pixel{0, 0, 255, 255}, &hud);
            }
            for (unsigned marker = 0; marker < 2; ++marker) {
                const auto& point = projected[eye][marker];
                const auto x = static_cast<LONG>(point[0] * width);
                const auto y = static_cast<LONG>(point[1] * height);
                const auto dx = static_cast<LONG>(width / 32), dy = static_cast<LONG>(height / 32);
                const D3D11_RECT rect{x - dx, y - dy, x + dx + 1, y + dy + 1};
                Clear(eye, markers[marker], &rect);
            }
        }
        return {textures[0].Get(), textures[1].Get()};
    }
};

std::mutex gate;
bool pending{}, running{}, configured{};
Result published{};
std::wstring path;
ComPtr<ID3D11Device> device;
HMODULE module{};
HANDLE runtimeFile{INVALID_HANDLE_VALUE};
DWORD issuer{};
uint64_t generation{};
D3D11Instance* instance{};
Renderer renderer;
std::vector<Pixel> joint;
PFN_xrGetInstanceProcAddr get{};
PFN_xrDestroyInstance destroy{};
TakeJoint take{};
Drained drained{};
XrTime prior{};
bool jointHeld{};
bool srp{}, stopping{}, havePrediction{};
Prediction prediction{};
struct SrpEyes final : StereoSource {
    ComPtr<ID3D11Texture2D> left, right;
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override {
        return {left.Get(), right.Get()};
    }
};
SrpEyes pair;

template<class T>
T Export(const char* name) noexcept {
    return detail::Function<T>(GetProcAddress(module, name));
}

template<class T>
bool OriginalModule(T address) noexcept {
    HMODULE actual{};
    return address && GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
        GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(address), &actual) &&
        actual == module;
}

XrResult XRAPI_CALL Resolve(XrInstance owner, const char* name, PFN_xrVoidFunction* target) {
    const auto status = get(owner, name, target);
    if (status == XR_SUCCESS && (!OriginalModule(*target) ||
        (std::strcmp(name, "xrDestroyInstance") == 0 &&
         detail::Function<PFN_xrDestroyInstance>(*target) != destroy))) {
        *target = nullptr;
        return XR_ERROR_FUNCTION_UNSUPPORTED;
    }
    return status;
}

bool LoadRuntime() {
    if (GetModuleHandleW(L"openxr_loader.dll") || GetModuleHandleW(L"openvr_api.dll") ||
        GetModuleHandleW(L"openxr_simulator.dll")) return InitRefused("preloaded XR module");
    runtimeFile = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    BY_HANDLE_FILE_INFORMATION info{};
    wchar_t actual[1024]{};
    if (runtimeFile == INVALID_HANDLE_VALUE) return InitRefused("CreateFileW(loader)", XR_SUCCESS, GetLastError());
    if (!GetFileInformationByHandle(runtimeFile, &info))
        return InitRefused("GetFileInformationByHandle(loader)", XR_SUCCESS, GetLastError());
    if (info.nNumberOfLinks != 1 || (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)))
        return InitRefused("loader link/attribute validation", XR_SUCCESS, ERROR_INVALID_DATA);
    const auto length = GetFinalPathNameByHandleW(runtimeFile, actual, ARRAYSIZE(actual), FILE_NAME_NORMALIZED);
    if (!length) return InitRefused("GetFinalPathNameByHandleW(loader)", XR_SUCCESS, GetLastError());
    if (length < 4 || length >= ARRAYSIZE(actual) || std::wcsncmp(actual, LR"(\\?\)", 4) ||
        _wcsicmp(actual + 4, path.c_str())) return InitRefused("canonical loader path", XR_SUCCESS, ERROR_INVALID_NAME);
    module = LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return InitRefused("LoadLibraryExW(loader)", XR_SUCCESS, GetLastError());
    const auto loaded = GetModuleFileNameW(module, actual, ARRAYSIZE(actual));
    if (!loaded) return InitRefused("GetModuleFileNameW(loader)", XR_SUCCESS, GetLastError());
    if (loaded >= ARRAYSIZE(actual) || _wcsicmp(actual, path.c_str()))
        return InitRefused("loaded loader path", XR_SUCCESS, ERROR_INVALID_NAME);
    if (steamXR) {
        get = Export<PFN_xrGetInstanceProcAddr>("xrGetInstanceProcAddr");
        if (!get) return InitRefused("GetProcAddress(xrGetInstanceProcAddr)", XR_SUCCESS, GetLastError());
        destroy = Export<PFN_xrDestroyInstance>("xrDestroyInstance");
        if (!destroy) return InitRefused("GetProcAddress(xrDestroyInstance)", XR_SUCCESS, GetLastError());
        return (OriginalModule(get) && OriginalModule(destroy)) || InitRefused("loader export origin");
    }
    const auto negotiate = Export<Negotiate>("xrNegotiateLoaderRuntimeInterface");
    destroy = Export<PFN_xrDestroyInstance>("xrDestroyInstance");
    take = Export<TakeJoint>("UgevrTakeJoint");
    drained = Export<Drained>("UgevrDrained");
    if (!OriginalModule(negotiate) || !OriginalModule(destroy) || !OriginalModule(take) ||
        !OriginalModule(drained)) return false;
    if (observerMode) {
        openObserver = Export<OpenObserver>("UgevrOpenJointObserver");
        observerReady = Export<Drained>("UgevrJointObserverReady");
        closeObserver = Export<Drained>("UgevrCloseJointObserver");
        if (!OriginalModule(openObserver) || !OriginalModule(observerReady) || !OriginalModule(closeObserver)) return false;
    }
    constexpr auto api = XR_MAKE_VERSION(1, 0, 0);
    const LoaderInfo loader{1, 1, sizeof(LoaderInfo), 1, 1, api, api};
    RuntimeRequest request{3, 1, sizeof(RuntimeRequest), 0, 0, nullptr};
    if (negotiate(&loader, &request) != XR_SUCCESS || request.type != 3 || request.version != 1 ||
        request.size != sizeof(request) || request.interfaceVersion != 1 || request.api != api ||
        !OriginalModule(request.get))
        return false;
    get = request.get;
    return true;
}

bool OpenGraph() {
    initDiagnostic = {};
    if (!module && !LoadRuntime()) return false;
    if (!get || !destroy || (!steamXR && (!take || !drained))) return InitRefused("required loader entry points");
    if (observerMode) {
        if (generation >= observers.size()) return false;
        const auto& peer = observers[generation];
        if (openObserver(peer.connection, peer.pid, peer.creation) != 1 || !AwaitObserver(observerReady))
            return false;
    }
    instance = new D3D11Instance(generation);
    if (!instance->Open(steamXR ? get : Resolve, destroy)) {
        const auto& failure = instance->Status();
        return InitRefused(failure.failedCall ? failure.failedCall : "OpenXR instance",
                           failure.failure.value_or(XR_ERROR_RUNTIME_FAILURE), failure.loaderError);
    }
    const auto& status = instance->Status();
    if (steamXR) {
        auto& dispatch = DirectSimulatorAccess::Dispatch(*instance);
        originalBegin = dispatch.begin;
        originalWait = dispatch.frames.wait;
        originalLocate = dispatch.frames.locate;
        dispatch.begin = LogSteamBegin;
        dispatch.frames.wait = LogSteamWait;
        dispatch.frames.locate = ObserveSteamViews;
    }
    if (srp) {
        renderer.width = status.width;
        renderer.height = status.height;
        if (status.width < 128 || status.width > 2048 || status.height < 128 || status.height > 2048) return false;
    }
    const auto requestedFormat = steamXR ? DXGI_FORMAT_UNKNOWN : DXGI_FORMAT_B8G8R8A8_UNORM;
    if (!instance->CreateSession(device.Get(), requestedFormat)) {
        const auto* failure = instance->Session();
        return InitRefused(failure ? SessionFailureCall(failure->reason) : "CreateSession",
                           failure ? failure->failure.value_or(XR_ERROR_RUNTIME_FAILURE) : XR_ERROR_RUNTIME_FAILURE);
    }
    if (steamXR) DirectSimulatorAccess::AllowRuntimeSharedColorCopy(*instance);
    const auto selectedFormat = DirectSimulatorAccess::Stereo(*instance).format;
    if (steamXR) steamColorFormat = selectedFormat;
    if (!srp && !renderer.Create(device.Get(), status.width, status.height, selectedFormat))
        return InitRefused("D3D11 eye target creation", XR_SUCCESS, 0, renderer.createResult);
    if (steamXR && !instance->AttachInput(std::make_unique<Actions>(get, ActionMailbox::Receive, &actions,
        ActionBindings{}, ActionScope::RightTrigger))) {
        const auto* failure = instance->Session();
        return InitRefused("OpenXR action attachment",
                           failure ? failure->inputFailure.value_or(XR_ERROR_RUNTIME_FAILURE) : XR_ERROR_RUNTIME_FAILURE);
    }
    if (steamXR) return true;
    joint.resize(jointCapacity);
    return true;
}

bool Poll() {
    for (unsigned i = 0; i < 16; ++i) {
        const bool handled = instance->Poll();
        if (steamXR && instance->Session()) steamState.store(instance->Session()->state);
        if (!handled) return true;
    }
    return false;
}

bool RequestExit() {
    PFN_xrVoidFunction raw{};
    const auto binding = DirectSimulatorAccess::Stereo(*instance);
    return binding.session &&
        (steamXR ? get : Resolve)(DirectSimulatorAccess::Instance(*instance), "xrRequestExitSession", &raw) == XR_SUCCESS &&
        raw && detail::Function<PFN_xrRequestExitSession>(raw)(binding.session) == XR_SUCCESS;
}

bool Close(Result& result) {
    if (!instance || jointHeld) return false;
    auto* state = instance->Session();
    if (!state) return false;
    if (state->state == XR_SESSION_STATE_FOCUSED &&
        (!RequestExit() || !Poll() || state->state != XR_SESSION_STATE_EXITING)) return false;
    if (observerMode) {
        DirectSimulatorAccess::StopSession(*instance);
        if (state->destroyColor != XR_SUCCESS || state->destroySpace != XR_SUCCESS ||
            state->destroySession != XR_SUCCESS || !AwaitObserver(closeObserver)) return false;
    }
    instance->Stop();
    const auto code = [](std::optional<XrResult> value) { return static_cast<int32_t>(value.value_or(XR_ERROR_RUNTIME_FAILURE)); };
    result.color = code(state->destroyColor);
    result.space = code(state->destroySpace);
    result.sessionDestroy = code(state->destroySession);
    result.instance = code(instance->Status().destroyInstance);
    const bool graphClosed = state->state == XR_SESSION_STATE_EXITING && state->restart == Restart::Exit &&
        !state->failure && (!steamXR || state->destroyInput == XR_SUCCESS) && !result.color && !result.space && !result.sessionDestroy &&
        !result.instance;
    result.drained = graphClosed ? (steamXR ? 1 : drained()) : 0;
    return result.drained == 1;
}

Result ScoreFrame(Result result, const StereoReport& frame, uint64_t number);

constexpr int32_t srpAbortFailure = 10, awaitingAbortExit = 6;

void AdvanceAbortExit(Result& result, bool begin) {
    result.phase = -1;
    result.drained = 0;
    const auto* state = instance->Session();
    if (!state) return;
    const auto originalGeneration = state->generation;
    if (!Poll()) return;
    if ((state->generation && state->generation != originalGeneration) || state->failure || instance->Status().failure)
        return;
    if (state->state != XR_SESSION_STATE_EXITING && !DirectSimulatorAccess::Stereo(*instance).session) return;
    switch (state->state) {
    case XR_SESSION_STATE_EXITING:
        (void)Close(result);
        return;
    case XR_SESSION_STATE_READY:
    case XR_SESSION_STATE_SYNCHRONIZED:
    case XR_SESSION_STATE_VISIBLE:
    case XR_SESSION_STATE_FOCUSED:
        if (begin && !RequestExit()) return;
        break;
    case XR_SESSION_STATE_STOPPING:
    case XR_SESSION_STATE_IDLE:
        break;
    default:
        return;
    }
    // The next render callback only polls this session. The SRP failure stays latched.
    result.phase = awaitingAbortExit;
}

Result Run(Result result) {
    if (result.phase == awaitingAbortExit) {
        AdvanceAbortExit(result, false);
        return result;
    }
    if (srp && havePrediction) {
        const bool aborted = stopping;
        const auto frame = DirectSimulatorAccess::Finish(*instance, prediction.frame, aborted ? nullptr : &pair);
        havePrediction = false;
        const bool wasWarmup = steamWarmup;
        steamWarmup = false;
        if (aborted) {
            result.failure = srpAbortFailure;
            if (frame.protocol.outcome == Outcome::Skipped && frame.protocol.end == XR_SUCCESS) {
                if (steamXR) AdvanceAbortExit(result, true);
                else (void)Close(result);
            }
            return result;
        }
        if (wasWarmup && frame.protocol.outcome == Outcome::Submitted) {
            pair.left.Reset();
            pair.right.Reset();
            result.phase = 5;
            return result;
        }
        result = ScoreFrame(result, frame, steamXR ? result.sequence + 1 : prediction.frame.number);
        if (steamXR && result.failure == 3) DiagnoseFrame(frame, *instance->Session());
        if (!result.failure) {
            pair.left.Reset();
            pair.right.Reset();
        }
        return result;
    }
    if (result.phase == 3 && instance && instance->Status().stopped) {
        delete instance;
        instance = nullptr;
        renderer = {};
        result = {};
    }
    if (!instance && !OpenGraph()) {
        result.failure = 1;
        if (steamXR) {
            if (instance) instance->Stop();
            const auto* failed = instance ? instance->Session() : nullptr;
            const auto clean = [](const std::optional<XrResult>& code) {
                return !code || *code == XR_SUCCESS;
            };
            const bool instanceClosed = !instance || clean(instance->Status().destroyInstance);
            const bool sessionClosed = !failed || (clean(failed->destroyInput) &&
                clean(failed->destroyColor) && clean(failed->destroySpace) && clean(failed->destroySession));
            result.drained = instanceClosed && sessionClosed ? 1 : 0;
        }
        return result;
    }
    const bool polled = Poll();
    const auto* session = instance->Session();
    const auto state = session ? session->state : XR_SESSION_STATE_UNKNOWN;
    const bool focused = state == XR_SESSION_STATE_FOCUSED;
    // After xrBeginSession the runtime may need frame traffic before granting focus.
    const bool warmup = steamXR && (state == XR_SESSION_STATE_READY ||
        state == XR_SESSION_STATE_SYNCHRONIZED || state == XR_SESSION_STATE_VISIBLE);
    if (!polled || !session || session->restart != Restart::None || session->failure ||
        (!focused && !warmup) || !generation || generation > 2) {
        if (polled && steamXR && session && !session->failure && session->restart == Restart::None) {
            result.phase = 5;
            return result;
        }
        result.failure = 2;
        return result;
    }
    const auto number = result.sequence + 1;
    renderer.sequence = static_cast<unsigned>((generation - 1) * frameCount + number);
    const auto attempt = steamXR ? ++steamAttempt : number;
    if (srp && state != XR_SESSION_STATE_READY) {
        std::array<XrView, 2> views{};
        const auto report = DirectSimulatorAccess::Predict(*instance, generation, attempt, views);
        if (steamXR && report.outcome == Outcome::Skipped && report.end == XR_SUCCESS) {
            result.phase = 5;
            return result;
        }
        if (report.outcome != Outcome::Predicted) {
            result.failure = 9;
            return result;
        }
        prediction = {report.frame, renderer.width, renderer.height,
                      {views[0].pose, views[0].fov}, {views[1].pose, views[1].fov}};
        havePrediction = true;
        steamWarmup = warmup;
        if (!renderer.Locate(views, &prediction.frame)) {
            (void)DirectSimulatorAccess::Finish(*instance, prediction.frame, nullptr);
            havePrediction = false;
            steamWarmup = false;
            result.failure = 9;
            return result;
        }
        result.phase = 4;
        return result;
    }
    steamWarmup = warmup;
    StereoReport frame{};
    if (warmup && (state == XR_SESSION_STATE_READY || (!srp && state == XR_SESSION_STATE_SYNCHRONIZED))) {
        // Establish the frame loop before borrowing any swapchain image.
        std::array<XrView, 2> views{};
        auto report = DirectSimulatorAccess::Predict(*instance, generation, attempt, views);
        frame = report.outcome == Outcome::Predicted
            ? DirectSimulatorAccess::Finish(*instance, report.frame, nullptr)
            : StereoReport{report, {}, {}};
    } else {
        frame = instance->Run(generation, attempt, renderer);
    }
    steamWarmup = false;
    if (steamXR) {
        const auto& protocol = frame.protocol;
        const bool balancedEmpty = protocol.end == XR_SUCCESS && (protocol.outcome == Outcome::Skipped ||
            (warmup && protocol.outcome == Outcome::ViewsUnavailable && protocol.locate == XR_SUCCESS));
        if (balancedEmpty || (warmup && protocol.outcome == Outcome::Submitted)) {
            result.phase = 5;
            return result;
        }
    }
    auto scored = ScoreFrame(result, frame, number);
    if (steamXR && scored.failure == 3) DiagnoseFrame(frame, *session);
    return scored;
}

Result ScoreFrame(Result result, const StereoReport& frame, uint64_t number) {
    if (frame.protocol.outcome != Outcome::Submitted || !frame.index || frame.protocol.frame.displayTime <= prior) {
        result.failure = 3;
        return result;
    }
    const auto binding = DirectSimulatorAccess::Stereo(*instance);
    result.time = frame.protocol.frame.displayTime;
    result.session = reinterpret_cast<uint64_t>(binding.session);
    result.swapchain = reinterpret_cast<uint64_t>(binding.color);
    result.image = *frame.index;
    if (steamXR) {
        prior = result.time;
        result.generation = static_cast<uint32_t>(generation);
        result.sequence = static_cast<uint32_t>(number);
        result.width = renderer.width;
        result.height = renderer.height;
        result.phase = 1;
        if (number == steamFrameCount) {
            if (!Close(result)) result.failure = 6;
            else result.phase = 2;
        }
        return result;
    }
    jointHeld = true;
    uint32_t requiredWidth{}, requiredHeight{};
    if (take(result.session, result.time - 1, result.swapchain, result.image, nullptr, 0,
            &requiredWidth, &requiredHeight) != 0 ||
        take(result.session, result.time, result.swapchain, result.image, nullptr, 0,
            &requiredWidth, &requiredHeight) != -1 ||
        !requiredWidth || requiredWidth > 4096 || !requiredHeight || requiredHeight > 2048 ||
        !AwaitObserver([&] {
            const auto status = take(result.session, result.time, result.swapchain, result.image,
                reinterpret_cast<uint8_t*>(joint.data()), static_cast<uint32_t>(joint.size() * sizeof(Pixel)),
                &result.width, &result.height);
            return observerMode && status == -2 ? 0 : status == 0 ? -1 : status;
        })) {
        result.failure = 4;
        return result;
    }
    jointHeld = false;
    if (result.width != requiredWidth || result.height != requiredHeight ||
        take(result.session, result.time, result.swapchain, result.image, nullptr, 0,
            &requiredWidth, &requiredHeight) != 0) {
        result.failure = 4;
        return result;
    }
    Measurement measure;
    const auto layout = Fit(result.width, result.height, renderer.width, renderer.height);
    if (!Score(joint.data(), result.width, result.height, layout, renderer.sequence, renderer.projected, measure)) {
        result.failure = 5;
        return result;
    }
    prior = result.time;
    result.generation = static_cast<uint32_t>(generation);
    result.sequence = static_cast<uint32_t>(number);
    result.nearDisparity = measure.disparity[0];
    result.farDisparity = measure.disparity[1];
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned marker = 0; marker < 2; ++marker)
            result.samples[eye * 2 + marker] = measure.counts[eye][marker];
    result.phase = 1;
    if (result.sequence == frameCount) {
        if (!Close(result)) result.failure = 6;
        else result.phase = generation == 1 ? 3 : 2;
    }
    return result;
}

void __stdcall Render(int id) {
    if (id != 1) return;
    Result result{};
    {
        std::lock_guard lock(gate);
        if (!pending || running) return;
        pending = false;
        running = true;
        result = published;
    }
    const auto thread = GetCurrentThreadId();
    if (!issuer) issuer = thread;
    if (issuer != thread) result.failure = 7;
    else {
        try { result = Run(result); }
        catch (...) { result.failure = 8; }
        // Try orderly cleanup only when no unresolved observation is held.
        if (result.failure && !(steamXR && srp && stopping) && !jointHeld && !havePrediction && !pair.left &&
            instance && !instance->Status().stopped) {
            try { (void)Close(result); }
            catch (...) {}
        }
    }
    if (result.failure && (result.failure != srpAbortFailure || result.phase != awaitingAbortExit))
        result.phase = -1;
    std::lock_guard lock(gate);
    published = result;
    running = false;
}
}

#define DIRECT extern "C" __declspec(dllexport)

DIRECT bool UgevrDirectConfigure(const wchar_t* absoluteRuntime, ID3D11Texture2D* anchor) {
    std::lock_guard lock(gate);
    if (configured || !absoluteRuntime || !anchor || _wcsnicmp(absoluteRuntime, LR"(X:\)", 3)) return false;
    const auto* name = std::wcsrchr(absoluteRuntime, L'\\');
    if (!name || _wcsicmp(name + 1, L"openxr_simulator.dll")) return false;
    try { path = absoluteRuntime; }
    catch (...) { return false; }
    anchor->GetDevice(&device);
    return configured = device != nullptr;
}

DIRECT bool UgevrSteamXRConfigure(const wchar_t* absoluteLoader, ID3D11Texture2D* anchorTexture) {
    std::lock_guard lock(gate);
    if (configured || !absoluteLoader || !anchorTexture || _wcsnicmp(absoluteLoader, LR"(X:\)", 3)) return false;
    const auto* name = std::wcsrchr(absoluteLoader, 92);
    if (!name || _wcsicmp(name + 1, L"openxr_loader.dll")) return false;
    try { path = absoluteLoader; }
    catch (...) { return false; }
    anchorTexture->GetDevice(&device);
    steamXR = configured = device != nullptr;
    return configured;
}

DIRECT bool UgevrDirectInitDiagnostic(InitDiagnostic* result) {
    std::lock_guard lock(gate);
    if (!result || pending || running || !initDiagnostic.call) return false;
    *result = initDiagnostic;
    return true;
}

DIRECT void UgevrSteamXRProgress(int32_t* state, int32_t* begin, int32_t* firstWait,
                                 uint32_t* entered, uint32_t* completed, uint32_t* renderAllowed) {
    *state = steamState.load();
    *begin = steamBegin.load();
    *firstWait = steamFirstWait.load();
    *completed = steamWaitCompleted.load();
    *entered = steamWaitEntered.load();
    *renderAllowed = steamRenderAllowed.load();
}

DIRECT bool UgevrSteamXRFrameDiagnostic(FrameDiagnostic* result) {
    std::lock_guard lock(gate);
    if (!result || pending || running || !frameDiagnostic.step) return false;
    *result = frameDiagnostic;
    return true;
}

DIRECT bool UgevrSteamXRRead(SteamSample* result) {
    std::lock_guard lock(gate);
    if (!steamXR || !result || pending || running) return false;
    *result = sample;
    return true;
}

DIRECT uint32_t UgevrSteamXRColorFormat() {
    std::lock_guard lock(gate);
    if (!steamXR || pending || running) return 0;
    return static_cast<uint32_t>(steamColorFormat);
}

DIRECT bool UgevrDirectObservers(uint64_t first, uint32_t firstPid, uint64_t firstCreation,
                                 uint64_t second, uint32_t secondPid, uint64_t secondCreation) {
    std::lock_guard lock(gate);
    if (!configured || steamXR || srp || observerMode || pending || running || generation ||
        !first || second <= first || !firstPid || !secondPid || firstPid == secondPid ||
        !firstCreation || !secondCreation || firstPid == GetCurrentProcessId() ||
        secondPid == GetCurrentProcessId()) return false;
    observers = {{{first, firstPid, firstCreation}, {second, secondPid, secondCreation}}};
    observerMode = true;
    return true;
}

DIRECT void (__stdcall *UgevrDirectEvent())(int) { return Render; }

DIRECT bool UgevrDirectQueue() {
    std::lock_guard lock(gate);
    if (!configured || pending || running || havePrediction || published.phase == 2 || published.phase == -1) return false;
    pending = true;
    return true;
}

DIRECT bool UgevrDirectEnableSrp() {
    std::lock_guard lock(gate);
    if (!configured || pending || running || issuer || srp || observerMode) return false;
    return srp = true;
}

DIRECT int32_t UgevrSteamXREyeFormat() {
    std::lock_guard lock(gate);
    if (!steamXR || !srp || running || pending || !havePrediction) return DXGI_FORMAT_UNKNOWN;
    return DirectSimulatorAccess::Stereo(*instance).format;
}

DIRECT bool UgevrDirectReadPrediction(Prediction* output) {
    std::lock_guard lock(gate);
    if (!output || running || pending || !havePrediction || published.phase != 4) return false;
    *output = prediction;
    return true;
}

DIRECT bool UgevrDirectQueueSrpPair(const Frame* frame, ID3D11Texture2D* left, ID3D11Texture2D* right) {
    std::lock_guard lock(gate);
    if (running || pending || !havePrediction || published.phase != 4 || !frame ||
        frame->generation != prediction.frame.generation || frame->number != prediction.frame.number ||
        frame->displayTime != prediction.frame.displayTime || !left || !right || left == right)
        return false;
    pair.left = left;
    pair.right = right;
    stopping = false;
    return pending = true;
}

DIRECT bool UgevrDirectAbortSrpPrediction() {
    std::lock_guard lock(gate);
    // The render owner resolves its retained frame even when managed code
    // could not read it or refused its key. No submitted pair can be replaced.
    if (running || pending || !havePrediction || published.phase != 4) return false;
    stopping = true;
    return pending = true;
}

DIRECT bool UgevrDirectRead(Result* result) {
    std::lock_guard lock(gate);
    if (!result || pending || running) return false;
    *result = published;
    return true;
}
