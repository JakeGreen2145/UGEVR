// Exercise the private render owner with scripted C ABI functions. Never
// initialize an installed compositor, display a window or acquire a headset.
#include "../../src/Il2CppTransport.cpp"
#include "../../src/Il2CppMotionInput.h"
#include "../../src/Il2CppScreenUi.h"
#include "../../src/Il2CppPlayerPerformance.h"
#include "../../src/D3D11SpatialUpscaler.h"
#include "AllocationProbe.h"
#include <dxgi1_4.h>
#include <cassert>
#include <cstdio>
#include <limits>

using namespace ugevr::il2cpp;
using namespace ugevr::input;
using namespace ugevr::openxr;
using namespace ugevr::d3d12;

namespace {
int a,b;
void* eyes[]{&a,&b};
int submitted{}, stopped{}, released{}, ticks{}, fences{}, drains{}, haptics{};
XRStatus report{};
XRStep step{};
int token{};
void WINAPI Event(int id, void*) {
    if (!id) ++stopped;
    else if (id < 0) ++ticks;
    else ++submitted;
}
void __cdecl Deliver(void (WINAPI* callback)(int), int id) { callback(id); }
void Setup(Transport& transport, bool dx12) {
    session = new Session;
    session->issue = Deliver;
    session->client = &transport;
    transport.backend = Backend::OpenXR;
    transport.d3d12 = dx12;
    auto& host = session->host;
    host.create = [](const wchar_t*, ID3D11Texture2D* resource, DXGI_FORMAT format) -> void* {
        assert(resource == eyes[0] && format == DXGI_FORMAT_R8G8B8A8_UNORM);
        return &a;
    };
    host.event = []() -> UnityRenderingEventAndData { return Event; };
    host.tick = [](void*) { return -1; };
    host.take = [](void*, Prediction* p) {
        p->frame = {1,static_cast<uint64_t>(ticks),100};
        p->width = 900;
        p->height = 800;
        p->left.pose.position.x = -.03f;
        p->right.pose.position.x = .03f;
        p->left.pose.orientation.w = p->right.pose.orientation.w = 1;
        return 1;
    };
    host.queue = [](void*,const Frame* frame,ID3D11Texture2D* l,ID3D11Texture2D* r) {
        assert(frame->number == static_cast<uint64_t>(ticks) && l == eyes[0] && r == eyes[1]);
        return 1;
    };
    host.actions = [](void*,const Frame* f,ActionPair* pair,uint64_t*) {
        pair->frame = *f;
        pair->hands[1].trigger = .75f;
        return 1;
    };
    host.read = [](void*,Snapshot* status) {
        status->phase = Phase::Running;
        status->outcome = Outcome::Submitted;
        status->finished = ticks;
        return 1;
    };
    host.haptic = [](void*,unsigned hand,float amplitude,int64_t duration,float,int64_t time) {
        assert(hand == 1 && amplitude == .75f && time == 100 && duration > 0);
        ++haptics;
        return 1;
    };
    host.stop = [](void*) { return 1; };
    host.release = [](void*) { ++released; return 1; };
    auto& d = session->plugin;
    d.generation = 9;
    d.eventId = 7;
    d.status = [] { return PluginStatus{9,7,Result::Ready,false,false,false,false}; };
    d.drain = [](bool final) {
        assert(final && report.phase == XRPhase::Closed);
        ++drains;
        return true;
    };
    d.report = [] { return report; };
    d.xr = [](uint64_t generation, XRStep next, const Frame* frame, const Texture* pair, const XROwner*) {
        assert(generation == 9);
        if (next == XRStep::Finish) {
            assert(frame->number == report.frame.number && pair[0].resource == eyes[0] && pair[1].resource == eyes[1]);
            assert(pair[0].state == D3D12_RESOURCE_STATE_RENDER_TARGET);
        }
        step = next;
        return RenderRequest{[](int id,void* data) {
            assert(id == 7 && data == &token);
            switch (step) {
            case XRStep::Predict:
                ++report.frame.number;
                report.phase = XRPhase::Predicted;
                report.width = fences ? 1024 : 900;
                report.height = 800;
                break;
            case XRStep::Finish: report.phase = XRPhase::Copying; break;
            case XRStep::Fence:
                ++fences;
                report.phase = XRPhase::Ready;
                report.outcome = Outcome::Submitted;
                break;
            case XRStep::Stop: report.phase = XRPhase::Closed; break;
            default: assert(false);
            }
        },7,&token};
    };
}

void RuntimeChecks() {
    assert(SelectBackend("auto",true,true) == Backend::OpenXR);
    assert(SelectBackend("auto",false,true) == Backend::OpenVR);
    assert(SelectBackend("auto",true,false) == Backend::OpenVR);
    assert(SelectBackend("openxr",false,true) == Backend::OpenXR);
    assert(SelectBackend("openxr",true,false) == Backend::Invalid);
    assert(SelectBackend("openvr",true,true) == Backend::OpenVR);
    Transport invalid;
    assert(!invalid.Start(21,Deliver,false));
    struct Compositor {
        int calls{}, handoffs{};
        vr::EVRCompositorError Submit(vr::EVREye eye, vr::Texture_t* t, const vr::VRTextureBounds_t* bounds) {
            assert(t->handle == eyes[eye] && eye == calls%2 && bounds->vMin == 1);
            return ++calls == 3 ? vr::VRCompositorError_RequestFailed : vr::VRCompositorError_None;
        }
        void PostPresentHandoff() { ++handoffs; }
    } vr;
    assert(SubmitVr(vr,eyes) && !SubmitVr(vr,eyes));
    assert(vr.calls == 4 && vr.handoffs == 2);
    Transport eleven;
    Setup(eleven,false);
    eleven.Schedule(eyes[0],eyes[1]);
    assert(eleven.Join() && eleven.tracking.valid && eleven.tracking.head.m[12] == 0);
    assert(eleven.tracking.controls.right.trigger == .75f && !submitted);
    eleven.Schedule(eyes[0],eyes[1]);
    assert(eleven.Join() && submitted == 1 && eleven.tracking.pairs == 1);
    eleven.Vibrate(1,.75f);
    assert(haptics == 1);
    assert(eleven.Stop() && stopped == 1 && released == 1);
    Transport twelve;
    Setup(twelve,true);
    session->plugin.started = true;
    report.phase = XRPhase::Ready;
    twelve.Schedule();
    assert(twelve.Join() && twelve.tracking.width == 900);
    twelve.Schedule(eyes[0],eyes[1]);
    assert(!twelve.Join() && !drains);
    assert(twelve.Join() && fences == 1 && twelve.tracking.pairs == 1 && twelve.tracking.width == 1024);
    assert(twelve.Stop() && drains == 1);
}
}

