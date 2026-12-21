#include <Windows.h>
#include <cstdint>
#include <cstring>
#include "openvr.h"

namespace {
vr::IVRSystem* sceneSystem{};
bool opened{};
constexpr char serial[] = "unityvr-diagnostic-simulated-hmd-001";
#if defined(UGEVR_ORI_PLAYER)
constexpr char appKey[] = "steam.app.1057090";
#elif defined(UGEVR_POWERWASH_PLAYER)
constexpr char appKey[] = "steam.app.1290000";
#else
constexpr char appKey[] = "system.generated.il2cppopenvr.exe";
#endif

template<size_t N, size_t M>
constexpr bool Exact(const char (&actual)[N], const char (&expected)[M])
{
    if (N < M) return false;
    for (size_t i = 0; i < M; ++i)
        if (actual[i] != expected[i]) return false;
    return true;
}

#ifdef UGEVR_POWERWASH_PLAYER
static_assert(Exact("steam.app.1290000", appKey));
static_assert(!Exact("system.generated.powerwashsimulator.exe", appKey));
static_assert(!Exact("steam.overlay.1290000", appKey));
static_assert(!Exact("steam.app.12900000", appKey));
#endif
#ifdef UGEVR_ORI_PLAYER
static_assert(Exact("steam.app.1057090", appKey));
static_assert(!Exact("system.generated.oriwotw.exe", appKey));
static_assert(!Exact("steam.overlay.1057090", appKey));
static_assert(!Exact("steam.app.10570900", appKey));
static_assert(!Exact("steam.app.1290000", appKey));
#endif

enum class AdmissionStage : int32_t {
    None, Open, Duplicate, Init, SerialQuery, SerialMismatch, Compositor, Applications, AppKeyQuery, AppKeyMismatch
};
struct Admission {
    AdmissionStage stage{};
    int32_t init{}, property{}, application{};
    uint32_t pid{};
};
Admission admission{};

struct Eye {
    float pose[12];
    float tangents[4];
};
}

extern "C" __declspec(dllexport) int OpenVrFixtureOpen()
{
    admission = {};
    admission.pid = GetCurrentProcessId();
    if (opened) {
        admission.stage = AdmissionStage::Duplicate;
        return 0;
    }
    vr::EVRInitError error = vr::VRInitError_None;
    auto* candidate = vr::VR_Init(&error, vr::VRApplication_Scene);
    admission.init = error;
    if (error != vr::VRInitError_None || !candidate) {
        admission.stage = AdmissionStage::Init;
        return 0;
    }
    const auto refuse = [](AdmissionStage stage) {
        admission.stage = stage;
        vr::VR_Shutdown();
        return 0;
    };
    char actualSerial[128]{}, actualKey[128]{};
    vr::ETrackedPropertyError propertyError = vr::TrackedProp_Success;
    const auto length = candidate->GetStringTrackedDeviceProperty(vr::k_unTrackedDeviceIndex_Hmd,
        vr::Prop_SerialNumber_String, actualSerial, sizeof(actualSerial), &propertyError);
    admission.property = propertyError;
    if (propertyError != vr::TrackedProp_Success) return refuse(AdmissionStage::SerialQuery);
    if (length != sizeof(serial) || !Exact(actualSerial, serial)) return refuse(AdmissionStage::SerialMismatch);
    if (!vr::VRCompositor()) return refuse(AdmissionStage::Compositor);
    auto* apps = vr::VRApplications();
    if (!apps) return refuse(AdmissionStage::Applications);
    const auto application = apps->GetApplicationKeyByProcessId(admission.pid, actualKey, sizeof(actualKey));
    admission.application = application;
    if (application != vr::VRApplicationError_None) return refuse(AdmissionStage::AppKeyQuery);
    if (!Exact(actualKey, appKey)) return refuse(AdmissionStage::AppKeyMismatch);
    sceneSystem = candidate;
    opened = true;
    admission.stage = AdmissionStage::Open;
    return 1;
}

extern "C" __declspec(dllexport) void OpenVrFixtureReadAdmission(Admission* output)
{
    if (output) *output = admission;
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
