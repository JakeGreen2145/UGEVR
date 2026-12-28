// Controller-owned native OpenVR session. Only the Unity window thread may
// enter IL2CPP. The render callback borrows the eye pair until it signals done.
#define NOMINMAX
#include "Il2CppCameraDiscovery.h"
#include "Il2CppBridgeSupport.h"
#include "Il2CppStereoRuntimeAbi.h"
#include "Il2CppSrpDiscovery.h"
#include "Il2CppPlayerView.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace {
using namespace ugevr::il2cpp;
using Status = Il2CppRuntimeStatus;
using RenderEvent = void (WINAPI*)(int);
using IssueEvent = void (*)(RenderEvent, int);
using GetInt = int (*)();
using GetBool = bool (*)();
using ReadView = void (*)(void*, Il2CppMat4*);

struct RenderQueue {
    vr::IVRCompositor* compositor = nullptr;
    std::atomic<bool> pending{false};
    std::atomic<bool> stopping{false};
    vr::TrackedDevicePose_t pose{};
    void* textures[2]{};
    uint64_t pairs = 0;
    bool accepted = false;
} queue;

void WINAPI Present(int submit) {
    if (!queue.pending.load(std::memory_order_acquire)) return;
    queue.accepted = false;
    if (submit && !queue.stopping.load()) {
        const vr::VRTextureBounds_t bounds{0, 1, 1, 0};
        bool ok = true;
        for (int eye = 0; eye < 2; ++eye) {
            vr::Texture_t texture{queue.textures[eye], vr::TextureType_DirectX, vr::ColorSpace_Auto};
            if (queue.compositor->Submit(static_cast<vr::EVREye>(eye), &texture, &bounds) != vr::VRCompositorError_None)
                ok = false;
        }
        queue.compositor->PostPresentHandoff();
        if (ok) ++queue.pairs;
        queue.accepted = ok;
    }
    queue.pose = {};
    if (!queue.stopping.load() &&
        queue.compositor->WaitGetPoses(&queue.pose, 1, nullptr, 0) != vr::VRCompositorError_None)
        queue.pose = {};
    queue.pending.store(false, std::memory_order_release);
}

struct Player {
    Il2CppRuntimeApi api;
    Il2CppCameraDiscovery cameras;
    Il2CppCameraDiscoverySnapshot snapshot;
    IssueEvent issue = nullptr;
    GetInt frameCount = nullptr;
    GetBool xrActive = nullptr;
    ReadView readView = nullptr;
    const MethodInfo* getTarget = nullptr;
    void* (*nativeTarget)(void*) = nullptr;
    const char* pipeline = "unknown";
    const MethodInfo* getMain = nullptr;
    const MethodInfo* xrSettings = nullptr;
    const MethodInfo* xrManager = nullptr;
    const MethodInfo* activeLoader = nullptr;
    uint64_t nextLoaderCheck = 0;
    vr::IVRSystem* system = nullptr;
    Il2CppMat4 origin{};
    uint64_t lease = 0, pairs = 0, lastHeartbeat = 0;
    int lastFrame = -1;
    bool initialized = false, active = false, stopped = false, retainTilt = false;
    char version[32]{}, unitsText[32]{"1"}, scale[24]{"auto"};
    float units = 1;
    uint32_t width = 0, height = 0;
    UgevrIl2CppFrameDescC frame{};
    std::wstring statusPath;
    char run[37]{};

    Player() {
        wchar_t directory[32768]{};
        auto n = GetEnvironmentVariableW(L"UGEVR_SESSION_DIRECTORY", directory, 32768);
        if (n && n < 32768 && GetEnvironmentVariableA("UGEVR_SESSION_ID", run, 37) == 36 &&
            strspn(run, "0123456789abcdef-") == 36)
            statusPath = std::wstring(directory) + L"\\injector-status.yaml";
        char value[32]{};
        if (GetEnvironmentVariableA("UGEVR_TRACKING_UNITS", value, 32) < 32 && value[0]) {
            units = std::strtof(value, nullptr);
            strcpy_s(unitsText, value);
        }
        retainTilt = GetEnvironmentVariableA("UGEVR_TRACKING_TILT", value, 32) == 4 && !strcmp(value, "true");
        const auto length = GetEnvironmentVariableA("UGEVR_RENDER_SCALE", value, 32);
        if (length && length < sizeof(scale)) strcpy_s(scale, value);
    }