// Minimal retained Unity metadata and boxed values for the production UI
// and Transform paths. GetProcAddress resolves these from this test EXE.
namespace {
struct MockObject { void* header[2]{}; void* native = &a; };
MockObject scene, canvas, branch, uiCamera, renderTexture, oldCamera;
void* array[5]{nullptr,nullptr,nullptr,nullptr,&canvas};
void* handles[32]{};
uint32_t nextHandle{};
struct Metadata { const char* name; uint32_t count; const char* type; };
Metadata methods[]{{"FindObjectsOfType",1,"Type"},{"GetTemporary",3,"Int32"},{"DrawTexture",2,"Rect"},{"Blit",2,"Texture"},
                   {"GetComponentInChildren",1,"Type"}};
int mode{}, uiLayer = 5, size = 800, clear = 4, one = 1, draws{}, renders{}, releases{}, matrixDepth{};
float plane = 4, color[4]{1,1,1,1};
void* worldCamera = &oldCamera;
void* activeTarget = &a;
void* target{};
bool stripped{}, failRender{}, excluded{}, failBlit{};
bool stripIdentity{}, stripModelView{};
int modelViewWrites{};
int copies{}, clears{};
UnityPose pose{{1,2,3},{}};
void GetPosition(void*,Il2CppVec3f* v) { *v = pose.position; }
void GetRotation(void*,Il2CppQuatf* q) { *q = pose.rotation; }
void SetPosition(void*,const Il2CppVec3f* v) { pose.position = *v; }
void SetRotation(void*,const Il2CppQuatf* q) { pose.rotation = *q; }
}

