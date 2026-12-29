#define NOMINMAX
#define UGEVR_IL2CPP_PLUGIN_CLIENT
#define XR_USE_GRAPHICS_API_D3D12
#include <d3d12.h>
#include "Il2CppTransport.h"
#include "Il2CppStereoRuntimeHost.h"
#include "StereoColor.h"
#include "OpenXrHostSnapshot.h"
#include "OpenXRActions.h"
#include "UnityD3D12OpenXR.h"
#include <algorithm>
#include <cstring>

namespace ugevr::il2cpp {
Backend SelectBackend(const std::string& preference, bool manifest, bool available) {
    if (preference == "openvr") return Backend::OpenVR;
    if (preference == "openxr") return available ? Backend::OpenXR : Backend::Invalid;
    if (preference != "auto") return Backend::Invalid;
    return manifest && available ? Backend::OpenXR : Backend::OpenVR;
}

namespace {
using namespace d3d12;
using namespace openxr;
using Microsoft::WRL::ComPtr;

template<class T> T TransportSymbol(HMODULE module, const char* name) {
    return reinterpret_cast<T>(GetProcAddress(module, name));
}

struct Host11 {
    void* token{};
    void* (*create)(const wchar_t*, ID3D11Texture2D*, DXGI_FORMAT){};
    UnityRenderingEventAndData (*event)(){};
    int (*tick)(void*){}, (*stop)(void*){}, (*release)(void*){}, (UNITY_INTERFACE_API *gaze)(void*){};
    int (*take)(void*, Prediction*){};
    int (*read)(void*, Snapshot*){};
    int (*queue)(void*, const Frame*, ID3D11Texture2D*, ID3D11Texture2D*){};
    decltype(queue) linear{};
    void* (*createWarp)(const wchar_t*, ID3D11Texture2D*, int, int, int){};
    UnityRenderingEventAndData (*capture)(){};
    int (*warpState)(void*){};
    int (*queueWarp)(void*, const Frame*, ID3D11Texture2D*, ID3D11Texture2D*,
        IUnknown*, IUnknown*, float, float, uint32_t, const WarpSample*){};
    int (*enable)(void*, int){};
    int (*actions)(void*, const Frame*, ActionPair*, uint64_t*){};
    int (*haptic)(void*, unsigned, float, int64_t, float, int64_t){};

    bool Bind(HMODULE module) {
        if (!module) return false;
#define XR11(field, name) field = TransportSymbol<decltype(field)>(module, "UgevrXr11" #name)
        XR11(create, Create);
        XR11(event, Event);
        XR11(tick, Tick);
        XR11(take, Take);
        XR11(read, Read);
        XR11(queue, Queue);
        XR11(linear, QueueLinearRGBA8);
        XR11(createWarp, CreateWithSpaceWarp);
        XR11(capture, SpaceWarpEvent);
        XR11(warpState, SpaceWarpState);
        XR11(queueWarp, QueueWithSpaceWarp);
        XR11(stop, Stop);
        XR11(release, Release);
        XR11(gaze, EnableEyeGaze);
        // EnableActions is restricted to the scripted probe loader.
        XR11(enable, EnableMotion);
        XR11(actions, ReadActions);
        XR11(haptic, Haptic);
#undef XR11
        return create && event && tick && take && read && queue && stop && release;
    }
};

struct Plugin12 {
    decltype(&UgevrD3D12Status) status{};
    decltype(&UgevrD3D12Copy) copy{};
    decltype(&UgevrD3D12Poll) poll{};
    decltype(&UgevrD3D12Drain) drain{};
    decltype(&UgevrD3D12OpenVR) submit{};
    decltype(&UgevrD3D12Outcome) outcome{};
    decltype(&UgevrD3D12XR) xr{};
    decltype(&UgevrD3D12XRFinishWarp) finishWarp{};
    decltype(&UgevrD3D12XRStatus) report{};
    RenderRequest (UNITY_INTERFACE_API *motion)(uint64_t, const XROwner*){};
    RenderRequest (UNITY_INTERFACE_API *gaze)(uint64_t, XRStep, const XROwner*){};
    bool (UNITY_INTERFACE_API *actions)(const Frame*, ActionPair*){};
    bool (UNITY_INTERFACE_API *haptic)(unsigned, float, int64_t){};
    uint64_t generation{};
    int eventId{};
    XROwner owner{};
    OpenVRFrame frame{};
    void* joined{};
    ComPtr<ID3D12Resource> targets[2];
    ComPtr<ID3D12Fence> fence;
    ID3D12CommandQueue* queue{};
    uint64_t retired{};
    bool started{}, copying{}, waiting{};