    void Report(const char* error = "") {
        const auto now = GetTickCount64();
        if (statusPath.empty() || (!*error && now - lastHeartbeat < 500)) return;
        lastHeartbeat = now;
        const auto temp = statusPath + L".tmp";
        FILE* file = nullptr;
        if (_wfopen_s(&file, temp.c_str(), L"wb")) return;
        const char* ready = system && !stopped ? "true" : "false";
        fprintf(file, "schema_version: 1\nrun_id: %s\nprocess_id: %lu\nruntime: openvr\n"
            "engine_ready: %s\nruntime_ready: %s\nrendering_active: %s\nsubmitted_pairs: %llu\n"
            "acknowledged_revision: 0\nunity_version: \"%s\"\ninitialization_error: \"%s\"\n",
            run, GetCurrentProcessId(), initialized ? "true" : "false", ready,
            active && !stopped ? "true" : "false", pairs, version, error);
        fprintf(file, "render_pipeline: %s\n", pipeline);
        if (system && !stopped)
            fprintf(file, "Tracking_UnitsPerMeter: %s\nTracking_RetainGamePitchAndRoll: %s\n"
                "render_scale: %s\nrecommended_width: %u\nrecommended_height: %u\neye_width: %d\neye_height: %d\n",
                unitsText, retainTilt ? "true" : "false", scale, width, height, frame.width, frame.height);
        if (!fclose(file)) MoveFileExW(temp.c_str(), statusPath.c_str(), MOVEFILE_REPLACE_EXISTING);
    }

    bool Retire() {
        if (queue.pending.load(std::memory_order_acquire)) return false;
        if (lease) {
            if (UgevrIl2Cpp_RetireFrameLease(lease) != UgevrIl2CppAbi_Ok) return false;
            lease = 0;
        }
        pairs = queue.pairs;
        active = queue.accepted;
        return true;
    }

    void Stop(const char* error) {
        stopped = true;
        queue.stopping.store(true);
        // Unity may be shutting down without pumping another render event.
        // Never free textures from under a callback or wait indefinitely.
        for (int i = 0; i < 100 && queue.pending.load(); ++i) Sleep(1);
        if (Retire()) {
            if (system) {
                queue.compositor->ClearLastSubmittedFrame();
                vr::VR_Shutdown();
                system = nullptr;
            }
            // WM_DESTROY can arrive after Unity has torn down the domain.
            if (api.Module() && GetModuleHandleW(L"GameAssembly.dll") == api.Module() && api.GetDomain()) {
                if (initialized) UgevrIl2Cpp_Shutdown();
                cameras.Reset();
            }
        }
        Report(error);
    }

    const MethodInfo* Getter(Il2CppClass* klass, const char* name) {
        const MethodInfo* method = nullptr;
        api.FindMethod(klass, name, 0, &method, false);
        return method;
    }

    // Use a retained managed getter through IL2CPP when Unity 6 returns a
    // native Object pointer. Never cast that pointer to an Il2CppObject.
    static Il2CppStatus __cdecl Target(void* user, void* camera, void** result) {
        auto& player = *static_cast<Player*>(user);
        if (!player.getTarget) {
            // A null native result is unambiguous. Never lose an existing
            // non-null target by restoring it as a null managed reference.
            void* self = nullptr;
            if (player.api.TryReadCachedNativePtr(static_cast<Il2CppObject*>(camera), &self) != Status::Ok ||
                player.nativeTarget(self)) return Il2CppSymbolUnavailable;
            *result = nullptr;
            return Il2CppOk;
        }
        Il2CppObject* object = nullptr;
        if (player.api.InvokeMethod(player.getTarget, camera, nullptr, &object) != Status::Ok)
            return Il2CppSymbolUnavailable;
        *result = object;
        return Il2CppOk;
    }

    bool XrRunning() {
        if (xrActive && xrActive()) return true;
        if (!xrSettings || !xrManager || !activeLoader || GetTickCount64() < nextLoaderCheck) return false;
        nextLoaderCheck = GetTickCount64() + 500;
        Il2CppObject *settings = nullptr, *manager = nullptr, *loader = nullptr;
        void* live = nullptr;
        return api.InvokeMethod(xrSettings, nullptr, nullptr, &settings) == Status::Ok && settings &&
               api.InvokeMethod(xrManager, settings, nullptr, &manager) == Status::Ok && manager &&
               api.InvokeMethod(activeLoader, manager, nullptr, &loader) == Status::Ok && loader &&
               api.TryReadCachedNativePtr(loader, &live) == Status::Ok;
    }

