#define NOMINMAX
#include "Il2CppMotionInput.h"
#include "Il2CppCameraDiscovery.h"
#include "Il2CppPlayerMethods.h"
#include <algorithm>
#include <array>

namespace ugevr::il2cpp {
using namespace input;
namespace {
// Only redirect Unity's existing XInput imports. Preserve the exact original
// dispatch, and never overwrite another input provider during detach.
struct Import {
    void** slot{};
    void* physical{};
    void* merged{};
    void Exchange(bool install) const {
        DWORD old{};
        if (!slot || !VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return;
        InterlockedCompareExchangePointer(slot, install ? merged : physical, install ? physical : merged);
        VirtualProtect(slot, sizeof(void*), old, &old);
    }
};
std::array<Import,4> imports{};
NativeXInputFallback* pad{};
DWORD WINAPI ReadPad(DWORD index, XINPUT_STATE* state) { return pad->GetState(index, state); }
DWORD WINAPI ReadExtended(DWORD index, XINPUT_STATE* state) { return pad->GetStateEx(index, state); }
DWORD WINAPI Rumble(DWORD index, XINPUT_VIBRATION* value) { return pad->SetState(index, value); }
DWORD WINAPI Capabilities(DWORD index, DWORD flags, XINPUT_CAPABILITIES* value) {
    return pad->GetCapabilities(index, flags, value);
}

void Connect(NativeXInputFallback& input) {
    if (pad) return;
    auto base = reinterpret_cast<BYTE*>(GetModuleHandleW(L"UnityPlayer.dll"));
    if (!base) return;
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    auto directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!directory.VirtualAddress) return;
    auto dll = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress);
    for (; dll->Name; ++dll) {
        auto name = reinterpret_cast<const char*>(base + dll->Name);
        if (_strnicmp(name, "xinput", 6)) continue;
        auto module = GetModuleHandleA(name);
        if (!module) continue;
        RealXInputDispatch real{
            reinterpret_cast<decltype(real.getState)>(GetProcAddress(module, "XInputGetState")),
            reinterpret_cast<decltype(real.getStateEx)>(GetProcAddress(module, MAKEINTRESOURCEA(100))),
            reinterpret_cast<decltype(real.setState)>(GetProcAddress(module, "XInputSetState")),
            reinterpret_cast<decltype(real.getCapabilities)>(GetProcAddress(module, "XInputGetCapabilities"))};
        void* physical[]{reinterpret_cast<void*>(real.getState), reinterpret_cast<void*>(real.getStateEx),
                        reinterpret_cast<void*>(real.setState), reinterpret_cast<void*>(real.getCapabilities)};
        void* merged[]{reinterpret_cast<void*>(ReadPad), reinterpret_cast<void*>(ReadExtended),
                       reinterpret_cast<void*>(Rumble), reinterpret_cast<void*>(Capabilities)};
        for (auto slot = reinterpret_cast<void**>(base + dll->FirstThunk); *slot; ++slot)
            for (size_t i = 0; i < imports.size(); ++i)
                if (*slot == physical[i]) imports[i] = {slot, physical[i], merged[i]};
        if (!imports[0].slot && !imports[1].slot) { imports = {}; continue; }
        input.SetRealDispatch(real);
        pad = &input;
        for (auto& entry : imports) entry.Exchange(true);
        return;
    }
}

Il2CppObject* FindHeld(const Methods& m, Il2CppObject* camera, const std::string& path) {
    auto root = m.Get(m.Find("Component","get_transform"), camera);
    auto child = m.Find("Transform","GetChild",1);
    auto component = m.Find("Component","GetComponentInChildren",1,"Type");
    auto canvas = m.Type("Canvas"), cameraType = m.Type("Camera"), renderer = m.Type("Renderer");
    int count{};
    if (!root || !child || !component || !canvas || !cameraType || !renderer ||
        !m.Read(m.Find("Transform","get_childCount"), root, count) || count > 128) return nullptr;
    Il2CppObject* selected{};
    if (path != "auto" && path != "adapter") {
        auto create = m.api.Exports().string_new;
        if (!create) return nullptr;
        selected = m.Get(m.Find("Transform","Find",1), root, create(path.c_str()));
        if (!selected) return nullptr;
    }
    for (int i = 0; i < count; ++i) {
        auto branch = m.Get(child, root, &i);
        if (!branch || (selected && branch != selected)) continue;
        Il2CppObject* found{};
        void* args[]{canvas};
        if (!m.Call(component, branch, args, &found) || found) continue;
        args[0] = cameraType;
        if (!m.Call(component, branch, args, &found) || found) continue;
        if (m.Get(component, branch, renderer)) return branch;
    }
    return nullptr;
}
}