    bool Bind(HMODULE module) {
        if (!module) return false;
#define PLUGIN(field, name) field = TransportSymbol<decltype(field)>(module, "UgevrD3D12" #name)
        PLUGIN(status, Status);
        PLUGIN(copy, Copy);
        PLUGIN(poll, Poll);
        PLUGIN(drain, Drain);
        PLUGIN(submit, OpenVR);
        PLUGIN(outcome, Outcome);
        PLUGIN(xr, XR);
        PLUGIN(finishWarp, XRFinishWarp);
        PLUGIN(report, XRStatus);
        PLUGIN(motion, StartMotion);
        PLUGIN(gaze, StartXRWithGaze);
        PLUGIN(actions, ReadActions);
        PLUGIN(haptic, Haptic);
#undef PLUGIN
        if (!status || !copy || !poll || !drain || !submit || !outcome || !xr || !report) return false;
        auto s = status();
        if (!s.generation || s.eventId < 0 || s.ownerPending || s.callbackOutstanding || s.inFlight) return false;
        generation = s.generation;
        eventId = s.eventId;
        return true;
    }

    bool Run(RenderRequest request) {
        if (!request.callback || request.eventId != eventId || !request.token) return false;
        request.callback(request.eventId, request.token);
        joined = request.token;
        return !status().callbackOutstanding;
    }

    bool Allocate(ID3D12Resource* source) {
        auto desc = source->GetDesc();
        if (desc.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS) desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        if (desc.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS) desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        if (!SupportedColor(desc.Format)) return false;
        if (targets[0] && targets[1]) {
            const auto old = targets[0]->GetDesc();
            if (old.Width == desc.Width && old.Height == desc.Height && old.Format == desc.Format) return true;
            if (!drain(false)) return false;
        }
        ComPtr<ID3D12Device> device;
        if (FAILED(source->GetDevice(IID_PPV_ARGS(&device)))) return false;
        if (!fence && FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) return false;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        heap.CreationNodeMask = heap.VisibleNodeMask = 1;
        auto target = desc;
        target.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        for (auto& eye : targets) {
            eye.Reset();
            if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &target,
                    D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, nullptr, IID_PPV_ARGS(&eye)))) return false;
        }
        return true;
    }
};

struct Session {
    Transport* client{};
    IssueEvent issue{};
    std::atomic<bool> pending{}, stopping{};
    bool automatic{}, motion{}, drained{}, retry{};
    bool requestWarp{}, warpAvailable{}, useWarp{};
    DepthPair depth{};
    WarpSample sample{};
    XRSpaceWarpFrame snapshots{};
    void* eyes[2]{};
    Host11 host;
    Plugin12 plugin;
    HMODULE library{}, loader{};
    std::wstring path;
    Prediction prediction{};
    vr::IVRSystem* system{};
#ifdef __MINGW32__
    vr::HmdMatrix34_t (WINAPI* eyeToHead)(vr::EVREye){};
#endif
    vr::IVRCompositor* compositor{};
    vr::TrackedDeviceIndex_t devices[2]{vr::k_unTrackedDeviceIndexInvalid, vr::k_unTrackedDeviceIndexInvalid};
};
// Process lifetime storage. No device calls from DLL detach.
Session* session{};

Il2CppMat4 Matrix(const XrPosef& pose) {
    const auto [x,y,z,w] = pose.orientation;
    const auto p = pose.position;
    return {{1-2*(y*y+z*z), 2*(x*y+w*z), 2*(x*z-w*y), 0,
             2*(x*y-w*z), 1-2*(x*x+z*z), 2*(y*z+w*x), 0,
             2*(x*z+w*y), 2*(y*z-w*x), 1-2*(x*x+y*y), 0, p.x,p.y,p.z,1}};
}