#define MOCK extern "C" __declspec(dllexport)
MOCK void* il2cpp_domain_get() { return &a; }
MOCK void** il2cpp_domain_get_assemblies(void*,size_t* n) { *n = 1; return eyes; }
MOCK void* il2cpp_assembly_get_image(void*) { return &a; }
MOCK const char* il2cpp_image_get_name(void*) { return "UnityEngine.CoreModule"; }
MOCK const char* il2cpp_class_from_name(void*,const char*,const char* name) { return name; }
MOCK const char* il2cpp_class_get_name(const char* name) { return name; }
MOCK const char* il2cpp_class_get_type(const char* name) { return name; }
MOCK const char* il2cpp_type_get_object(const char* name) { return name; }
MOCK const char* il2cpp_class_from_type(const char* name) { return name; }
MOCK const char* il2cpp_object_get_class(void*) { return "Object"; }
MOCK bool il2cpp_class_is_subclass_of(void*,void*,bool) { return true; }
MOCK void* il2cpp_class_get_field_from_name(void*,const char*) { return &a; }
MOCK size_t il2cpp_field_get_offset(void*) { return offsetof(MockObject, native); }
MOCK void* il2cpp_object_unbox(void* obj) { return obj; }
MOCK uint32_t il2cpp_array_length(void*) { return 1; }
MOCK uint32_t il2cpp_gchandle_new(void* obj,bool) { handles[++nextHandle] = obj; return nextHandle; }
MOCK void* il2cpp_gchandle_get_target(uint32_t id) { return handles[id]; }
MOCK void il2cpp_gchandle_free(uint32_t id) { handles[id] = nullptr; }
MOCK const char* il2cpp_class_get_method_from_name(void*,const char* name,int) {
    if ((stripIdentity && !strcmp(name,"LoadIdentity")) ||
        (stripModelView && !strcmp(name,"set_modelview"))) return nullptr;
    return stripped && !strcmp(name,"Render") ? nullptr : name;
}
MOCK Metadata* il2cpp_class_get_methods(void*,void** iterator) {
    auto n = reinterpret_cast<uintptr_t>(*iterator);
    *iterator = reinterpret_cast<void*>(n+1);
    return n < std::size(methods) ? methods+n : nullptr;
}
MOCK const char* il2cpp_method_get_name(Metadata* m) { return m->name; }
MOCK uint32_t il2cpp_method_get_param_count(Metadata* m) { return m->count; }
MOCK const char* il2cpp_method_get_param(Metadata* m,uint32_t) { return m->type; }
MOCK void* il2cpp_resolve_icall(const char* name) {
    if (strstr(name,"get_localPosition")) return reinterpret_cast<void*>(GetPosition);
    if (strstr(name,"get_localRotation")) return reinterpret_cast<void*>(GetRotation);
    if (strstr(name,"set_localPosition")) return reinterpret_cast<void*>(SetPosition);
    if (strstr(name,"set_localRotation")) return reinterpret_cast<void*>(SetRotation);
    return nullptr;
}
MOCK void* il2cpp_runtime_invoke(void* method,void* self,void** args,void** error) {
    for (auto& item : methods) if (method == &item) method = const_cast<char*>(item.name);
    std::string name = static_cast<char*>(method);
    if (name == "get_childCount" || name == "get_isRootCanvas" || name == "get_isActiveAndEnabled") return &one;
    if (name == "get_transform" || name == "get_gameObject") return &scene;
    if (name == "GetChild") return &branch;
    if (name == "GetComponentInChildren")
        return excluded || !strcmp(static_cast<char*>(*args),"Renderer") ? &branch : nullptr;
    if (name == "FindObjectsOfType") return array;
    if (name == "get_renderMode") return &mode;
    if (name == "set_renderMode") mode = *static_cast<int*>(*args);
    if (name == "get_worldCamera") return worldCamera;
    if (name == "set_worldCamera") worldCamera = *args;
    if (name == "get_planeDistance") return &plane;
    if (name == "set_planeDistance") plane = *static_cast<float*>(*args);
    if (name == "get_layer") return &uiLayer;
    if (name == "get_width" || name == "get_height") return &size;
    if (name == "get_targetTexture") return self == &uiCamera ? target : &b;
    if (name == "set_targetTexture") target = *args;
    if (name == "get_clearFlags") return &clear;
    if (name == "set_clearFlags") clear = *static_cast<int*>(*args);
    if (name == "get_backgroundColor") return color;
    if (name == "set_backgroundColor") memcpy(color,*args,sizeof(color));
    if (name == "GetTemporary") return &renderTexture;
    if (name == "ReleaseTemporary") ++releases;
    if (name == "get_active") return activeTarget;
    if (name == "set_active") activeTarget = *args;
    if (name == "PushMatrix") ++matrixDepth;
    if (name == "PopMatrix") --matrixDepth;
    if (name == "set_modelview") {
        assert(matrixDepth == 1 && !self && args && args[0]);
        const auto& value = *static_cast<const Il2CppMat4*>(args[0]);
        for (int i = 0; i < 16; ++i) assert(value.m[i] == (i % 5 == 0 ? 1.f : 0.f));
        ++modelViewWrites;
    }
    if (name == "Blit") {
        assert(args[0] == &b && args[1] == &renderTexture);
        ++copies;
        activeTarget = args[1];
        if (failBlit) *error = &a;
    }
    if (name == "Clear") {
        assert(activeTarget == &b && matrixDepth == 1);
        ++clears;
    }
    if (name == "DrawTexture") {
        assert(activeTarget == &b && matrixDepth == 1 && args[1] == &renderTexture);
        ++draws;
    }
    if (name == "Render") {
        assert(target == &renderTexture && mode == 1 && plane == 1 && worldCamera == &uiCamera && !color[3]);
        ++renders;
        if (failRender) *error = &a;
    }
    return nullptr;
}

void PlayerPerformanceChecks() {
    UgevrIl2CppPerformanceOptionsC options{};
    UgevrIl2CppPerformanceExtensionC ext{};
    UgevrIl2CppPerformanceResultC perf{};
    UgevrIl2CppSubmissionC result{};
    ext.result = &perf;
    ext.scheduleUser = &a;
    int calls = 0;
    auto legacy = [&] {
        ++calls;
        if (options.foveatedRendering) {
            assert(options.scheduleUser == &ext);
            return UgevrIl2CppAbi_InvalidArgument;
        }
        assert(options.scheduleUser == &a);
        return UgevrIl2CppAbi_Ok;
    };
    PlayerPerformance player;
    assert(player.Submit(options,ext,result,legacy) == UgevrIl2CppAbi_Ok && calls == 1);
    ext.dynamicResolutionEnabled = 1;
    assert(player.Submit(options,ext,result,legacy) == UgevrIl2CppAbi_Ok && calls == 3);
    assert(player.Submit(options,ext,result,legacy) == UgevrIl2CppAbi_Ok && calls == 4);
    PlayerPerformance current;
    auto consumed = [&] {
        assert(options.foveatedRendering == UGEVR_IL2CPP_PERFORMANCE_EXTENDED);
        ++calls;
        perf.currentScale = 0;
        return UgevrIl2CppAbi_InvalidArgument;
    };
    assert(current.Submit(options,ext,result,consumed) == UgevrIl2CppAbi_InvalidArgument && calls == 5);
    PlayerPerformance pending;
    result.leftEyeRenderAttempted = 1;
    assert(pending.Submit(options,ext,result,legacy) == UgevrIl2CppAbi_InvalidArgument && calls == 6);
    PlayerPerformance leased;
    result.leftEyeRenderAttempted = 0;
    result.leaseToken = 1;
    assert(leased.Submit(options,ext,result,legacy) == UgevrIl2CppAbi_InvalidArgument && calls == 7);
}