MotionInput::MotionInput(RealXInputDispatch real) : coordinator({}, real) {
    auto aim = Setting("UGEVR_MOTION_AIM","auto");
    auto mode = Setting("UGEVR_MOTION_MODE", Setting("UGEVR_MOTION_ENABLED","auto").c_str());
    enabled = mode != "off" && mode != "false" && mode != "0";
    left = aim == "left" || aim == "two-left";
    haptics = Setting("UGEVR_MOTION_HAPTICS","true") == "true";
    attach = aim != "off" && Setting("UGEVR_MOTION_AUTOHELDATTACHMENT","true") == "true";
    target = Setting("UGEVR_MOTION_AIMTARGET","auto");
    movement = Setting("UGEVR_MOTION_MOVEMENT","body");
    turn = Setting("UGEVR_MOTION_TURN","snap");
    snap = Number("UGEVR_MOTION_SNAPDEGREES",Number("UGEVR_MOTION_SNAP_DEGREES",30,5,90),5,90);
    smooth = Number("UGEVR_MOTION_SMOOTHDEGREESPERSECOND",
        Number("UGEVR_MOTION_SMOOTH_DEGREES_PER_SECOND",120,15,360),15,360);
    UniversalInputConfig config{};
    config.xinput.mode = XInputFallbackMode::MergeWithPhysical;
    if (turn == "snap" || turn == "smooth") config.xinput.sixDofSuppressionMask |= SuppressRightStick;
    if (movement == "off") config.xinput.sixDofSuppressionMask |= SuppressLeftStick;
    coordinator.Configure(config);
}

float MotionInput::Turn(float stick, float seconds) {
    if (std::abs(stick) < .35f) latched = false;
    if (turn == "snap" && !latched && std::abs(stick) >= .75f) {
        latched = true;
        return std::copysign(snap, stick);
    }
    return turn == "smooth" && std::abs(stick) > .15f ? smooth * stick * seconds : 0;
}

void MotionInput::Feed(VrControllerPairState controls, float seconds) {
    active = enabled && (controls.left.connected || controls.right.connected);
    if (!active) controls = {};
    yaw = Turn(controls.right.connected ? controls.right.thumbstickX : 0, seconds);
    coordinator.UpdateVrControllers(controls, seconds);
    coordinator.BeginUnityFrame(seconds);
}

UnityPose MotionInput::LocalPose(const Il2CppMat4& relative, float units) {
    const auto& m = relative.m;
    auto component = [](float v) { return .5f * std::sqrt(std::max(0.f, v)); };
    // Change handedness once, from tracking -Z to Unity local +Z.
    return {{m[12]*units, m[13]*units, -m[14]*units},
        {-std::copysign(component(1+m[0]-m[5]-m[10]),m[6]-m[9]),
         -std::copysign(component(1-m[0]+m[5]-m[10]),m[8]-m[2]),
          std::copysign(component(1-m[0]-m[5]+m[10]),m[1]-m[4]),component(1+m[0]+m[5]+m[10])}};
}