void Locate(Tracking& t, const Prediction& p, const ActionPair* actions) {
    t.width = p.width;
    t.height = p.height;
    t.controls = {};
    t.head = Matrix(p.left.pose);
    for (int i = 0; i < 2; ++i) {
        const auto& eye = i ? p.right : p.left;
        t.eyes[i] = Matrix(eye.pose);
        auto& b = t.bounds[i];
        b[0] = std::tan(eye.fov.angleLeft);
        b[1] = std::tan(eye.fov.angleRight);
        b[2] = -std::tan(eye.fov.angleUp);
        b[3] = -std::tan(eye.fov.angleDown);
        if (actions) {
            const auto& h = actions->hands[i];
            t.hands[i] = Matrix(h.aim);
            (i ? t.controls.right : t.controls.left) = {true, h.stick.x, h.stick.y, h.trigger, h.squeeze, h.primary != 0};
        }
    }
    for (int j = 12; j < 15; ++j) t.head.m[j] = (t.eyes[0].m[j] + t.eyes[1].m[j]) * .5f;
    t.valid = true;
}

bool Xr11(Session& s, Tracking& t) {
    auto& h = s.host;
    auto& p = s.prediction;
    if (!h.token) {
        auto* source = static_cast<ID3D11Texture2D*>(s.eyes[0]);
        if (s.requestWarp && h.createWarp && h.capture && h.warpState && h.queueWarp)
            h.token = h.createWarp(s.path.c_str(), source, 1, 0, 1);
        if (!h.token) h.token = h.create(s.path.c_str(), source, DXGI_FORMAT_R8G8B8A8_UNORM);
        if (!h.token) return false;
        if (h.gaze) h.gaze(h.token);
        if (s.motion && h.enable && h.actions) h.enable(h.token, 1);
        s.client->bootstrap = false;
    } else if (p.frame.number) {
        auto queue = s.eyes[0] && h.linear ? h.linear : h.queue;
        auto* left = static_cast<ID3D11Texture2D*>(s.eyes[0]);
        auto* right = static_cast<ID3D11Texture2D*>(s.eyes[1]);
        int id = 0;
        if (s.useWarp && s.warpAvailable) {
            const auto& z = s.depth;
            id = h.queueWarp(h.token, &p.frame, left, right, z.left, z.right,
                z.nearMeters, z.farMeters, z.reversed, &s.sample);
        }
        if (!id) id = queue(h.token, &p.frame, left, right);
        if (!id) return false;
        h.event()(id, h.token);
        Snapshot snapshot{};
        if (!h.read(h.token, &snapshot) || snapshot.phase == Phase::Failed) return false;
        t.accepted = s.eyes[0] && snapshot.outcome == Outcome::Submitted && snapshot.finished == p.frame.number;
        if (t.accepted) ++t.pairs;
    }
    int tick = h.tick(h.token);
    if (!tick) return false;
    h.event()(tick, h.token);
    Snapshot snapshot{};
    if (!h.read(h.token, &snapshot) || snapshot.phase == Phase::Failed) return false;
    s.warpAvailable = false;
    if (h.take(h.token, &p)) {
        s.warpAvailable = s.requestWarp && h.capture && h.queueWarp && h.warpState && h.warpState(h.token) > 0;
        ActionPair pair{};
        uint64_t epoch{};
        bool active = h.actions && h.actions(h.token, &p.frame, &pair, &epoch) == 1;
        Locate(t, p, active ? &pair : nullptr);
    }
    return true;
}

bool Joined(void* context, void* token) {
    return token && static_cast<Plugin12*>(context)->joined == token;
}