void UiChecks(Il2CppRuntimeApi& api) {
    PlayerPerformanceChecks();
    ScreenUi ui(api);
    Il2CppCameraDiscoverySnapshot cameras;
    auto& camera = cameras.cameras.emplace_back();
    camera.managedObject = reinterpret_cast<Il2CppObject*>(&uiCamera);
    camera.role = Il2CppCameraRole::OrthographicUi;
    camera.isActiveAndEnabled = true;
    assert(!ui.Dedicated(camera));
    camera.cullingMask = 32;
    assert(ui.Dedicated(camera));
    assert(!ui.Eligible(2,true,true) && !ui.Eligible(1,false,true) && !ui.Eligible(0,true,false));
    Il2CppMat4 identity{{1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1}};
    UgevrIl2CppFrameDescC frame{};
    frame.width = frame.height = 800;
    frame.leftWorldToCameraMatrix = frame.rightWorldToCameraMatrix = identity;
    frame.leftWorldToCameraMatrix.m[12] = .03f;
    frame.rightWorldToCameraMatrix.m[12] = -.03f;
    frame.leftProjectionMatrix = frame.rightProjectionMatrix = view::Projection(-1,1,-1,1,.1f,100);
    stripped = true;
    assert(!ui.Capture(cameras,frame,identity,1) && !renders);
    stripped = false;
    for (int original : {0,1}) {
        mode = original;
        assert(ui.Capture(cameras,frame,identity,1) && ui.rects[0].x > ui.rects[1].x);
        assert(!target && clear == 4 && color[3] == 1);
        for (uint32_t i : {0u,1u}) ui.Composite(&ui,&scene,i,1,nullptr);
        ui.End();
        assert(mode == original && worldCamera == &oldCamera && plane == 4 && !matrixDepth && activeTarget == &a);
    }
    failRender = true;
    assert(!ui.Capture(cameras,frame,identity,1));
    ui.Stop();
    assert(draws == 4 && releases == 3 && !target && clear == 4 && plane == 4 && worldCamera == &oldCamera);

    failRender = false;
    Portal portal;
    portal.enabled = true;
    portal.recenter = false;
    portal.width = 2;
    portal.height = 1;
    portal.distance = 2;
    portal.Track(identity,false);
    Tracking tracking{};
    tracking.head = identity;
    for (int i = 0; i < 2; ++i) {
        auto& eye = tracking.eyes[i];
        eye = identity;
        eye.m[12] = i ? .03f : -.03f;
        auto& bounds = tracking.bounds[i];
        bounds[0] = bounds[2] = -1;
        bounds[1] = bounds[3] = 1;
        Il2CppMat4 source{}, projection{};
        assert(portal.Eye(eye,identity,2,.1f,100,source,projection));
        assert(source.m[12] == -2*eye.m[12] && std::abs(projection.m[8]+eye.m[12]) < 1e-5f);
        assert(projection.m[0] == 2 && projection.m[5] == 4);
    }
    assert(ui.Capture(cameras,frame,identity,1));
    portal.enabled = false;
    ui.follow = false;
    assert(ui.Prepare(portal,tracking,true));
    auto fixedPanel = ui.panel[0];
    tracking.head.m[12] += .5f;
    tracking.eyes[0].m[12] += .5f;
    assert(ui.Prepare(portal,tracking,true));
    assert(ui.anchor.m[12] == 0 && std::abs(ui.panel[0].m[12]-fixedPanel.m[12]+.5f) < 1e-5f);
    tracking.head = identity;
    tracking.eyes[0].m[12] = -.03f;
    portal.enabled = true;
    assert(ui.Prepare(portal,tracking,true));
    assert(ui.panel[0].m[12] > ui.panel[1].m[12]);
    for (uint32_t i : {0u,1u}) ui.Composite(&ui,&scene,i,1,nullptr);
    ui.End();
    assert(copies == 2 && clears == 2 && draws == 8 && releases == 6 && ui.composed == 3);
    assert(!matrixDepth && activeTarget == &a && plane == 4 && worldCamera == &oldCamera);
    tracking.head.m[12] = 1;
    portal.Track(tracking.head,true);
    assert(portal.viewer.m[12] == 0);
    portal.recenter = true;
    auto vertical = tracking.head;
    vertical.m[10] = vertical.m[5] = 0;
    vertical.m[9] = 1;
    vertical.m[6] = -1;
    assert(!portal.Track(vertical,true) && portal.viewer.m[12] == 0);
    assert(portal.Track(tracking.head,true));
    assert(portal.viewer.m[12] == 1);
    auto crossing = identity;
    crossing.m[14] = -2;
    Il2CppMat4 source{}, projection{};
    assert(!portal.Eye(crossing,identity,1,.1f,100,source,projection));
    camera.orthographic = true;
    assert(portal.Select(cameras) == &camera);
    camera.targetTexture = &a;
    assert(!portal.Select(cameras));
    failBlit = true;
    assert(ui.Prepare(portal,tracking,false));
    ui.Composite(&ui,&scene,0,1,nullptr);
    assert(!ui.composed && !matrixDepth && activeTarget == &a && releases == 7 && clears == 2);
    failBlit = false;
    ui.Stop();
    assert(modelViewWrites == 0);
    stripIdentity = true;
    ScreenUi fallback(api);
    assert(fallback.Prepare(portal,tracking,false));
    for (uint32_t i : {0u,1u}) fallback.Composite(&fallback,&scene,i,1,nullptr);
    assert(fallback.composed == 3 && modelViewWrites == 2 && !matrixDepth && activeTarget == &a);
    fallback.Stop();
    stripModelView = true;
    ScreenUi unavailable(api);
    assert(!unavailable.Prepare(portal,tracking,false));
    unavailable.Stop();
    stripIdentity = stripModelView = false;
}

