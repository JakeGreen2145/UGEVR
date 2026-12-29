// Process-scoped Steam Frame -> Linux gamepad bridge. Use explicit SteamVR
// actions because legacy controller masks merge several D-pad directions.
#include "openvr.h"
#include <linux/uinput.h>
#include <sys/prctl.h>
#include <fcntl.h>
#include <unistd.h>
#include <algorithm>
#include <array>
#include <cerrno>
#include <charconv>
#include <cmath>
#include <csignal>
#include <cstdio>
#include <cstring>
#include <string>

namespace {
using namespace vr;
volatile sig_atomic_t stopping;
void Stop(int) { stopping = 1; }

enum Action { Down, Up, Left, Right, A, B, X, Y, Menu, View, LB, RB, LS, RS, LStick, RStick, LT, RT, Count };
constexpr const char* names[Count] = {
    "dpad_down","dpad_up","dpad_left","dpad_right","a","b","x","y","menu","view",
    "left_bumper","right_bumper","left_click","right_click","left_stick","right_stick",
    "left_trigger","right_trigger"
};
constexpr int keys[] = { BTN_A, BTN_B, BTN_X, BTN_Y, BTN_START, BTN_SELECT,
                         BTN_TL, BTN_TR, BTN_THUMBL, BTN_THUMBR };
struct Axis { int code, min, max; };
constexpr Axis axes[] = {
    {ABS_X,-32768,32767}, {ABS_Y,-32768,32767}, {ABS_RX,-32768,32767}, {ABS_RY,-32768,32767},
    {ABS_Z,0,255}, {ABS_RZ,0,255}, {ABS_HAT0X,-1,1}, {ABS_HAT0Y,-1,1}
};
struct State {
    std::array<int,std::size(keys)> buttons{};
    std::array<int,std::size(axes)> values{};
};

struct Gamepad {
    int fd = -1;
    State previous{};
    bool created = false;

    bool Create() {
        fd = open("/dev/uinput",O_WRONLY | O_NONBLOCK | O_CLOEXEC);
        if (fd < 0 || ioctl(fd,UI_SET_EVBIT,EV_KEY) < 0 || ioctl(fd,UI_SET_EVBIT,EV_ABS) < 0) return false;
        for (auto key : keys) if (ioctl(fd,UI_SET_KEYBIT,key) < 0) return false;
        // Keep the guide slot reserved so SDL numbers stick clicks 9 and 10.
        // SteamVR owns the system button, so the bridge never presses it.
        if (ioctl(fd,UI_SET_KEYBIT,BTN_MODE) < 0) return false;
        for (auto axis : axes) {
            uinput_abs_setup setup{};
            setup.code = axis.code;
            setup.absinfo.minimum = axis.min;
            setup.absinfo.maximum = axis.max;
            if (ioctl(fd,UI_SET_ABSBIT,axis.code) < 0 || ioctl(fd,UI_ABS_SETUP,&setup) < 0) return false;
        }
        uinput_setup setup{};
        // Match Steam's virtual Xbox layout so Steam Input doesn't remap its own output.
        setup.id = {BUS_USB,0x28de,0x11ff,1};
        std::snprintf(setup.name,sizeof(setup.name),"Steam Virtual Gamepad");
        if (ioctl(fd,UI_DEV_SETUP,&setup) < 0 || ioctl(fd,UI_DEV_CREATE) < 0) return false;
        created = true;
        std::fprintf(stderr,"UGEVR: Steam Frame gamepad connected\n");
        return true;
    }

    bool Send(const State& next) {
        input_event events[std::size(keys)+std::size(axes)+1]{};
        size_t n = 0;
        auto add = [&](int type, int code, int value) {
            auto& e = events[n++];
            e.type = type;
            e.code = code;
            e.value = value;
        };
        for (size_t i = 0; i < std::size(keys); ++i)
            if (previous.buttons[i] != next.buttons[i]) add(EV_KEY,keys[i],next.buttons[i]);
        for (size_t i = 0; i < std::size(axes); ++i)
            if (previous.values[i] != next.values[i]) add(EV_ABS,axes[i].code,next.values[i]);
        if (!n) return true;
        add(EV_SYN,SYN_REPORT,0);
        auto bytes = static_cast<ssize_t>(n*sizeof(input_event));
        ssize_t written;
        do { written = write(fd,events,bytes); } while (written < 0 && errno == EINTR);
        if (written != bytes) {
            if (written >= 0) errno = EIO;
            return false;
        }
        previous = next;
        return true;
    }