bool Xr12(Session& s, Tracking& t) {
    auto& d = s.plugin;
    auto& p = s.prediction;
    if (!d.started) {
        d.owner = {TransportSymbol<PFN_xrGetInstanceProcAddr>(s.loader, "xrGetInstanceProcAddr"),
                   TransportSymbol<PFN_xrDestroyInstance>(s.loader, "xrDestroyInstance"), &d,
            [](void* context, ID3D12CommandQueue* queue, const Frame&, const Texture* eyes) {
                auto& plugin = *static_cast<Plugin12*>(context);
                if (!plugin.queue) plugin.queue = queue;
                return queue && queue == plugin.queue && (!eyes ||
                    (eyes[0].resource == session->eyes[0] && eyes[1].resource == session->eyes[1]));
            }, Joined};
        RenderRequest start{};
        if (s.motion && d.motion && d.actions) start = d.motion(d.generation, &d.owner);
        else if (d.gaze) start = d.gaze(d.generation, XRStep::Start, &d.owner);
        else start = d.xr(d.generation, XRStep::Start, nullptr, nullptr, &d.owner);
        if (!d.Run(start)) return false;
        d.started = true;
    }
    auto report = d.report();
    if (report.phase == XRPhase::Predicted) {
        Texture eyes[2]{{static_cast<ID3D12Resource*>(s.eyes[0]), D3D12_RESOURCE_STATE_RENDER_TARGET},
                        {static_cast<ID3D12Resource*>(s.eyes[1]), D3D12_RESOURCE_STATE_RENDER_TARGET}};
        RenderRequest finish{};
        if (s.useWarp && d.finishWarp) finish = d.finishWarp(d.generation, &p.frame, eyes, &s.snapshots);
        if (!finish.callback) finish = d.xr(d.generation, s.eyes[0] ? XRStep::Finish : XRStep::Skip,
                                            &p.frame, s.eyes[0] ? eyes : nullptr, nullptr);
        if (!d.Run(finish)) return false;
        report = d.report();
    } else if (report.phase == XRPhase::Copying) {
        if (!d.Run(d.xr(d.generation, XRStep::Fence, nullptr, nullptr, nullptr))) return false;
        report = d.report();
    }
    d.copying = report.phase == XRPhase::Copying;
    if (d.copying) return true;
    if (report.phase != XRPhase::Ready && report.phase != XRPhase::Waiting) return false;
    if (p.frame.number && report.outcome == Outcome::Submitted) {
        ++t.pairs;
        t.accepted = true;
    }
    p = {};
    Frame next{report.frame.generation, report.frame.number + 1, 0};
    if (!d.Run(d.xr(d.generation, XRStep::Predict, &next, nullptr, nullptr))) return false;
    report = d.report();
    d.copying = report.phase == XRPhase::Copying;
    if (report.phase == XRPhase::Predicted) {
        p = {report.frame, report.width, report.height, {report.views[0].pose, report.views[0].fov},
             {report.views[1].pose, report.views[1].fov}};
        ActionPair pair{};
        Locate(t, p, d.actions && d.actions(&p.frame, &pair) ? &pair : nullptr);
    }
    return report.phase != XRPhase::Closed && report.phase != XRPhase::Closing;
}

bool StartVr(Session& s) {
    vr::EVRInitError error{};
    s.system = vr::VR_Init(&error, vr::VRApplication_Scene);
    if (!s.system) return false;
    s.compositor = vr::VRCompositor();
    if (!s.compositor) { vr::VR_Shutdown(); s.system = nullptr; return false; }
#ifdef __MINGW32__
    // MSVC and MinGW disagree on the order of 'this' and the hidden
    // matrix return buffer. The flat API has no implicit object argument.
    // Slot 5 of IVRSystem_026 matches the vendored OpenVR C# binding.
    const auto* table = static_cast<const unsigned char*>(
        vr::VR_GetGenericInterface("FnTable:IVRSystem_026", &error));
    if (table && error == vr::VRInitError_None)
        std::memcpy(&s.eyeToHead, table + 5 * sizeof(s.eyeToHead), sizeof(s.eyeToHead));
    if (!s.eyeToHead) { vr::VR_Shutdown(); s.system = nullptr; return false; }
#endif
    auto& t = s.client->tracking;
    s.system->GetRecommendedRenderTargetSize(&t.width, &t.height);
    return true;
}