    bool Initialize() {
        auto module = GetModuleHandleW(L"GameAssembly.dll");
        if (!module) return false;
        const auto domain = reinterpret_cast<Il2CppDomain* (*)()>(GetProcAddress(module, "il2cpp_domain_get"));
        const auto current = reinterpret_cast<Il2CppThread* (*)()>(GetProcAddress(module, "il2cpp_thread_current"));
        if (!domain || !domain() || (current && !current())) return false;
        if (api.Initialize(module) != Status::Ok || !api.FindUnityClass("Camera")) return false;
        const auto resolve = api.Exports().resolve_icall;
        if (!resolve) return false;
        frameCount = ResolveSingle<GetInt>(resolve, "UnityEngine.Time::get_frameCount");
        if (frameCount && frameCount() < 2) return false;
        xrActive = ResolveSingle<GetBool>(resolve, "UnityEngine.XR.XRSettings::get_isDeviceActive");
        if (!xrActive) xrActive = ResolveSingle<GetBool>(resolve, "UnityEngine.VR.VRSettings::get_isDeviceActive");
        constexpr auto management = "UnityEngine.XR.Management";
        auto* settings = api.FindUnityClass("XRGeneralSettings", management, management);
        auto* manager = api.FindUnityClass("XRManagerSettings", management, management);
        xrSettings = Getter(settings, "get_Instance");
        xrManager = Getter(settings, "get_Manager");
        activeLoader = Getter(manager, "get_activeLoader");
        if (XrRunning()) { Stop("Unity XR is already active"); return false; }
        auto graphics = ResolveSingle<GetInt>(resolve, "UnityEngine.SystemInfo::GetGraphicsDeviceType");
        if (!graphics) graphics = ResolveSingle<GetInt>(resolve, "UnityEngine.SystemInfo::get_graphicsDeviceType");
        if (!graphics || graphics() != 2) { Stop("Native IL2CPP stereo requires D3D11"); return false; }
        issue = ResolveSingle<IssueEvent>(resolve, "UnityEngine.GL::GLIssuePluginEvent");
        // IssuePluginEvent(int) is a different, obsolete ABI.
        if (!issue) issue = ResolveSingle<IssueEvent>(resolve, "UnityEngine.GL::GLIssuePluginEvent(System.IntPtr,System.Int32)");
        readView = ResolveSingle<ReadView>(resolve, "UnityEngine.Camera::get_worldToCameraMatrix_Injected");
        // Unity 6 can return names through an injected span instead of a
        // managed string. Camera selection does not require object names.
        if (!issue || !readView || cameras.Initialize(api, Il2CppCameraDiscovery::kDefaultArrayDataOffset,
                false) != Status::Ok) {
            Stop("Missing Unity render event or camera capabilities");
            return false;
        }
        Il2CppObject* text = nullptr;
        std::wstring value;
        const auto* getVersion = Getter(api.FindUnityClass("Application"), "get_unityVersion");
        if (api.InvokeMethod(getVersion, nullptr, nullptr, &text) == Status::Ok &&
            api.ReadStringUtf16(reinterpret_cast<Il2CppString*>(text), &value) == Status::Ok && value.size() < sizeof(version)) {
            for (size_t i = 0; i < value.size(); ++i)
                version[i] = value[i] <= 127 ? static_cast<char>(value[i]) : '?';
        }
        if (!version[0] && cameras.AbiMode() == Il2CppCameraAbiMode::Marshalled6000) {
            // Unity 6 changed the string return ABI. Do not invoke the old
            // Application getter if its managed wrapper has been stripped.
            wchar_t file[MAX_PATH]{};
            auto n = GetModuleFileNameW(GetModuleHandleW(L"UnityPlayer.dll"), file, MAX_PATH);
            const auto size = n && n < MAX_PATH ? GetFileVersionInfoSizeW(file, nullptr) : 0;
            if (size && size <= 1024 * 1024) {
                std::vector<char> bytes(size);
                VS_FIXEDFILEINFO* info = nullptr;
                UINT length = 0;
                if (GetFileVersionInfoW(file, 0, size, bytes.data()) &&
                    VerQueryValueW(bytes.data(), L"\\", reinterpret_cast<void**>(&info), &length) &&
                    length >= sizeof(*info) && info->dwSignature == VS_FFI_SIGNATURE &&
                    HIWORD(info->dwProductVersionMS) == 6000)
                    sprintf_s(version, "6000.%u.%u", LOWORD(info->dwProductVersionMS), HIWORD(info->dwProductVersionLS));
            }
            if (!version[0]) { Stop("Unity 6 version unavailable"); return false; }
        }
        auto* camera = api.FindUnityClass("Camera");
        getMain = Getter(camera, "get_main");
        getTarget = Getter(camera, "get_targetTexture");
        Il2CppFallbackTable fallback{};
        fallback.size = sizeof(fallback);
        fallback.user = this;
        if (cameras.AbiMode() == Il2CppCameraAbiMode::Marshalled6000)
            nativeTarget = ResolveSingle<decltype(nativeTarget)>(resolve, "UnityEngine.Camera::get_targetTexture_Injected");
        if (getTarget || nativeTarget) fallback.cameraGetTargetTexture = Target;
        UgevrIl2CppInitParams init{};
        init.structSize = sizeof(init);
        init.abiVersion = UGEVR_IL2CPP_STEREO_ABI_VERSION;
        init.gameAssemblyModule = module;
        init.unityVersionOverride = version;
        init.fallbacks = &fallback;
        if (UgevrIl2Cpp_Initialize(&init) != UgevrIl2CppAbi_Ok) {
            Stop("Unity version or retained stereo methods unavailable");
            return false;
        }
        frame.structSize = sizeof(frame);
        frame.abiVersion = init.abiVersion;
        frame.antiAliasing = 1;
        frame.graphicsFormat = frame.legacyFormat = frame.depthStencilFormat = -1;
        if (resolve("UnityEngine.RenderTexture::SetColorFormat") || resolve("UnityEngine.RenderTexture::SetColorFormat_Injected"))
            frame.graphicsFormat = 8; // R8G8B8A8_UNorm
        if (resolve("UnityEngine.RenderTexture::set_depth") || resolve("UnityEngine.RenderTexture::set_depth_Injected"))
            frame.depthBits = 24;
        else frame.depthStencilFormat = 92; // D24_UNorm_S8_UInt
        const bool modern = cameras.AbiMode() == Il2CppCameraAbiMode::Marshalled6000;
        frame.viewMatrixRestoreMode = resolve(modern ? "UnityEngine.Camera::ResetWorldToCameraMatrix_Injected" :
            "UnityEngine.Camera::ResetWorldToCameraMatrix") ? 1 : 2;
        frame.projectionMatrixRestoreMode = resolve(modern ? "UnityEngine.Camera::ResetProjectionMatrix_Injected" :
            "UnityEngine.Camera::ResetProjectionMatrix") ? 1 : 2;
        initialized = true;
        return true;
    }