void MotionInput::Begin(Il2CppRuntimeApi& api, Il2CppObject* camera, Transport& transport,
                        Il2CppMat4& origin, float units, bool injected) {
    Restore();
    auto now = GetTickCount64();
    auto& t = transport.tracking;
    auto controls = t.controls;
    const int reference = movement == "left" ? 0 : movement == "right" ? 1 : -1;
    if (movement == "head" || (reference >= 0 && (reference ? controls.right : controls.left).connected)) {
        const auto basis = view::Product(view::InverseRigid(origin), reference < 0 ? t.head : t.hands[reference]);
        float length = std::hypot(basis.m[8],basis.m[10]);
        if (length > .001f) {
            float x = controls.left.thumbstickX, y = controls.left.thumbstickY;
            controls.left.thumbstickX = (basis.m[10]*x - basis.m[8]*y)/length;
            controls.left.thumbstickY = (basis.m[8]*x + basis.m[10]*y)/length;
        }
    }
    controls.timestampNs = now * 1000000;
    Feed(controls, lastTick ? std::min(.1f, static_cast<float>(now-lastTick)/1000) : 0);
    lastTick = now;
    if (!active) return;
    Connect(coordinator.XInput());
    float rad = yaw * .01745329252f, c = std::cos(rad), s = std::sin(rad);
    Il2CppMat4 rotation{{c,0,-s,0, 0,1,0,0, s,0,c,0, 0,0,0,1}};
    origin = view::Product(origin, rotation);
    auto rumble = coordinator.XInput().LatestHaptics();
    if (haptics && rumble.sequence != vibration) {
        vibration = rumble.sequence;
        transport.Vibrate(0, rumble.leftAmplitude);
        transport.Vibrate(1, rumble.rightAmplitude);
    }
    if (!attach || !(left ? controls.left : controls.right).connected) return;
    auto hand = view::Product(view::InverseRigid(origin), t.hands[left ? 0 : 1]);
    if (!hand.IsFinite()) return;
    auto pose = LocalPose(hand, units);
    if (!pose.Valid()) return;
    auto branch = FindHeld(Methods{api}, camera, target);
    if (!api.Exports().resolve_icall || !branch || !api.Exports().gchandle_free ||
        !api.Exports().gchandle_get_target || api.TryReadCachedNativePtr(branch, &identity) != Il2CppRuntimeStatus::Ok) return;
    runtime = &api;
    modern = injected;
    UnityIcalls calls(api.Exports().resolve_icall, injected ? Il2CppCameraAbiMode::Marshalled6000 :
                      Il2CppCameraAbiMode::Direct2018To2023);
    calls.LocalPose(local);
    if (!local.CanRead() || !local.CanWrite()) return;
    ScopedIl2CppGcHandle handle(api, branch);
    if (!handle.IsValid()) return;
    auto resolve = [&](void*& self) {
        void* native{};
        auto status = api.TryReadCachedNativePtr(handle.Target(), &native);
        self = modern ? native : branch;
        return status == Il2CppRuntimeStatus::Ok && native == identity ? status : Il2CppRuntimeStatus::DestroyedObject;
    };
    uint64_t faults{};
    if (local.Read(resolve, original, faults) != Il2CppRuntimeStatus::Ok || !original.Valid()) return;
    auto status = local.Write(resolve, pose, faults, &original);
    held = std::move(handle);
    if (status == Il2CppRuntimeStatus::Ok) coordinator.SetSixDofOwnership({left,!left});
    else Restore();
}

void MotionInput::Restore() {
    if (!held.IsValid()) return;
    auto resolve = [&](void*& self) {
        void* native{};
        auto obj = held.Target();
        auto status = runtime->TryReadCachedNativePtr(obj, &native);
        self = modern ? native : obj;
        return status == Il2CppRuntimeStatus::Ok && native == identity ? status : Il2CppRuntimeStatus::DestroyedObject;
    };
    uint64_t faults{};
    local.Write(resolve, original, faults);
    held.Release();
    coordinator.SetSixDofOwnership({});
}

void MotionInput::Stop() {
    for (auto& entry : imports) entry.Exchange(false);
    coordinator.Reset();
    active = false;
}
}