void SampleVr(Session& s, Tracking& t) {
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount]{};
    t.controls = {};
    if (s.compositor->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0) != vr::VRCompositorError_None ||
        !poses[0].bPoseIsValid || !poses[0].bDeviceIsConnected) return;
    t.head = view::Pose(poses[0].mDeviceToAbsoluteTracking, 1);
    t.valid = true;
    for (int i = 0; i < 2; ++i) {
        auto eye = static_cast<vr::EVREye>(i);
#ifdef __MINGW32__
        const auto transform = s.eyeToHead(eye);
#else
        const auto transform = s.system->GetEyeToHeadTransform(eye);
#endif
        t.eyes[i] = view::Product(t.head, view::Pose(transform, 1));
        auto& b = t.bounds[i];
        s.system->GetProjectionRaw(eye, b, b+1, b+2, b+3);
        if (!s.motion) continue;
        auto id = s.devices[i] = s.system->GetTrackedDeviceIndexForControllerRole(
            i ? vr::TrackedControllerRole_RightHand : vr::TrackedControllerRole_LeftHand);
        vr::VRControllerState_t state{};
        if (id >= vr::k_unMaxTrackedDeviceCount || !poses[id].bPoseIsValid || !poses[id].bDeviceIsConnected ||
            !s.system->GetControllerState(id, &state, sizeof(state))) continue;
        auto down = [&](vr::EVRButtonId key) { return (state.ulButtonPressed & vr::ButtonMaskFromId(key)) != 0; };
        t.hands[i] = view::Pose(poses[id].mDeviceToAbsoluteTracking, 1);
        (i ? t.controls.right : t.controls.left) = {true, state.rAxis[0].x, state.rAxis[0].y,
            state.rAxis[1].x, down(vr::k_EButton_Grip) ? 1.f : state.rAxis[2].x, down(vr::k_EButton_A),
            down(vr::k_EButton_ApplicationMenu), down(vr::k_EButton_Axis0), down(vr::k_EButton_System)};
    }
}

bool Vr12(Session& s, Tracking& t) {
    auto& d = s.plugin;
    if (!d.copying) {
        auto left = static_cast<ID3D12Resource*>(s.eyes[0]);
        if (!d.Allocate(left)) return false;
        d.frame = {d.generation, d.frame.number + 1, 1};
        Stereo pair{{left, D3D12_RESOURCE_STATE_RENDER_TARGET},
                    {static_cast<ID3D12Resource*>(s.eyes[1]), D3D12_RESOURCE_STATE_RENDER_TARGET},
                    {d.targets[0].Get(), D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE},
                    {d.targets[1].Get(), D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE}};
        OpenVROwner owner{&d, [](void* context, OpenVRFrame frame, ID3D12CommandQueue* queue) {
            auto& plugin = *static_cast<Plugin12*>(context);
            if (!plugin.queue) plugin.queue = queue;
            return queue && queue == plugin.queue && frame == plugin.frame ? session->compositor : nullptr;
        }, Joined, [](void* context, OpenVRFrame frame) {
            auto& plugin = *static_cast<Plugin12*>(context);
            return frame == plugin.frame && plugin.retired == frame.number;
        }};
        // OpenVR performs its own staged Copy. A second standalone Copy
        // would compete for the same plugin ticket and resource lease.
        if (!d.Run(d.submit(&d.frame, &pair, &owner))) return false;
        d.copying = true;
    } else if (d.status().inFlight && !d.Run(d.poll(d.generation))) return false;
    if (d.status().inFlight) return true;
    auto result = d.outcome();
    if (!(result.frame == d.frame) || !d.queue || result.transfer != Result::Complete) return false;
    if (!d.waiting) {
        s.compositor->PostPresentHandoff();
        if (FAILED(d.queue->Signal(d.fence.Get(), d.frame.number))) return false;
        d.waiting = true;
    }
    auto completed = d.fence->GetCompletedValue();
    if (completed == UINT64_MAX) return false;
    if (completed < d.frame.number) return true;
    if (s.stopping.load()) s.compositor->ClearLastSubmittedFrame();
    else {
        SampleVr(s, t);
        if (!t.valid) return true;
    }
    d.retired = d.frame.number;
    if (!d.drain(false)) return false;
    d.waiting = d.copying = false;
    t.accepted = result.status == SubmissionStatus::Submitted;
    if (t.accepted) ++t.pairs;
    return true;
}