DWORD WINAPI Physical(DWORD,XINPUT_STATE* state) {
    state->Gamepad.wButtons = XINPUT_GAMEPAD_Y;
    return ERROR_SUCCESS;
}
void MotionChecks(Il2CppRuntimeApi& api) {
    SetEnvironmentVariableA("UGEVR_MOTION_MODE","off");
    assert(!MotionInput{}.enabled);
    SetEnvironmentVariableA("UGEVR_MOTION_MODE","auto");
    MotionInput motion({Physical});
    assert(motion.enabled);
    motion.turn = "snap";
    motion.snap = 30;
    assert(motion.Turn(1,.1f) == 30 && !motion.Turn(1,.1f));
    assert(!motion.Turn(0,.1f) && motion.Turn(-1,.1f) == -30);
    motion.turn = "smooth";
    motion.smooth = 120;
    assert(motion.Turn(.5f,.1f) == 6);
    Transport t;
    auto& controls = t.tracking.controls;
    controls.right.connected = controls.right.primaryButton = true;
    motion.enabled = false;
    motion.Feed(controls,0);
    assert(!motion.active);
    motion.enabled = motion.attach = true;
    motion.left = false;
    motion.target = "auto";
    Il2CppMat4 origin{{1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1}};
    t.tracking.hands[1] = origin;
    t.tracking.hands[1].m[14] = -.5f;
    auto camera = reinterpret_cast<Il2CppObject*>(&scene);
    motion.Begin(api,camera,t,origin,2,false);
    assert(motion.active && pose.position.z == 1);
    XINPUT_STATE state{};
    auto& pad = motion.coordinator.XInput();
    assert(pad.GetState(0,&state) == ERROR_SUCCESS && state.Gamepad.wButtons == (XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_Y));
    XINPUT_VIBRATION rumble{65535,0};
    assert(pad.SetState(0,&rumble) == ERROR_SUCCESS && pad.LatestHaptics().leftAmplitude == 1);
    controls = {};
    motion.Begin(api,camera,t,origin,2,false);
    assert(!motion.active && pose.position.z == 3);
    excluded = true;
    controls.right.connected = true;
    motion.Begin(api,camera,t,origin,2,false);
    assert(pose.position.z == 3);
    motion.Stop();
}

void PluginLoadChecks() {
    constexpr auto name = L"UgevrUnityD3D12.dll";
    assert(!GetModuleHandleW(name));
    auto staged = UnityPluginModule();
    assert(staged && staged == GetModuleHandleW(name));
    auto retained = UnityPluginModule();
    assert(retained == staged && FreeLibrary(staged) && GetModuleHandleW(name) == retained);
    assert(FreeLibrary(retained) && !GetModuleHandleW(name));

    Transport transport;
    assert(!transport.Start(18, Deliver, false));
    assert(GetModuleHandleW(name) && transport.Stop(false) && !GetModuleHandleW(name));
}

namespace {
using Status = Il2CppStereoHostStatus;

void ExtensionChecks(HMODULE mock) {
    ::Symbol<void (*)(uint32_t)>(mock, "MockResetAll")(0);
    UgevrIl2CppInitParams init{sizeof(init), 1, mock};
    assert(UgevrIl2Cpp_Initialize(&init) == UgevrIl2CppAbi_Ok);
    UgevrIl2CppFrameDescC frame{sizeof(frame), 1, 40, 40, 8, 0, 94, 24, 1};
    frame.viewMatrixRestoreMode = frame.projectionMatrixRestoreMode = 1;
    UgevrIl2CppSubmissionC out{sizeof(out), 1};
    // A v1 user pointer is opaque, even if it does not point to readable data.
    UgevrIl2CppPerformanceOptionsC options{sizeof(options), 1, .85f};
    options.scheduleUser = reinterpret_cast<void*>(1);
    auto render = [&] { return UgevrIl2Cpp_RenderStereoFrameWithPerformance(&frame, &options, &out); };
    assert(render() == UgevrIl2CppAbi_Ok && out.width == 34);
    assert(UgevrIl2Cpp_RetireFrameLease(out.leaseToken) == UgevrIl2CppAbi_Ok);
    UgevrIl2CppPerformanceExtensionC ext{};
    options.scheduleUser = &ext;
    options.foveatedRendering = UGEVR_IL2CPP_PERFORMANCE_EXTENDED;
    assert(render() == UgevrIl2CppAbi_InvalidArgument && !out.hasValidLease);
    ext.structSize = sizeof(ext);
    assert(render() == UgevrIl2CppAbi_InvalidArgument && !out.hasValidLease);
    ext.abiVersion = 1;
    UgevrIl2CppPerformanceResultC result{};
    ext.result = &result;
    options.d3d11 = 1;
    ext.upscalerMode = UgevrIl2CppUpscaler_Cas;
    // A missing graphics-thread dispatcher must not touch Unity's COM pointers.
    assert(render() == UgevrIl2CppAbi_Ok && out.width == 34);
    assert(result.currentScale == .85f && !result.casActive && result.casBypassed);
    assert(UgevrIl2Cpp_RetireFrameLease(out.leaseToken) == UgevrIl2CppAbi_Ok);
    assert(UgevrIl2Cpp_Shutdown() == UgevrIl2CppAbi_Ok);
}

struct StereoFixture {
    Il2CppRuntimeApi api;
    ugevr::Il2CppIcallBridge bridge;
    Il2CppStereoRuntimeHost host;
    Il2CppStereoHostFrameDesc frame{};
    UgevrIl2CppPerformanceResultC result{};
    UgevrIl2CppPerformanceExtensionC ext{sizeof(ext), 1};
    UgevrIl2CppPerformanceOptionsC options{sizeof(options), 1, 1, UGEVR_IL2CPP_PERFORMANCE_EXTENDED};