    ~Gamepad() {
        if (created) {
            Send({});
            ioctl(fd,UI_DEV_DESTROY);
        }
        if (fd >= 0) close(fd);
    }
};

bool Focused(const std::string& expected) {
    auto apps = VRApplications();
    auto pid = apps->GetCurrentSceneProcessId();
    char key[k_unMaxApplicationKeyLength]{};
    return pid && apps->GetApplicationKeyByProcessId(pid,key,sizeof(key)) == VRApplicationError_None &&
        expected == key && !VROverlay()->IsDashboardVisible();
}

bool FrameHand(IVRSystem* system, ETrackedControllerRole role) {
    auto device = system->GetTrackedDeviceIndexForControllerRole(role);
    if (device >= k_unMaxTrackedDeviceCount || !system->IsTrackedDeviceConnected(device)) return false;
    char model[128]{};
    ETrackedPropertyError error{};
    system->GetStringTrackedDeviceProperty(device,Prop_ControllerType_String,model,sizeof(model),&error);
    return error == TrackedProp_Success && !std::strcmp(model,"frame_controller");
}

struct Actions {
    IVRInput* input = VRInput();
    VRActiveActionSet_t set{};
    VRActionHandle_t handles[Count]{};
    VRInputValueHandle_t hands[2]{};

    bool Bind(const char* path) {
        if (!input || input->SetActionManifestPath(path) ||
            input->GetActionSetHandle("/actions/game",&set.ulActionSet) ||
            input->GetInputSourceHandle("/user/hand/left",&hands[0]) ||
            input->GetInputSourceHandle("/user/hand/right",&hands[1])) return false;
        for (int i = 0; i < Count; ++i) {
            auto name = std::string("/actions/game/in/")+names[i];
            if (input->GetActionHandle(name.c_str(),&handles[i])) return false;
        }
        return true;
    }

    bool Read(IVRSystem* system, State& state) {
        if (input->UpdateActionState(&set,sizeof(set),1)) return false;
        const bool frame[]{FrameHand(system,TrackedControllerRole_LeftHand),
                           FrameHand(system,TrackedControllerRole_RightHand)};
        bool active = false;
        int pressed[LStick]{};
        for (int i = 0; i < LStick; ++i) {
            int side = (i <= Right || i == View || i == LB || i == LS) ? 0 : 1;
            InputDigitalActionData_t v{};
            if (!frame[side] || input->GetDigitalActionData(handles[i],&v,sizeof(v),hands[side]) || !v.bActive)
                continue;
            active = true;
            pressed[i] = v.bState;
        }
        std::copy(pressed+A,pressed+LStick,state.buttons.begin());
        state.values[6] = pressed[Right]-pressed[Left];
        state.values[7] = pressed[Down]-pressed[Up];
        for (int i = LStick; i < Count; ++i) {
            int side = i == RStick || i == RT;
            InputAnalogActionData_t v{};
            if (!frame[side] || input->GetAnalogActionData(handles[i],&v,sizeof(v),hands[side]) ||
                !v.bActive || !std::isfinite(v.x) || !std::isfinite(v.y)) continue;
            active = true;
            if (i >= LT) state.values[4+side] = std::lround(std::clamp(v.x,0.f,1.f)*255);
            else {
                state.values[2*side] = std::lround(std::clamp(v.x,-1.f,1.f)*32767);
                state.values[2*side+1] = std::lround(std::clamp(-v.y,-1.f,1.f)*32767);
            }
        }
        return active;
    }
};

int Run(IVRSystem* system, const char* manifest, const std::string& key) {
    Actions actions;
    if (!VRApplications() || !VROverlay() || !actions.Bind(manifest)) {
        std::fprintf(stderr,"UGEVR: Steam Frame input or action bindings unavailable\n");
        return 1;
    }
    Gamepad pad;
    while (!stopping) {
        VREvent_t event{};
        while (system->PollNextEvent(&event,sizeof(event))) {
            if (event.eventType == VREvent_Quit) {
                system->AcknowledgeQuit_Exiting();
                return 0;
            }
        }
        State state{};
        bool bound = actions.Read(system,state);
        bool focused = bound && Focused(key);
        if (!focused) state = {};
        if (focused && !pad.created && !pad.Create()) {
            std::perror("UGEVR: cannot create gamepad via /dev/uinput");
            return 1;
        }
        if (pad.created && !pad.Send(state)) {
            std::perror("UGEVR: gamepad write failed");
            return 1;
        }
        usleep(10000);
    }
    return 0;
}
}

int main(int argc, char** argv) {
    auto parent = getppid();
    std::signal(SIGINT,Stop);
    std::signal(SIGTERM,Stop);
    if (parent <= 1 || prctl(PR_SET_PDEATHSIG,SIGTERM) || getppid() != parent) return 1;
    if (argc != 3 || argv[1][0] != '/') return 2;
    uint32_t id{};
    auto end = argv[2]+std::strlen(argv[2]);
    auto parsed = std::from_chars(argv[2],end,id);
    if (parsed.ec != std::errc{} || parsed.ptr != end || !id) return 2;
    vr::EVRInitError error{};
    auto system = vr::VR_Init(&error,vr::VRApplication_Background);
    if (!system) {
        std::fprintf(stderr,"UGEVR: SteamVR unavailable (%d)\n",error);
        return 1;
    }
    int status = Run(system,argv[1],"steam.app."+std::to_string(id));
    vr::VR_Shutdown();
    return status;
}