template<class Compositor>
bool SubmitVr(Compositor& compositor, void* const* eyes) {
    const vr::VRTextureBounds_t bounds{0,1,1,0};
    bool accepted = true;
    for (int i = 0; i < 2; ++i) {
        vr::Texture_t texture{eyes[i], vr::TextureType_DirectX, vr::ColorSpace_Auto};
        if (compositor.Submit(static_cast<vr::EVREye>(i), &texture, &bounds) != vr::VRCompositorError_None)
            accepted = false;
    }
    compositor.PostPresentHandoff();
    return accepted;
}

bool OpenVr(Session& s, Tracking& t) {
    if (s.eyes[0]) {
        if (s.client->d3d12) return Vr12(s, t);
        t.accepted = SubmitVr(*s.compositor, s.eyes);
        if (t.accepted) ++t.pairs;
    }
    SampleVr(s, t);
    return true;
}

bool Close(Session& s, bool final) {
    auto& h = s.host;
    auto& d = s.plugin;
    if (h.token) {
        h.stop(h.token);
        h.event()(0, h.token);
        if (!h.release(h.token)) return false;
        h.token = nullptr;
    }
    if (d.started && d.report().phase != XRPhase::Closed) {
        if (!d.Run(d.xr(d.generation, XRStep::Stop, nullptr, nullptr, nullptr)) ||
            d.report().phase != XRPhase::Closed) return false;
    }
    if (s.client->d3d12 && d.generation && !d.drain(final)) return false;
    d.started = d.copying = false;
    d.queue = nullptr;
    for (auto& eye : d.targets) eye.Reset();
    d.fence.Reset();
    if (s.system) {
        s.compositor->ClearLastSubmittedFrame();
        vr::VR_Shutdown();
        s.system = nullptr;
#ifdef __MINGW32__
        s.eyeToHead = nullptr;
#endif
    }
    return true;
}

void WINAPI Present(int) {
    auto& s = *session;
    if (!s.pending.load(std::memory_order_acquire)) return;
    auto& client = *s.client;
    auto& t = client.tracking;
    t.valid = t.accepted = false;
    if (s.stopping.load()) {
        if (s.plugin.copying && s.system && !client.failed) client.failed = !Vr12(s, t);
        if (client.failed && s.plugin.copying && s.system && !s.plugin.waiting && !s.plugin.status().inFlight)
            s.plugin.copying = false;
        if (!s.system || !s.plugin.copying) s.drained = Close(s, true);
    } else if (client.backend == Backend::OpenVR) {
        client.failed = !OpenVr(s, t);
    } else if (!(client.d3d12 ? Xr12(s, t) : Xr11(s, t))) {
        if (s.automatic && !t.pairs && Close(s, false)) {
            client.bootstrap = false;
            s.retry = true;
        } else client.failed = true;
    }
    s.pending.store(false, std::memory_order_release);
}

HMODULE UnityPluginModule() {
    // Keep one reference until the last render callback has drained, whether
    // Unity preloaded the plugin or we need to open the staged file ourselves.
    HMODULE module{};
    if (GetModuleHandleExW(0, L"UgevrUnityD3D12.dll", &module)) return module;
    wchar_t file[32768]{};
    const auto length = GetModuleFileNameW(nullptr, file, 32768);
    if (!length || length >= 32768) return nullptr;
    std::wstring path(file, length);
    const auto extension = path.find_last_of(L'.');
    if (extension == std::wstring::npos || extension <= path.find_last_of(L'\\')) return nullptr;
    path.resize(extension);
#if defined(_M_IX86)
    path += L"_Data\\Plugins\\x86\\UgevrUnityD3D12.dll";
#else
    path += L"_Data\\Plugins\\x86_64\\UgevrUnityD3D12.dll";
#endif
    return LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
}

