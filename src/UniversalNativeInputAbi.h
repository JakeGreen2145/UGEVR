#pragma once

#include <cstdint>

#ifdef UGEVR_BUILD_NATIVE_INPUT_ABI
#define UGEVR_INPUT_ABI_EXPORT extern "C" __declspec(dllexport)
#else
#define UGEVR_INPUT_ABI_EXPORT extern "C"
#endif

constexpr uint32_t UGEVR_INPUT_ABI_VERSION = 1u;

enum UgevrInputAbiStatus : int32_t {
    UGEVR_INPUT_OK = 0,
    UGEVR_INPUT_INVALID_ARGUMENT = -1,
    UGEVR_INPUT_UNSUPPORTED_VERSION = -2,
    UGEVR_INPUT_STRUCT_SIZE_MISMATCH = -3,
    UGEVR_INPUT_INVALID_PROFILE = -4,
    UGEVR_INPUT_INTERNAL_ERROR = -5,
};

enum UgevrInputHandButtonBits : uint32_t {
    UGEVR_HAND_BTN_PRIMARY = 1u << 0,
    UGEVR_HAND_BTN_SECONDARY = 1u << 1,
    UGEVR_HAND_BTN_THUMBSTICK_CLICK = 1u << 2,
    UGEVR_HAND_BTN_MENU = 1u << 3,
};

enum UgevrInputSixDofFlagBits : uint32_t {
    UGEVR_6DOF_NONE = 0u,
    UGEVR_6DOF_LEFT_HAND_ATTACHED = 1u << 0,
    UGEVR_6DOF_RIGHT_HAND_ATTACHED = 1u << 1,
    UGEVR_6DOF_MANAGED_LEFT_TRIGGER = 1u << 2,
    UGEVR_6DOF_MANAGED_RIGHT_TRIGGER = 1u << 3,
    UGEVR_6DOF_MANAGED_LEFT_GRIP = 1u << 4,
    UGEVR_6DOF_MANAGED_RIGHT_GRIP = 1u << 5,
    UGEVR_6DOF_UI_POINTER_ACTIVE = 1u << 6,
};

struct UgevrInputHandState {
    uint32_t connected;
    float thumbstickX;
    float thumbstickY;
    float trigger;
    float grip;
    uint32_t buttons;
    uint32_t reserved0;
    uint32_t reserved1;
};

struct UgevrInputControllerPair {
    uint32_t structSize;
    uint32_t abiVersion;
    uint64_t timestampNs;
    UgevrInputHandState left;
    UgevrInputHandState right;
};

struct UgevrInputSixDofOwnership {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t flags;
    uint32_t reserved;
};

struct UgevrInputDiagnostics {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t profile;
    uint32_t activeXInputSuppressionMask;
    uint32_t activeRawInputSuppressionMask;
    uint32_t hapticsActive;
    float hapticsLeftAmplitude;
    float hapticsRightAmplitude;
    uint64_t pendingRawInputEvents;
    uint64_t hapticsSequence;
};

static_assert(sizeof(UgevrInputHandState) == 32, "UgevrInputHandState ABI size");
static_assert(sizeof(UgevrInputControllerPair) == 80, "UgevrInputControllerPair ABI size");
static_assert(sizeof(UgevrInputSixDofOwnership) == 16, "UgevrInputSixDofOwnership ABI size");
static_assert(sizeof(UgevrInputDiagnostics) == 48, "UgevrInputDiagnostics ABI size");

// Exception-safe, version-gated C-ABI exports for UniversalNativeInputCoordinator.
// Singleton coordinator starts in Disabled (0) mode (fail-closed by default).
UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_SetRoutingProfile(
    uint32_t abiVersion,
    uint32_t profile) noexcept;

UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_SetSixDofOwnership(
    const UgevrInputSixDofOwnership* ownership) noexcept;

UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_UpdateVrControllers(
    const UgevrInputControllerPair* state,
    float deltaSeconds) noexcept;

UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_BeginUnityFrame(
    uint32_t abiVersion,
    float deltaSeconds) noexcept;

UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_ReadDiagnostics(
    UgevrInputDiagnostics* outDiagnostics) noexcept;

// Cooperative adapter entry points. Device slots are XInput user indices,
// never Unity device IDs, OpenVR device indices, or OpenXR subaction paths.
UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_ReadGamepad(
    uint32_t abiVersion, uint32_t slot, void* state, uint32_t size) noexcept;
UGEVR_INPUT_ABI_EXPORT int32_t __cdecl UgevrInput_SetVibration(
    uint32_t abiVersion, uint32_t slot, uint16_t low, uint16_t high) noexcept;

UGEVR_INPUT_ABI_EXPORT void __cdecl UgevrInput_Reset() noexcept;

#undef UGEVR_INPUT_ABI_EXPORT
