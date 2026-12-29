// Controller-owned native VR session. Only the Unity window thread may
// enter IL2CPP. The render callback borrows the eye pair until it signals done.
#define NOMINMAX
#include "Il2CppCameraDiscovery.h"
#include "Il2CppBridgeSupport.h"
#include "Il2CppStereoRuntimeAbi.h"
#include "Il2CppSrpDiscovery.h"
#include "Il2CppMotionInput.h"
#include "Il2CppScreenUi.h"
#include "Il2CppPlayerPerformance.h"
#include <optional>
#include <charconv>
#include <string_view>
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace {
using namespace ugevr::il2cpp;
using Status = Il2CppRuntimeStatus;
using GetInt = int (*)();
using GetBool = bool (*)();
using ReadView = void (*)(void*, Il2CppMat4*);

struct Player {
    Il2CppRuntimeApi api;
    Il2CppCameraDiscovery cameras;
    Il2CppCameraDiscoverySnapshot snapshot;
    IssueEvent issue = nullptr;
    GetInt frameCount = nullptr;
    GetBool xrActive = nullptr;
    ReadView readView = nullptr, readProjection = nullptr;
    Portal portal;
    uint64_t recenterRevision{}, nextRecenterPoll{};
    std::wstring commandPath;
    const MethodInfo* getTarget = nullptr;
    void* (*nativeTarget)(void*) = nullptr;
    const char* pipeline = "unknown";
    const MethodInfo* getMain = nullptr;
    const MethodInfo* xrSettings = nullptr;
    const MethodInfo* xrManager = nullptr;
    const MethodInfo* activeLoader = nullptr;
    uint64_t nextLoaderCheck = 0;
    Transport transport;
    MotionInput motion;
    std::optional<ScreenUi> ui;
    int graphicsApi{};
    bool started{};
    Il2CppMat4 origin{};
    uint64_t lease = 0, pairs = 0, lastHeartbeat = 0;
    LARGE_INTEGER qpcFreq{}, lastTickStamp{};
    float lastFrameTimeMs = 0.0f;
    UgevrIl2CppPerformanceResultC perfResult{};
    PlayerPerformance performance;
    int lastFrame = -1;
    bool initialized = false, active = false, stopped = false, retainTilt = false, standalone = false;
    bool wantDynamicRes = true;
    char version[32]{}, unitsText[32]{"1"}, scale[24]{"auto"};
    float units = 1;
    uint32_t width = 0, height = 0;
    UgevrIl2CppFrameDescC frame{};
    std::wstring statusPath;
    char run[37]{};

    static bool ReadFlagEnv(const char* name, bool fallback, bool* wasSet = nullptr) noexcept {
        char buf[32]{};
        const DWORD n = GetEnvironmentVariableA(name, buf, static_cast<DWORD>(sizeof(buf)));
        if (!n || n >= sizeof(buf)) {
            if (wasSet) *wasSet = false;
            return fallback;
        }
        if (wasSet) *wasSet = true;
        if (!_stricmp(buf, "1") || !_stricmp(buf, "true") || !_stricmp(buf, "on") || !_stricmp(buf, "yes")) return true;
        if (!_stricmp(buf, "0") || !_stricmp(buf, "false") || !_stricmp(buf, "off") || !_stricmp(buf, "no")) return false;
        return false;
    }

    Player() {
        QueryPerformanceFrequency(&qpcFreq);
        bool canonicalSet = false;
        wantDynamicRes = ReadFlagEnv("UGEVR_DYNAMIC_RESOLUTION", true, &canonicalSet);
        if (!canonicalSet) wantDynamicRes = ReadFlagEnv("UGEVR_SRP_DYNAMIC_RESOLUTION", true, &canonicalSet);
        if (!canonicalSet) wantDynamicRes = ReadFlagEnv("UGEVR_DYNRES_ENABLED", true);
        standalone = ReadFlagEnv("UGEVR_FRAME_STANDALONE", false);
        wchar_t directory[32768]{};
        auto n = GetEnvironmentVariableW(L"UGEVR_SESSION_DIRECTORY", directory, 32768);
        bool hasRun = GetEnvironmentVariableA("UGEVR_SESSION_ID", run, 37) == 36 &&
            strspn(run, "0123456789abcdef-") == 36;
        if (!hasRun) {
            hasRun = GetEnvironmentVariableA("UGEVR_FRAME_OPENXR_ID", run, 37) == 36 &&
                strspn(run, "0123456789abcdef-") == 36;
        }
        if (n && n < 32768 && hasRun) {
            statusPath = std::wstring(directory) + L"\\injector-status.yaml";
            commandPath = std::wstring(directory) + L"\\command.txt";
        }
        char value[32]{};
        if (GetEnvironmentVariableA("UGEVR_TRACKING_UNITS", value, 32) < 32 && value[0]) {
            units = std::strtof(value, nullptr);
            if (units > 0 && std::isfinite(units)) strcpy_s(unitsText, value);
            else units = 1;
        }
        retainTilt = GetEnvironmentVariableA("UGEVR_TRACKING_TILT", value, 32) == 4 && !strcmp(value, "true");
        if ((GetEnvironmentVariableA("UGEVR_VR_RUNTIME", value, 32) == 6 && !strcmp(value, "openxr")) ||
            (GetEnvironmentVariableA("UGEVR_FRAME_RUNTIME", value, 32) == 6 && !strcmp(value, "openxr")))
            transport.backend = Backend::OpenXR;
        const auto length = GetEnvironmentVariableA("UGEVR_RENDER_SCALE", value, 32);
        if (length && length < sizeof(scale)) strcpy_s(scale, value);
    }

    // Only acknowledge a standalone recenter for this session. Never
    // acknowledge unrelated live-edit commands the native player cannot apply.
    uint64_t RecenterRequest() {
        if (!portal.enabled || !portal.recenter || commandPath.empty() || GetTickCount64() < nextRecenterPoll)
            return 0;
        nextRecenterPoll = GetTickCount64() + 250;
        FILE* file{};
        if (_wfopen_s(&file, commandPath.c_str(), L"rb")) return 0;
        char data[1024]{};
        const auto n = fread(data,1,sizeof(data),file);
        fclose(file);
        if (!n || n == sizeof(data)) return 0;
        std::string_view text(data,n);
        bool id{}, enabled{}, recenter{};
        uint64_t revision{};
        while (!text.empty()) {
            auto pos = text.find('\n');
            auto line = text.substr(0,pos);
            text.remove_prefix(pos == text.npos ? text.size() : pos+1);
            if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
            if (line.empty()) continue;
            if (!id && line.substr(0,7) == "run_id=" && line.substr(7) == run) id = true;
            else if (!enabled && line == "enabled=true") enabled = true;
            else if (!recenter && line == "recenter=true") recenter = true;
            else if (!revision && line.substr(0,9) == "revision=") {
                auto end = line.data()+line.size();
                auto parsed = std::from_chars(line.data()+9,end,revision);
                if (parsed.ec != std::errc() || parsed.ptr != end || !revision) return 0;
            } else return 0;
        }
        return id && enabled && recenter && revision > recenterRevision ? revision : 0;
    }

    void Report(const char* error = "") {
        const auto now = GetTickCount64();
        if (statusPath.empty() || (!*error && now - lastHeartbeat < 500)) return;
        lastHeartbeat = now;
        const auto temp = statusPath + L".tmp";
        FILE* file = nullptr;
        if (_wfopen_s(&file, temp.c_str(), L"wb")) return;
        const char* ready = started && width && !stopped ? "true" : "false";
        fprintf(file, "schema_version: 1\nrun_id: %s\nprocess_id: %lu\nruntime: %s\n"
            "engine_ready: %s\nruntime_ready: %s\nrendering_active: %s\nsubmitted_pairs: %llu\n"
            "acknowledged_revision: %llu\nunity_version: \"%s\"\ninitialization_error: \"%s\"\n",
            run, GetCurrentProcessId(), transport.backend == Backend::OpenXR ? "openxr" : "openvr", initialized ? "true" : "false", ready,
            active && !stopped ? "true" : "false", pairs, recenterRevision, version, error);
        if (portal.enabled && active && !stopped)
            fprintf(file, "feature_admission: '%s Portal=enabled'\n",
                transport.backend == Backend::OpenXR ? "openxr" : "openvr");
        fprintf(file, "render_pipeline: %s\n", pipeline);
        if (started && width && !stopped)
            fprintf(file, "Tracking_UnitsPerMeter: %s\nTracking_RetainGamePitchAndRoll: %s\n"
                "render_scale: %s\nrecommended_width: %u\nrecommended_height: %u\neye_width: %d\neye_height: %d\n",
                unitsText, retainTilt ? "true" : "false",
                transport.backend == Backend::OpenXR ? "1" : scale, width, height, frame.width, frame.height);
        if (fclose(file)) return;
        // A status reader can briefly deny delete sharing. Regular heartbeats
        // have another opportunity, but Stop publishes the final error once.
        for (int attempt = 0; attempt < 8; ++attempt) {
            if (MoveFileExW(temp.c_str(), statusPath.c_str(), MOVEFILE_REPLACE_EXISTING)) return;
            const auto reason = GetLastError();
            if (!stopped || (reason != ERROR_SHARING_VIOLATION && reason != ERROR_ACCESS_DENIED)) return;
            Sleep(1);
        }
    }

    bool Retire() {
        if (!transport.Join()) return false;
        if (transport.failed) { Stop("Native VR submission failed"); return false; }
        if (lease) {
            if (UgevrIl2Cpp_RetireFrameLease(lease) != UgevrIl2CppAbi_Ok) return false;
            lease = 0;
        }
        pairs = transport.tracking.pairs;
        active = transport.tracking.accepted;
        return true;
    }

    void Stop(const char* error) {
        stopped = true;
        motion.Stop();
        const bool live = api.Module() && GetModuleHandleW(L"GameAssembly.dll") == api.Module() && api.GetDomain();
        if (live) {
            motion.Restore();
            if (ui) ui->Stop();
        }
        if (transport.Stop(live) && live) {
            if (lease) UgevrIl2Cpp_RetireFrameLease(lease);
            if (initialized) UgevrIl2Cpp_Shutdown();
            cameras.Reset();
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
        if (!graphics) graphics = ResolveSingle<GetInt>(resolve, "UnityEngine.SystemInfo::get_graphicsDeviceType()");
        graphicsApi = graphics ? graphics() : 0;
        if (graphicsApi != 2 && graphicsApi != 18) { Stop("Unsupported Unity graphics API"); return false; }
        issue = ResolveSingle<IssueEvent>(resolve, "UnityEngine.GL::GLIssuePluginEvent");
        // IssuePluginEvent(int) is a different, obsolete ABI.
        if (!issue) issue = ResolveSingle<IssueEvent>(resolve, "UnityEngine.GL::GLIssuePluginEvent(System.IntPtr,System.Int32)");
        readProjection = ResolveSingle<ReadView>(resolve, "UnityEngine.Camera::get_projectionMatrix_Injected");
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
        ui.emplace(api);
        initialized = true;
        return true;
    }

    bool Resize() {
        width = transport.tracking.width;
        height = transport.tracking.height;
        if (!width || !height || width > 65536 || height > 65536) {
            Stop("Invalid recommended eye dimensions");
            return false;
        }
        // XR swapchains require the exact negotiated extent.
        if (transport.backend == Backend::OpenXR) {
            frame.width = static_cast<int>(width);
            frame.height = static_cast<int>(height);
        } else if (!strcmp(scale, "auto")) {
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

    void Eye(int eye, const Il2CppMat4& world, const Il2CppCameraInfo& camera,
             Il2CppMat4& eyeView, Il2CppMat4& projection) {
        const auto& t = transport.tracking;
        auto pose = t.eyes[eye];
        for (int i = 12; i < 15; ++i) pose.m[i] *= units;
        eyeView = view::Product(view::InverseRigid(pose), world);
        const auto& b = t.bounds[eye];
        projection = view::Projection(b[0], b[1], b[2], b[3], camera.nearClip, camera.farClip);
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
        auto chosen = cameras.Discover(snapshot) == Status::Ok ? portal.Select(snapshot) : nullptr;
        if (!chosen) {
            active = false;
            motion.Feed({}, 0);
            if (started && !transport.bootstrap) transport.Schedule();
            return;
        }
        const auto& camera = *chosen;
        auto* managed = camera.managedObject;
        if (!managed) {
            void* ptr = nullptr;
            if (api.InvokeMethod(getMain, nullptr, nullptr, &managed) != Status::Ok ||
                api.TryReadCachedNativePtr(managed, &ptr) != Status::Ok || ptr != camera.nativePtr) {
                motion.Feed({}, 0);
                if (started && !transport.bootstrap) transport.Schedule();
                return;
            }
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
        if (!started) {
            started = transport.Start(graphicsApi, issue, motion.enabled, false);
            if (!started) { Stop("Native VR runtime or Unity graphics plugin unavailable"); return; }
        }
        LARGE_INTEGER nowStamp{};
        if (qpcFreq.QuadPart > 0 && QueryPerformanceCounter(&nowStamp)) {
            if (lastTickStamp.QuadPart > 0 && nowStamp.QuadPart > lastTickStamp.QuadPart) {
                const double ms = 1000.0 * static_cast<double>(nowStamp.QuadPart - lastTickStamp.QuadPart) /
                    static_cast<double>(qpcFreq.QuadPart);
                if (ms > 0.0 && ms < 250.0) lastFrameTimeMs = static_cast<float>(ms);
            }
            lastTickStamp = nowStamp;
        }
        auto& t = transport.tracking;
        if (!t.valid && !transport.bootstrap) {
            motion.Feed({}, 0);
            transport.Schedule();
            return;
        }
        const bool modern = cameras.AbiMode() == Il2CppCameraAbiMode::Marshalled6000;
        Il2CppMat4 base{};
        readView(modern ? camera.nativePtr : managed, &base);
        bool overlay = false;
        frame.overrideCamera = managed;
        if (transport.bootstrap) {
            // The XR11 host needs an actual Unity texture to identify the device.
            // This pair is never submitted as a predicted frame.
            frame.width = frame.height = 64;
            frame.leftWorldToCameraMatrix = frame.rightWorldToCameraMatrix = base;
            frame.leftProjectionMatrix = frame.rightProjectionMatrix =
                view::Projection(-1,1,-1,1,camera.nearClip,camera.farClip);
        } else {
            if ((width != t.width || height != t.height || !width) && !Resize()) return;
            auto head = t.head;
            for (int i = 12; i < 15; ++i) head.m[i] *= units;
            if (!head.IsFinite()) { transport.Schedule(); return; }
            if (!origin.m[15]) origin = t.head;
            const auto revision = RecenterRequest();
            if (portal.enabled) {
                const bool accepted = portal.Track(t.head,revision != 0);
                if (!portal.viewer.m[15]) { transport.Schedule(); return; }
                if (revision && accepted) recenterRevision = revision;
                if (camera.orthographic) {
                    if (!readProjection) { Stop("Orthographic portal projection unavailable"); return; }
                    readProjection(modern ? camera.nativePtr : managed,&frame.leftProjectionMatrix);
                    frame.rightProjectionMatrix = frame.leftProjectionMatrix;
                    frame.leftWorldToCameraMatrix = frame.rightWorldToCameraMatrix = base;
                } else if (!portal.Eye(t.eyes[0],base,units,camera.nearClip,camera.farClip,
                                frame.leftWorldToCameraMatrix,frame.leftProjectionMatrix) ||
                           !portal.Eye(t.eyes[1],base,units,camera.nearClip,camera.farClip,
                                frame.rightWorldToCameraMatrix,frame.rightProjectionMatrix)) {
                    transport.Schedule();
                    return;
                }
            }
            motion.Begin(api, managed, transport, origin, units, modern);
            auto scaled = origin;
            for (int i = 12; i < 15; ++i) scaled.m[i] *= units;
            const auto world = view::Product(scaled, retainTilt ? base : view::LevelCamera(base));
            if (!portal.enabled) {
                Eye(0, world, camera, frame.leftWorldToCameraMatrix, frame.leftProjectionMatrix);
                Eye(1, world, camera, frame.rightWorldToCameraMatrix, frame.rightProjectionMatrix);
            }
            const bool captured = ui->Capture(snapshot, frame, view::Product(view::InverseRigid(head),world), units);
            overlay = ui->Prepare(portal,t,captured);
            if (portal.enabled && !overlay) {
                Stop("Portal requires retained Unity GL and texture composition methods");
                return;
            }
        }
        UgevrIl2CppSubmissionC result{};
        result.structSize = sizeof(result);
        result.abiVersion = frame.abiVersion;
        UgevrIl2CppPerformanceExtensionC ext{};
        ext.structSize = sizeof(ext);
        ext.abiVersion = frame.abiVersion;
        ext.scheduleUser = overlay ? &*ui : nullptr;
        ext.upscalerMode = UgevrIl2CppUpscaler_Bilinear;
        // Keep portal text at the requested resolution. Only ordinary OpenVR
        // D3D11 eyes can opt into adaptive scaling.
        ext.dynamicResolutionEnabled = (!portal.enabled && !transport.d3d12 && transport.backend == Backend::OpenVR &&
                                        wantDynamicRes && !transport.bootstrap) ? 1u : 0u;
        ext.minScale = 0.85f;
        ext.maxScale = 1.0f;
        ext.targetRefreshHz = 90.0f;
        ext.lastFrameTimeMs = lastFrameTimeMs;
        ext.result = &perfResult;

        UgevrIl2CppPerformanceOptionsC options{};
        options.structSize = sizeof(options);
        options.abiVersion = frame.abiVersion;
        options.eyeScale = 1.0f;
        options.d3d11 = 0u;
        options.scheduleEye = overlay ? reinterpret_cast<void*>(ScreenUi::Composite) : nullptr;
        auto status = performance.Submit(options, ext, result, [&] {
            return UgevrIl2Cpp_RenderStereoFrameWithPerformance(&frame, &options, &result);
        });
        ui->End();
        motion.Restore();
        if (result.hasValidLease) lease = result.leaseToken;
        if (portal.enabled && !transport.bootstrap && status == UgevrIl2CppAbi_Ok && ui->composed != 3) {
            Stop("Portal composition failed before stereo submission");
            return;
        }
        if (lease && status == UgevrIl2CppAbi_Ok && result.restoredCleanly &&
            result.leftNativeTexturePtr && result.rightNativeTexturePtr)
            transport.Schedule(result.leftNativeTexturePtr, result.rightNativeTexturePtr);
        else if (!transport.bootstrap) transport.Schedule();
        if (status != UgevrIl2CppAbi_Ok && status != UgevrIl2CppAbi_DestroyedObject &&
            status != UgevrIl2CppAbi_NoPrimaryCamera) {
            char message[192]{};
            sprintf_s(message, "Stereo rendering failed (ABI %d, host %d, pool %d, coordinator %d, eyes %u/%u)",
                status, result.hostStatus, result.poolStatus, result.coordinatorStatus,
                static_cast<unsigned>(result.leftEyeRendered), static_cast<unsigned>(result.rightEyeRendered));
            Stop(message);
        }
    }
};
} // namespace

extern "C" __declspec(dllexport) void __cdecl UgevrIl2CppTick(bool stopping) noexcept {
    // Destructors must never call Unity after GameAssembly has unloaded.
    static Player* player = nullptr;
    try {
        if (!player) player = new Player;
        if (player->stopped || (!player->standalone && player->statusPath.empty())) return;
        if (stopping) player->Stop("");
        else {
            player->Tick();
            player->Report();
        }
    } catch (...) {
        if (player && !player->stopped) player->Stop("Native player exception");
        OutputDebugStringW(L"UGEVR native IL2CPP session failed\n");
    }
}
