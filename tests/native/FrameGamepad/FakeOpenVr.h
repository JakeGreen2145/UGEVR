// Minimal SteamVR surface for the Linux gamepad process test. Only the
// temporary test include directory exposes this file as openvr.h.
#pragma once
#include <cassert>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iostream>
#include <sstream>
#include <string>
#include <vector>

namespace vr {
using VRInputValueHandle_t = uint64_t;
using VRActionHandle_t = uint64_t;
enum ETrackedControllerRole { TrackedControllerRole_LeftHand = 1, TrackedControllerRole_RightHand = 2 };
enum ETrackedPropertyError { TrackedProp_Success, TrackedProp_UnknownProperty };
enum EVRInitError { VRInitError_None };
enum { VRApplication_Background, VRApplicationError_None, Prop_ControllerType_String, VREvent_Quit };
constexpr unsigned k_unMaxTrackedDeviceCount = 64, k_unMaxApplicationKeyLength = 128;
struct VREvent_t { int eventType; };
struct VRActiveActionSet_t { uint64_t ulActionSet; };
struct InputDigitalActionData_t { bool bActive, bState; };
struct InputAnalogActionData_t { bool bActive; float x, y; };

struct Action {
    std::string path;
    unsigned hand, channels;
    float x{}, y{};
};

inline std::string mode;
inline std::vector<Action> actions;

struct IVRSystem {
    bool PollNextEvent(VREvent_t* event, unsigned) {
        std::string line;
        if (!std::getline(std::cin,line)) {
            event->eventType = VREvent_Quit;
            return true;
        }
        for (auto& action : actions) action.x = action.y = 0;
        std::istringstream row(line);
        row >> mode;
        size_t id;
        std::string x, y;
        while (row >> id >> x >> y) {
            actions.at(id).x = std::stof(x);
            actions.at(id).y = std::stof(y);
        }
        return false;
    }
    void AcknowledgeQuit_Exiting() {}
    unsigned GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole role) {
        if (role == TrackedControllerRole_LeftHand) return mode == "missing_left" ? UINT32_MAX : 7;
        return 23;
    }
    bool IsTrackedDeviceConnected(unsigned device) {
        assert(device == 7 || device == 23);
        return mode != "disconnected" && !(device == 23 && mode == "lost_right");
    }
    void GetStringTrackedDeviceProperty(unsigned device, int prop, char* out, unsigned size, ETrackedPropertyError* error) {
        assert(prop == Prop_ControllerType_String);
        *error = mode == "property_error" ? TrackedProp_UnknownProperty : TrackedProp_Success;
        std::snprintf(out, size, "%s", device == 23 && mode == "foreign_right" ? "other" : "frame_controller");
    }
};

struct IVRInput {
    int SetActionManifestPath(const char* path) {
        std::ifstream manifest(path);
        Action action{};
        while (manifest >> action.path >> action.hand >> action.channels) actions.push_back(action);
        return actions.empty();
    }
    int GetActionSetHandle(const char* name, uint64_t* handle) {
        *handle = 44;
        return std::strcmp(name,"/actions/game") != 0;
    }
    int GetInputSourceHandle(const char* path, VRInputValueHandle_t* hand) {
        if (!std::strcmp(path,"/user/hand/left")) *hand = 10;
        else if (!std::strcmp(path,"/user/hand/right")) *hand = 20;
        else return 1;
        return 0;
    }
    int GetActionHandle(const char* path, VRActionHandle_t* handle) {
        for (size_t i = 0; i < actions.size(); ++i) {
            if (path != actions[i].path) continue;
            *handle = i + 100;
            return 0;
        }
        return 1;
    }
    int UpdateActionState(VRActiveActionSet_t* set, unsigned size, unsigned count) {
        assert(count == 1 && size == sizeof(*set) && set->ulActionSet == 44);
        return mode == "update_error";
    }
    int GetDigitalActionData(VRActionHandle_t id, InputDigitalActionData_t* data, unsigned size, VRInputValueHandle_t hand) {
        const auto& action = actions.at(id-100);
        assert(size == sizeof(*data) && action.channels == 0 && hand == action.hand);
        *data = {mode != "inactive", action.x != 0};
        return mode == "read_error";
    }
    int GetAnalogActionData(VRActionHandle_t id, InputAnalogActionData_t* data, unsigned size, VRInputValueHandle_t hand) {
        const auto& action = actions.at(id-100);
        assert(size == sizeof(*data) && action.channels > 0 && hand == action.hand);
        *data = {mode != "inactive", action.x, action.y};
        return mode == "read_error";
    }
};

struct Scene {
    unsigned GetCurrentSceneProcessId() { return mode == "no_scene" ? 0 : 4321; }
    int GetApplicationKeyByProcessId(unsigned pid, char* key, unsigned size) {
        assert(pid == 4321);
        std::snprintf(key,size,"steam.app.%s",mode == "other_game" ? "1230" : "123");
        return mode == "scene_error" ? -1 : VRApplicationError_None;
    }
    bool IsDashboardVisible() { return mode == "dashboard"; }
};

inline IVRSystem* VR_Init(EVRInitError*, int app) {
    assert(app == VRApplication_Background);
    static IVRSystem system;
    return &system;
}
inline void VR_Shutdown() {}
inline IVRInput* VRInput() { static IVRInput input; return &input; }
inline Scene* VRApplications() { static Scene scene; return &scene; }
inline Scene* VROverlay() { return VRApplications(); }
}