// Keep the process-default system directory and registry view for WOW64 players.
std::wstring LoaderPath() {
    wchar_t path[32768]{};
    auto n = GetEnvironmentVariableW(L"UGEVR_OPENXR_LOADER", path, 32768);
    if (n && n < 32768 && path[1] == L':' && path[2] == L'\\' &&
        !_wcsicmp(wcsrchr(path,L'\\') + 1,L"openxr_loader.dll")) return path;
    if (!GetSystemDirectoryW(path, MAX_PATH)) return {};
    return std::wstring(path) + L"\\openxr_loader.dll";
}
bool Manifest() {
    wchar_t path[32768]{};
    DWORD bytes = sizeof(path);
    auto n = GetEnvironmentVariableW(L"XR_RUNTIME_JSON", path, 32768);
    if (n >= 32768 || (!n && RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Khronos\\OpenXR\\1",
            L"ActiveRuntime", RRF_RT_REG_SZ, nullptr, path, &bytes) != ERROR_SUCCESS)) return false;
    const auto len = wcslen(path);
    if (len <= 5 || _wcsicmp(path + len - 5, L".json")) return false;
    if (path[1] == L':' && (path[2] == L'\\' || path[2] == L'/'))
        return GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES;
    // Under Linux/Proton, XR_RUNTIME_JSON is a POSIX path exposed on Wine's Z: drive.
    if (path[0] == L'/') {
        std::wstring winePath = L"Z:";
        winePath.reserve(len + 2);
        for (size_t i = 0; i < len; ++i)
            winePath.push_back(path[i] == L'/' ? L'\\' : path[i]);
        if (GetFileAttributesW(winePath.c_str()) != INVALID_FILE_ATTRIBUTES) return true;
        if (auto ntdll = GetModuleHandleW(L"ntdll.dll"); ntdll && GetProcAddress(ntdll, "wine_get_version"))
            return true;
    }
    return false;
}
} // namespace

bool Transport::Start(int graphics, IssueEvent issue, bool motion, bool spaceWarp) {
    if (graphics != 2 && graphics != 18) return false;
    session = new Session;
    auto& s = *session;
    s.client = this;
    s.motion = motion;
    s.requestWarp = spaceWarp;
    s.issue = issue;
    d3d12 = graphics == 18;
    if (d3d12) {
        s.library = UnityPluginModule();
        // Loading a DLL alone does not grant access to Unity's queue. Bind
        // requires a live generation from UnityPluginLoad or XRSDKPreInit.
        if (!s.plugin.Bind(s.library)) return false;
    }
    char value[16]{};
    auto n = GetEnvironmentVariableA("UGEVR_VR_RUNTIME", value, sizeof(value));
    if (n >= sizeof(value)) return false;
    if (!n) {
        n = GetEnvironmentVariableA("UGEVR_FRAME_RUNTIME", value, sizeof(value));
        if (n >= sizeof(value)) return false;
    }
    std::string preference = n ? value : "auto";
    s.automatic = preference == "auto";
    bool manifest = Manifest();
    bool available = false;
    if (SelectBackend(preference, manifest, true) == Backend::OpenXR) {
        s.path = LoaderPath();
        constexpr DWORD flags = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32;
        if (d3d12) {
            s.loader = LoadLibraryExW(s.path.c_str(), nullptr, flags);
            available = s.loader != nullptr;
        } else if (GetFileAttributesW(s.path.c_str()) != INVALID_FILE_ATTRIBUTES) {
            wchar_t file[32768]{};
            auto len = GetModuleFileNameW(GetModuleHandleW(L"UgevrIl2CppPlayer.dll"), file, 32768);
            if (len && len < 32768) {
                const auto path = std::wstring(file).substr(0, std::wstring(file).find_last_of(L'\\') + 1);
                s.library = LoadLibraryExW((path + L"UGEVR.OpenXR.dll").c_str(), nullptr, flags);
                available = s.host.Bind(s.library);
            }
        }
    }
    const auto selected = SelectBackend(preference, manifest, available);
    if (selected == Backend::Invalid) return false;
    backend = selected;
    bootstrap = backend == Backend::OpenXR && !d3d12;
    return backend == Backend::OpenXR || (backend == Backend::OpenVR && StartVr(s));
}