    explicit StereoFixture(HMODULE mock) {
        ::Symbol<void (*)(uint32_t)>(mock, "MockResetAll")(0);
        assert(api.Initialize(mock) == Il2CppRuntimeStatus::Ok);
        assert(bridge.BindFromModule(mock, nullptr, nullptr) == Il2CppOk);
        assert(host.Initialize(api, bridge) == Status::Ok);
        frame.eyeTextureDesc = {40, 40, 8, 0, 94, 24, 1, true, false};
        frame.viewMatrixRestoreMode = frame.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;
        options.scheduleUser = &ext;
        ext.result = &result;
    }
    Il2CppStereoSubmission Render() {
        Il2CppStereoSubmission sub{};
        assert(host.RenderStereoFrame(frame, &sub, &options) == Status::Ok && sub.hasValidLease);
        return sub;
    }
    void Retire(const Il2CppStereoSubmission& sub) {
        assert(host.RetireFrameLease(sub.leaseToken) == Status::Ok);
    }
    void Advance(int count, float ms) {
        ext.lastFrameTimeMs = ms;
        for (int i = 0; i < count; ++i) Retire(Render());
    }
};

void AdaptiveChecks(HMODULE mock) {
    StereoFixture f(mock);
    f.ext.dynamicResolutionEnabled = 1;
    f.Advance(59, 10);
    assert(f.result.currentScale == 1 && !f.result.stepDowns);
    f.Advance(1, 8); // neutral timing interrupts the pressure window
    CheckAllocationProbe();
    g_allocCount = 0;
    g_countAllocs = true;
    for (int i = 0; i < 3; ++i) {
        f.Advance(59, 10);
        assert(f.result.currentScale == (20 - i) / 20.f);
        f.Advance(1, 10);
        assert(f.host.EyeTexturePool().ActiveDesc().width == 38 - 2*i);
    }
    f.Advance(90, 14);
    assert(f.result.currentScale == .85f && f.result.stepDowns == 3);
    f.Advance(59, 6);
    assert(f.result.currentScale == .85f && !f.result.stepUps);
    f.Advance(121, 6);
    g_countAllocs = false;
    assert(!g_allocCount && f.result.stepUps == 3 && f.result.currentScale == 1);
    f.Advance(1, std::numeric_limits<float>::quiet_NaN());
    assert(f.result.currentScale == .85f);
    f.Advance(60, 5);
    assert(f.result.currentScale == .9f);
    f.Advance(1, std::numeric_limits<float>::infinity());
    assert(f.result.currentScale == .85f);
    f.ext.minScale = .5f;
    f.Advance(1, -1);
    assert(f.result.currentScale == .5f);
}

void VrsChecks(HMODULE mock, bool withLibrary) {
    using Microsoft::WRL::ComPtr;
    StereoFixture f(mock);
    f.ext.d3d12VrsEnabled = 1;
    f.options.foveatedRendering |= 2;
    f.Advance(1, 10);
    assert(!f.result.d3d12VrsTier2 && f.result.d3d12VrsStatus == UGEVR_VRS_NOT_ACTIVE);
    assert(!GetModuleHandleW(L"UgevrD3D12FoveatedVrs.dll"));
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> device;
    assert(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))));
    assert(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))));
    assert(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))));
    f.ext.d3d12Device = device.Get();
    f.Advance(1, 10);
    // Without a Unity fence and event scheduler we must never arm the scene hook.
    assert(f.result.d3d12VrsStatus == UGEVR_VRS_NOT_ACTIVE);
    const auto module = GetModuleHandleW(L"UgevrD3D12FoveatedVrs.dll");
    assert((module != nullptr) == withLibrary);
    if (!withLibrary) {
        assert(!f.result.d3d12VrsTier2);
        return;
    }
    auto read = ::Symbol<decltype(&UgevrVrs_ReadDiagnostics)>(module, "UgevrVrs_ReadDiagnostics");
    UgevrVrsDiagnosticsAbi probe{sizeof(probe), UGEVR_VRS_ABI_VERSION};
    assert(read(&probe) == UGEVR_VRS_OK && probe.preset == 2 && !probe.inFlightResources);
    assert(f.result.d3d12VrsTier2 == probe.tier2Supported);
    assert(f.host.Shutdown() == Status::Ok);
    assert(read(&probe) == UGEVR_VRS_OK && !probe.preset && !probe.active);
}