    bool StartOpenVr() {
        vr::EVRInitError error{};
        system = vr::VR_Init(&error, vr::VRApplication_Scene);
        queue.compositor = system ? vr::VRCompositor() : nullptr;
        if (!queue.compositor) {
            if (system) vr::VR_Shutdown();
            system = nullptr;
            Stop("OpenVR compositor unavailable");
            return false;
        }
        system->GetRecommendedRenderTargetSize(&width, &height);
        if (!width || !height || width > 65536 || height > 65536) {
            Stop("Invalid recommended eye dimensions");
            return false;
        }
        if (!strcmp(scale, "auto")) {
            const float factor = std::min(1.f, 1400.f / std::max(width, height));
            frame.width = std::max(1, static_cast<int>(width * factor));
            frame.height = std::max(1, static_cast<int>(height * factor));
        } else {
            const auto factor = std::strtod(scale, nullptr);
            if (!(factor >= .25 && factor <= 2)) { Stop("Invalid eye scale"); return false; }
            frame.width = static_cast<int>(std::round(width * factor));
            frame.height = static_cast<int>(std::round(height * factor));
        }
        return true;
    }

    void Eye(vr::EVREye eye, const Il2CppMat4& headView, const Il2CppCameraInfo& camera,
             Il2CppMat4& eyeView, Il2CppMat4& projection) {
        const auto offset = view::Pose(system->GetEyeToHeadTransform(eye), units);
        eyeView = view::Product(view::InverseRigid(offset), headView);
        float l, r, t, b;
        system->GetProjectionRaw(eye, &l, &r, &t, &b);
        projection = view::Projection(l, r, t, b, camera.nearClip, camera.farClip);
    }

