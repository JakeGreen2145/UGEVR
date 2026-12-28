// Exercise the private render owner with scripted C ABI functions. Never
// initialize an installed compositor, display a window or acquire a headset.
#include "../../src/Il2CppTransport.cpp"
#include "../../src/Il2CppMotionInput.h"
#include "../../src/Il2CppScreenUi.h"
#include <cassert>
#include <cstdio>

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
void WINAPI Deliver(void (WINAPI* callback)(int), int id) { callback(id); }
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
Metadata methods[]{{"FindObjectsOfType",1,"Type"},{"GetTemporary",3,"Int32"},{"DrawTexture",2,"Rect"},
                   {"GetComponentInChildren",1,"Type"}};
int mode{}, uiLayer = 5, size = 800, clear = 4, one = 1, draws{}, renders{}, releases{}, matrixDepth{};
float plane = 4, color[4]{1,1,1,1};
void* worldCamera = &oldCamera;
void* activeTarget = &a;
void* target{};
bool stripped{}, failRender{}, excluded{};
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
MOCK size_t il2cpp_field_get_offset(void*) { return 16; }
MOCK void* il2cpp_object_unbox(void* obj) { return obj; }
MOCK uint32_t il2cpp_array_length(void*) { return 1; }
MOCK uint32_t il2cpp_gchandle_new(void* obj,bool) { handles[++nextHandle] = obj; return nextHandle; }
MOCK void* il2cpp_gchandle_get_target(uint32_t id) { return handles[id]; }
MOCK void il2cpp_gchandle_free(uint32_t id) { handles[id] = nullptr; }
MOCK const char* il2cpp_class_get_method_from_name(void*,const char* name,int) {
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

void UiChecks(Il2CppRuntimeApi& api) {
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

int main() {
    PluginLoadChecks();
    RuntimeChecks();
    Il2CppRuntimeApi api;
    assert(api.Initialize(GetModuleHandleW(nullptr)) == Il2CppRuntimeStatus::Ok);
    UiChecks(api);
    MotionChecks(api);
    for (void* handle : handles) assert(!handle);
    puts("IL2CPP runtime selection, stereo, fences, controls, 6DOF and HUD rollback passed.");
}