void WarpChecks(HMODULE mock) {
    StereoFixture f(mock);
    f.ext.spaceWarpEnabled = 1;
    Il2CppGlobalDepthMotionSnapshot l{}, r{};
    l.motionVectorsTexture = {true, nullptr, nullptr, &a, 40, 40};
    r.motionVectorsTexture = {true, nullptr, nullptr, &b, 40, 40};
    SetMotionSnapshots(f.ext, l, r);
    f.Advance(30, 5);
    f.Advance(19, 12);
    assert(!f.result.spaceWarpActive);
    auto sub = f.Render();
    assert(sub.spaceWarpEnabled && sub.spaceWarpActive && f.result.spaceWarpActive);
    assert(sub.leftMotionTexturePtr == &a && sub.rightMotionTexturePtr == &b);
    void* depth = sub.leftNativeDepthBufferPtr;
    sub.leftNativeDepthBufferPtr = nullptr;
    assert(!sub.HasWarpInputs());
    sub.leftNativeDepthBufferPtr = depth;
    assert(sub.HasWarpInputs());

    Transport transport;
    Setup(transport, false);
    auto& s = *session;
    s.requestWarp = true;
    s.host.createWarp = [](const wchar_t*, ID3D11Texture2D* source, int linear, int gamma, int depth) -> void* {
        assert(source && linear && !gamma && depth);
        return &a;
    };
    s.host.warpState = [](void*) { return 1; };
    s.host.capture = []() -> UnityRenderingEventAndData { return Event; };
    s.host.queueWarp = [](void*, const Frame* frame, ID3D11Texture2D*, ID3D11Texture2D*,
        IUnknown* left, IUnknown* right, float nearZ, float farZ, uint32_t reversed, const WarpSample* warp) {
        assert(frame->number == static_cast<uint64_t>(ticks) && left && right && left != right);
        assert(nearZ == .1f && farZ == 1000);
        assert(!reversed && warp->continuity == 1);
        return 1;
    };
    transport.Schedule(sub.leftNativeTexturePtr, sub.rightNativeTexturePtr);
    assert(transport.Join() && transport.tracking.valid);
    assert(transport.CaptureForEye(0).tick == ticks && transport.CaptureForEye(1).tick == -ticks);
    WarpSample sample{};
    sample.continuity = 1;
    sample.delta.orientation.w = 1;
    transport.Schedule(sub, &sample);
    assert(transport.Join() && transport.tracking.accepted);
    // Missing depth on either eye must route to plain color submission.
    s.host.queue = [](void*, const Frame*, ID3D11Texture2D* left, ID3D11Texture2D* right) {
        assert(left && right);
        return 1;
    };
    sub.rightNativeDepthBufferPtr = nullptr;
    transport.Schedule(sub, &sample);
    assert(!s.useWarp && transport.Join() && transport.tracking.accepted && transport.Stop());
    f.Retire(sub);
    r.motionVectorsTexture.available = false;
    SetMotionSnapshots(f.ext, l, r);
    f.Advance(1, 12);
    assert(!f.result.spaceWarpActive);
    r.motionVectorsTexture = l.motionVectorsTexture;
    SetMotionSnapshots(f.ext, l, r);
    f.Advance(1, 12);
    assert(!f.result.spaceWarpActive);
    r.motionVectorsTexture.nativeGpuTexturePtr = &b;
    SetMotionSnapshots(f.ext, l, r);
    f.Advance(1, 4);
    assert(!f.result.spaceWarpActive);
    f.Advance(20, 12);
    f.Advance(119, 4);
    assert(f.result.spaceWarpActive);
    f.Advance(1, 4);
    assert(!f.result.spaceWarpActive);
    f.ext.spaceWarpEnabled = 2;
    f.Advance(1, 4);
    assert(f.result.spaceWarpActive);
    f.ext.spaceWarpEnabled = 1;
    f.Advance(1, 4);
    assert(!f.result.spaceWarpActive);
    f.ext.spaceWarpEnabled = 2;
    f.options.eyeScale = .85f;
    f.Advance(1, 12);
    assert(!f.result.spaceWarpActive);
}

