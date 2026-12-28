#define UGEVR_BUILD_NATIVE_INPUT_ABI
#include "UniversalNativeInputAbi.h"
#include "UniversalNativeInputCoordinator.h"
#include <cmath>
#pragma comment(lib, "xinput.lib")

namespace {

using namespace ugevr::input;

UniversalNativeInputCoordinator& Coordinator() noexcept {
    static UniversalNativeInputCoordinator instance([] {
        UniversalInputConfig cfg{};
        cfg.profile = UniversalInputRoutingProfile::Disabled; // Fail-closed by default
        return cfg;
    }(), RealXInputDispatch{XInputGetState});
    // SetVibration is an offer to the VR hands. The adapter owns physical rumble.
    return instance;
}

float SanitizeFinite(float v) noexcept {
    return std::isfinite(v) ? v : 0.0f;
}

VrHandInputState FromAbiHand(const UgevrInputHandState& h) noexcept {
    VrHandInputState out{};
    out.connected = (h.connected != 0);
    out.thumbstickX = SanitizeFinite(h.thumbstickX);
    out.thumbstickY = SanitizeFinite(h.thumbstickY);
    out.trigger = SanitizeFinite(h.trigger);
    out.grip = SanitizeFinite(h.grip);
    out.primaryButton = (h.buttons & UGEVR_HAND_BTN_PRIMARY) != 0;
    out.secondaryButton = (h.buttons & UGEVR_HAND_BTN_SECONDARY) != 0;
    out.thumbstickClick = (h.buttons & UGEVR_HAND_BTN_THUMBSTICK_CLICK) != 0;
    out.menuButton = (h.buttons & UGEVR_HAND_BTN_MENU) != 0;
    return out;
}

} // namespace

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_SetRoutingProfile(
    uint32_t abiVersion,
    uint32_t profile) noexcept {
    if (abiVersion != UGEVR_INPUT_ABI_VERSION) return UGEVR_INPUT_UNSUPPORTED_VERSION;
    if (profile > static_cast<uint32_t>(UniversalInputRoutingProfile::HybridAll)) {
        return UGEVR_INPUT_INVALID_PROFILE;
    }
    try {
        Coordinator().SetRoutingProfile(static_cast<UniversalInputRoutingProfile>(profile));
        return UGEVR_INPUT_OK;
    } catch (...) {
        return UGEVR_INPUT_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_SetSixDofOwnership(
    const UgevrInputSixDofOwnership* ownership) noexcept {
    if (!ownership) return UGEVR_INPUT_INVALID_ARGUMENT;
    if (ownership->structSize != sizeof(UgevrInputSixDofOwnership)) {
        return UGEVR_INPUT_STRUCT_SIZE_MISMATCH;
    }
    if (ownership->abiVersion != UGEVR_INPUT_ABI_VERSION) {
        return UGEVR_INPUT_UNSUPPORTED_VERSION;
    }
    try {
        SixDofAttachmentOwnership own{};
        own.leftHandAttached = (ownership->flags & UGEVR_6DOF_LEFT_HAND_ATTACHED) != 0;
        own.rightHandAttached = (ownership->flags & UGEVR_6DOF_RIGHT_HAND_ATTACHED) != 0;
        own.managedLeftTrigger = (ownership->flags & UGEVR_6DOF_MANAGED_LEFT_TRIGGER) != 0;
        own.managedRightTrigger = (ownership->flags & UGEVR_6DOF_MANAGED_RIGHT_TRIGGER) != 0;
        own.managedLeftGrip = (ownership->flags & UGEVR_6DOF_MANAGED_LEFT_GRIP) != 0;
        own.managedRightGrip = (ownership->flags & UGEVR_6DOF_MANAGED_RIGHT_GRIP) != 0;
        own.uiPointerActive = (ownership->flags & UGEVR_6DOF_UI_POINTER_ACTIVE) != 0;
        Coordinator().SetSixDofOwnership(own);
        return UGEVR_INPUT_OK;
    } catch (...) {
        return UGEVR_INPUT_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_UpdateVrControllers(
    const UgevrInputControllerPair* state,
    float deltaSeconds) noexcept {
    if (!state || !std::isfinite(deltaSeconds) || deltaSeconds < 0.0f) {
        return UGEVR_INPUT_INVALID_ARGUMENT;
    }
    if (state->structSize != sizeof(UgevrInputControllerPair)) {
        return UGEVR_INPUT_STRUCT_SIZE_MISMATCH;
    }
    if (state->abiVersion != UGEVR_INPUT_ABI_VERSION) {
        return UGEVR_INPUT_UNSUPPORTED_VERSION;
    }
    try {
        VrControllerPairState pair{};
        pair.timestampNs = state->timestampNs;
        pair.left = FromAbiHand(state->left);
        pair.right = FromAbiHand(state->right);
        Coordinator().UpdateVrControllers(pair, deltaSeconds);
        return UGEVR_INPUT_OK;
    } catch (...) {
        return UGEVR_INPUT_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_BeginUnityFrame(
    uint32_t abiVersion,
    float deltaSeconds) noexcept {
    if (abiVersion != UGEVR_INPUT_ABI_VERSION) return UGEVR_INPUT_UNSUPPORTED_VERSION;
    if (!std::isfinite(deltaSeconds) || deltaSeconds < 0.0f) return UGEVR_INPUT_INVALID_ARGUMENT;
    try {
        Coordinator().BeginUnityFrame(deltaSeconds);
        return UGEVR_INPUT_OK;
    } catch (...) {
        return UGEVR_INPUT_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_ReadDiagnostics(
    UgevrInputDiagnostics* outDiagnostics) noexcept {
    if (!outDiagnostics) return UGEVR_INPUT_INVALID_ARGUMENT;
    if (outDiagnostics->structSize != sizeof(UgevrInputDiagnostics)) {
        return UGEVR_INPUT_STRUCT_SIZE_MISMATCH;
    }
    if (outDiagnostics->abiVersion != UGEVR_INPUT_ABI_VERSION) {
        return UGEVR_INPUT_UNSUPPORTED_VERSION;
    }
    try {
        const auto d = Coordinator().Diagnostics();
        outDiagnostics->profile = static_cast<uint32_t>(d.profile);
        outDiagnostics->activeXInputSuppressionMask = d.activeXInputSuppressionMask;
        outDiagnostics->activeRawInputSuppressionMask = d.activeRawInputSuppressionMask;
        outDiagnostics->hapticsActive = d.latestHaptics.active ? 1u : 0u;
        outDiagnostics->hapticsLeftAmplitude = d.latestHaptics.leftAmplitude;
        outDiagnostics->hapticsRightAmplitude = d.latestHaptics.rightAmplitude;
        outDiagnostics->pendingRawInputEvents = static_cast<uint64_t>(d.pendingRawInputEvents);
        outDiagnostics->hapticsSequence = d.latestHaptics.sequence;
        return UGEVR_INPUT_OK;
    } catch (...) {
        return UGEVR_INPUT_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_ReadGamepad(
    uint32_t abiVersion, uint32_t slot, void* state, uint32_t size) noexcept {
    if (abiVersion != UGEVR_INPUT_ABI_VERSION) return UGEVR_INPUT_UNSUPPORTED_VERSION;
    if (!state || size != sizeof(XINPUT_STATE)) return UGEVR_INPUT_INVALID_ARGUMENT;
    return Coordinator().XInput().ReadTarget(slot, static_cast<XINPUT_STATE*>(state)) == ERROR_SUCCESS
        ? UGEVR_INPUT_OK : UGEVR_INPUT_INVALID_ARGUMENT;
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrInput_SetVibration(
    uint32_t abiVersion, uint32_t slot, uint16_t low, uint16_t high) noexcept {
    if (abiVersion != UGEVR_INPUT_ABI_VERSION) return UGEVR_INPUT_UNSUPPORTED_VERSION;
    XINPUT_VIBRATION vibration{low, high};
    return Coordinator().XInput().SetState(slot, &vibration) == ERROR_SUCCESS
        ? UGEVR_INPUT_OK : UGEVR_INPUT_INVALID_ARGUMENT;
}

extern "C" __declspec(dllexport) void __cdecl UgevrInput_Reset() noexcept {
    try {
        Coordinator().Reset();
    } catch (...) {
    }
}