MotionCapture Transport::CaptureForEye(unsigned eye) const {
    if (!session || session->pending.load(std::memory_order_acquire) || eye > 1 ||
        d3d12 || backend != Backend::OpenXR || !session->warpAvailable) return {};
    const auto number = session->prediction.frame.number;
    if (!number || number > INT_MAX) return {};
    return {session->host.capture(), session->host.token, static_cast<int>(number) * (eye ? -1 : 1)};
}

void Transport::Schedule(const Il2CppStereoSubmission& pair, const WarpSample* sample,
                         const XRSpaceWarpFrame* snapshots) {
    auto& s = *session;
    if (s.plugin.copying || pair.status != Il2CppStereoHostStatus::Ok || !pair.hasValidLease) return Schedule();
    bool warp = false;
    if (backend == Backend::OpenXR && s.requestWarp && pair.spaceWarpActive && pair.HasWarpInputs()) {
        if (d3d12 && snapshots && snapshots->motion[0] == pair.leftMotionTexturePtr &&
            snapshots->motion[1] == pair.rightMotionTexturePtr) {
            s.snapshots = *snapshots;
            warp = true;
        } else if (!d3d12 && s.warpAvailable && sample && sample->continuity && sample->continuity <= 2) {
            s.depth = {static_cast<ID3D11Texture2D*>(pair.leftNativeDepthBufferPtr),
                       static_cast<ID3D11Texture2D*>(pair.rightNativeDepthBufferPtr),
                       pair.coordinatorReport.nearClip, pair.coordinatorReport.farClip, pair.reversedZ};
            s.sample = *sample;
            warp = true;
        }
    }
    Enqueue(pair.leftNativeTexturePtr, pair.rightNativeTexturePtr, warp);
}

void Transport::Schedule(void* left, void* right) {
    Enqueue(left, right, false);
}

void Transport::Enqueue(void* left, void* right, bool warp) {
    auto& s = *session;
    if (!s.plugin.copying) {
        s.useWarp = warp;
        s.eyes[0] = left;
        s.eyes[1] = right;
    }
    s.pending.store(true, std::memory_order_release);
    s.issue(Present, d3d12 ? s.plugin.eventId : 0);
}

bool Transport::Join() {
    if (!session) return true;
    auto& s = *session;
    if (s.pending.load(std::memory_order_acquire)) return false;
    if (s.retry) {
        s.retry = false;
        backend = Backend::OpenVR;
        failed = !StartVr(s);
    }
    if (s.plugin.copying && !failed) { Schedule(); return false; }
    return true;
}

void Transport::Vibrate(unsigned hand, float amplitude) {
    if (!session || hand > 1) return;
    auto& s = *session;
    if (s.system) {
        if (s.devices[hand] < vr::k_unMaxTrackedDeviceCount && amplitude > 0)
            s.system->TriggerHapticPulse(s.devices[hand], 0, static_cast<unsigned short>(3999 * amplitude));
    } else if (d3d12) {
        if (s.plugin.haptic) s.plugin.haptic(hand, amplitude, s.prediction.frame.displayTime);
    } else if (s.host.haptic) s.host.haptic(s.host.token, hand, amplitude, amplitude > 0 ? 30000000 : 0, 0, s.prediction.frame.displayTime);
}

bool Transport::Stop(bool canIssue) {
    if (!session) return true;
    auto& s = *session;
    s.stopping.store(true);
    for (int i = 0; i < 100; ++i) {
        if (!s.pending.load(std::memory_order_acquire)) {
            if (s.drained || (!s.host.token && !s.plugin.started && !s.plugin.copying && Close(s, true))) {
                if (s.library) FreeLibrary(s.library);
                if (s.loader) FreeLibrary(s.loader);
                session = nullptr;
                delete &s;
                return true;
            }
            if (!canIssue) return false;
            Schedule();
        }
        Sleep(1);
    }
    return false; // Keep the callback, session and lease alive if Unity stopped pumping.
}
} // namespace ugevr::il2cpp
