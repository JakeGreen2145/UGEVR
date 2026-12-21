#include <Windows.h>
#include <cstring>
#include "openvr.h"

namespace {
vr::IVRSystem* sceneSystem{};
bool opened{};
constexpr char serial[] = "unityvr-diagnostic-simulated-hmd-001";
#ifdef UGEVR_POWERWASH_PLAYER
constexpr char appKey[] = "system.generated.powerwashsimulator.exe";
#else
constexpr char appKey[] = "system.generated.il2cppopenvr.exe";
#endif
struct Eye {
    float pose[12];
    float tangents[4];
};
}

extern "C" __declspec(dllexport) int OpenVrFixtureOpen()
{
    if (opened) return 0;
    vr::EVRInitError error = vr::VRInitError_None;
    auto* candidate = vr::VR_Init(&error, vr::VRApplication_Scene);
    if (error != vr::VRInitError_None || !candidate) return 0;
    char actualSerial[128]{}, actualKey[128]{};
    vr::ETrackedPropertyError propertyError = vr::TrackedProp_Success;
    const auto length = candidate->GetStringTrackedDeviceProperty(vr::k_unTrackedDeviceIndex_Hmd,
        vr::Prop_SerialNumber_String, actualSerial, sizeof(actualSerial), &propertyError);
    auto* apps = vr::VRApplications();
    if (propertyError != vr::TrackedProp_Success || length != sizeof(serial) ||
        std::strcmp(actualSerial, serial) || !vr::VRCompositor() || !apps ||
        apps->GetApplicationKeyByProcessId(GetCurrentProcessId(), actualKey, sizeof(actualKey)) != vr::VRApplicationError_None ||
        std::memcmp(actualKey, appKey, sizeof(appKey)) != 0) {
        vr::VR_Shutdown();
        return 0;
    }
    sceneSystem = candidate;
    opened = true;
    return 1;
}

extern "C" __declspec(dllexport) int OpenVrFixtureEye(int eye, Eye* output)
{
    if (!opened || !output || eye < 0 || eye > 1) return 0;
    const auto side = static_cast<vr::EVREye>(eye);
    const auto transform = sceneSystem->GetEyeToHeadTransform(side);
    static_assert(sizeof(output->pose) == sizeof(transform.m), "Unexpected OpenVR eye ABI");
    std::memcpy(output->pose, transform.m, sizeof(transform.m));
    auto& t = output->tangents;
    sceneSystem->GetProjectionRaw(side, &t[0], &t[1], &t[2], &t[3]);
    return 1;
}

extern "C" __declspec(dllexport) int OpenVrFixturePresentation(uint32_t* values, float* opacity)
{
    if (!opened || !values || !opacity) return 0;
    auto* compositor = vr::VRCompositor();
    if (!compositor) return 0;
    values[0] = GetCurrentProcessId();
    values[1] = compositor->GetCurrentSceneFocusProcess();
    values[2] = compositor->GetLastFrameRenderer();
    values[5] = compositor->CanRenderScene() ? 1 : 0;
    opacity[0] = compositor->GetCurrentGridAlpha();
    opacity[1] = compositor->GetCurrentFadeColor().a;
    vr::Compositor_FrameTiming timing{};
    timing.m_nSize = sizeof(timing);
    const bool valid = compositor->GetFrameTiming(&timing);
    values[3] = valid ? timing.m_nFrameIndex : 0;
    values[4] = valid ? timing.m_nNumFramePresents : 0;
    return valid ? 1 : 0;
}

extern "C" __declspec(dllexport) void OpenVrFixtureClose()
{
    if (!opened) return;
    if (auto* compositor = vr::VRCompositor()) compositor->ClearLastSubmittedFrame();
    vr::VR_Shutdown();
    sceneSystem = nullptr;
    opened = false;
}