void CasChecks(HMODULE mock, bool srgb) {
    using Microsoft::WRL::ComPtr;
    StereoFixture f(mock);
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, &context)));
    uint32_t pixels[34 * 34]{};
    for (unsigned i = 0; i < std::size(pixels); ++i)
        pixels[i] = (i % 34 < 17) ? 0xff333333u : 0xffccccccu;
    CD3D11_TEXTURE2D_DESC desc(DXGI_FORMAT_R8G8B8A8_TYPELESS, 34, 34, 1, 1,
        D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET);
    D3D11_SUBRESOURCE_DATA data{pixels, 34 * 4};
    ComPtr<ID3D11Texture2D> left, right, staging;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, &data, &left)));
    assert(SUCCEEDED(device->CreateTexture2D(&desc, &data, &right)));
    ::Symbol<void (*)(void*, void*)>(mock, "MockSetD3D11EyeTextures")(left.Get(), right.Get());
    CD3D11_TEXTURE2D_DESC readback(desc.Format, 40, 40, 1, 1, 0, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ);
    assert(SUCCEEDED(device->CreateTexture2D(&readback, nullptr, &staging)));
    auto contrast = [&](void* ptr) {
        auto* texture = static_cast<ID3D11Texture2D*>(ptr);
        D3D11_TEXTURE2D_DESC output{};
        texture->GetDesc(&output);
        assert(output.Width == 40 && output.Height == 40 && output.Format == desc.Format);
        context->CopyResource(staging.Get(), texture);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        assert(SUCCEEDED(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped)));
        auto* row = static_cast<const BYTE*>(mapped.pData) + 20 * mapped.RowPitch;
        assert(std::abs(row[4*3] - 51) <= 1 && std::abs(row[4*36] - 204) <= 1);
        if (f.ext.overrideSharpness) assert(std::abs(row[4*19] - (srgb ? 78 : 62)) <= 1);
        int edge = row[4*20] - row[4*19];
        context->Unmap(staging.Get(), 0);
        return edge;
    };
    int calls = 0;
    f.frame.eyeTextureDesc.srgb = srgb;
    f.options.eyeScale = .85f;
    f.options.d3d11 = 1;
    f.ext.scheduleUser = &calls;
    f.ext.runGraphics = reinterpret_cast<void*>(+[](void* user, void (*work)(void*), void* job) {
        ++*static_cast<int*>(user);
        work(job);
    });
    f.ext.upscalerMode = UgevrIl2CppUpscaler_Bilinear;
    auto direct = f.Render();
    assert(!calls && direct.width == 34 && direct.leftNativeTexturePtr == left.Get());
    f.Retire(direct);
    f.ext.upscalerMode = UgevrIl2CppUpscaler_Cas;
    f.ext.overrideSharpness = 1;
    auto baseline = f.Render();
    assert(baseline.width == 40 && baseline.height == 40 && f.result.casActive && !f.result.casBypassed);
    assert(f.host.EyeTexturePool().ActiveDesc().width == 34 && baseline.leftNativeTexturePtr != left.Get());
    const int smooth = contrast(baseline.leftNativeTexturePtr);
    f.Retire(baseline);
    f.ext.overrideSharpness = 0;
    f.ext.upscalerMode = UgevrIl2CppUpscaler_Auto;
    g_allocCount = 0;
    g_countAllocs = true;
    auto sharp = f.Render();
    g_countAllocs = false;
    assert(!g_allocCount && !sharp.reallocatedTextures && calls == 2);
    assert(sharp.leftNativeTexturePtr == baseline.leftNativeTexturePtr &&
           sharp.rightNativeTexturePtr == baseline.rightNativeTexturePtr);
    assert(contrast(sharp.leftNativeTexturePtr) > smooth && contrast(sharp.rightNativeTexturePtr) > smooth);
    // Resize with the CAS pair still in flight. No graphics dispatch or copy at native size.
    f.options.eyeScale = 1;
    auto native = f.Render();
    assert(calls == 2 && !f.result.casActive && f.result.casBypassed && native.width == 40);
    assert(native.leftNativeTexturePtr == native.coordinatorReport.leftEye.nativeTexturePtr &&
           native.rightNativeTexturePtr == native.coordinatorReport.rightEye.nativeTexturePtr);
    assert(native.leftNativeTexturePtr != sharp.leftNativeTexturePtr && contrast(sharp.leftNativeTexturePtr) > smooth);
    assert(f.host.Shutdown() == Status::InFlightLeaseActive);
    f.Retire(native);
    f.Retire(sharp);
    assert(f.host.Shutdown() == Status::Ok && ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerIdle);
    context->ClearState();
    context->Flush();
    context.Reset();
    staging.Reset();
    left.Reset();
    right.Reset();
    assert(device.Detach()->Release() == 0);
}
}


int main(int argc, char** argv) {
    const auto mock = LoadContractDll(L".\\MockStereo.dll");
    if (argc == 2 && std::strcmp(argv[1], "--vrs") == 0) {
        VrsChecks(mock, true);
        assert(FreeLibrary(mock));
        puts("IL2CPP D3D12 WARP VRS capability probe and shutdown passed.");
        return 0;
    }
    PluginLoadChecks();
    RuntimeChecks();
    ExtensionChecks(mock);
    AdaptiveChecks(mock);
    VrsChecks(mock, false);
    WarpChecks(mock);
    CasChecks(mock, false);
    CasChecks(mock, true);
    assert(FreeLibrary(mock));
    puts("IL2CPP WARP CAS, adaptive resolution, SpaceWarp handoff and VRS fallback passed.");
    Il2CppRuntimeApi api;
    assert(api.Initialize(GetModuleHandleW(nullptr)) == Il2CppRuntimeStatus::Ok);
    UiChecks(api);
    MotionChecks(api);
    for (void* handle : handles) assert(!handle);
    // Verify Manifest() accepts a valid Windows path and rejects non-json POSIX paths without Wine.
    SetEnvironmentVariableW(L"XR_RUNTIME_JSON", L"/usr/share/openxr/1/not_json.txt");
    assert(!Manifest());
    SetEnvironmentVariableW(L"XR_RUNTIME_JSON", nullptr);
    puts("IL2CPP runtime selection, stereo, fences, controls, 6DOF and HUD rollback passed.");
}