    void Schedule(bool submit) {
        queue.pending.store(true, std::memory_order_release);
        issue(Present, submit ? 1 : 0);
    }

    void Tick() {
        if (!initialized && !Initialize()) return;
        if (!Retire()) { active = false; return; }
        if (XrRunning()) { Stop("Unity XR became active"); return; }
        if (frameCount) {
            const int frameNumber = frameCount();
            if (lastFrame == frameNumber) return;
            lastFrame = frameNumber;
        }
        if (cameras.Discover(snapshot) != Status::Ok || !snapshot.PrimaryCamera()) { active = false; return; }
        const auto& camera = *snapshot.PrimaryCamera();
        auto* managed = camera.managedObject;
        if (!managed) {
            void* ptr = nullptr;
            if (api.InvokeMethod(getMain, nullptr, nullptr, &managed) != Status::Ok ||
                api.TryReadCachedNativePtr(managed, &ptr) != Status::Ok || ptr != camera.nativePtr) return;
        }
        // SRP identity is advisory. A stripped or custom pipeline can still
        // implement Camera.Render. Never infer Built-in from a missing getter.
        UgevrIl2CppSrpInfoC srp{};
        srp.structSize = sizeof(srp);
        srp.abiVersion = frame.abiVersion;
        pipeline = "unknown";
        if (UgevrIl2Cpp_PollSrp(&srp) == UgevrIl2CppAbi_Ok) {
            switch (static_cast<Il2CppSrpKind>(srp.kind)) {
            case Il2CppSrpKind::BuiltIn: pipeline = "built_in"; break;
            case Il2CppSrpKind::URP: pipeline = "urp"; break;
            case Il2CppSrpKind::HDRP: pipeline = "hdrp"; break;
            case Il2CppSrpKind::CustomSrp: pipeline = "custom_srp"; break;
            default: break;
            }
        }
        if (!system && !StartOpenVr()) return;
        if (!queue.pose.bPoseIsValid || !queue.pose.bDeviceIsConnected) { Schedule(false); return; }
        const auto head = view::Pose(queue.pose.mDeviceToAbsoluteTracking, units);
        if (!head.IsFinite()) return;
        if (!origin.m[15]) origin = head;
        Il2CppMat4 base{};
        readView(cameras.AbiMode() == Il2CppCameraAbiMode::Marshalled6000 ? camera.nativePtr : managed, &base);
        const auto headView = view::Product(view::InverseRigid(head),
            view::Product(origin, retainTilt ? base : view::LevelCamera(base)));
        Eye(vr::Eye_Left, headView, camera, frame.leftWorldToCameraMatrix, frame.leftProjectionMatrix);
        Eye(vr::Eye_Right, headView, camera, frame.rightWorldToCameraMatrix, frame.rightProjectionMatrix);
        frame.overrideCamera = managed;
        UgevrIl2CppSubmissionC result{};
        result.structSize = sizeof(result);
        result.abiVersion = frame.abiVersion;
        auto status = UgevrIl2Cpp_RenderStereoFrame(&frame, &result);
        if (result.hasValidLease) {
            lease = result.leaseToken;
            queue.textures[0] = result.leftNativeTexturePtr;
            queue.textures[1] = result.rightNativeTexturePtr;
            Schedule(status == UgevrIl2CppAbi_Ok && result.restoredCleanly && queue.textures[0] && queue.textures[1]);
        }
        if (status != UgevrIl2CppAbi_Ok && status != UgevrIl2CppAbi_DestroyedObject &&
            status != UgevrIl2CppAbi_NoPrimaryCamera)
            Stop("Stereo rendering failed or pipeline does not support camera rendering");
    }
};
} // namespace

extern "C" __declspec(dllexport) void __cdecl UgevrIl2CppTick(bool stopping) noexcept {
    // Destructors must never call Unity after GameAssembly has unloaded.
    static Player* player = nullptr;
    try {
        if (!player) player = new Player;
        if (player->stopped || player->statusPath.empty()) return;
        if (stopping) player->Stop("");
        else {
            player->Tick();
            player->Report();
        }
    } catch (...) {
        OutputDebugStringW(L"UGEVR native IL2CPP session failed\n");
    }
}
