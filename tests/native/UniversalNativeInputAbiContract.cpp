#include "../../src/UniversalNativeInputAbi.h"
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <windows.h>
#include <Xinput.h>

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

using FnSetProfile = int32_t(__cdecl*)(uint32_t, uint32_t);
using FnSetSixDof = int32_t(__cdecl*)(const UgevrInputSixDofOwnership*);
using FnUpdateVr = int32_t(__cdecl*)(const UgevrInputControllerPair*, float);
using FnBeginFrame = int32_t(__cdecl*)(uint32_t, float);
using FnReadDiag = int32_t(__cdecl*)(UgevrInputDiagnostics*);
using FnReset = void(__cdecl*)();

} // namespace

int main() {
    HMODULE mod = LoadLibraryW(L"UniversalNativeInputAbiTest.dll");
    Check(mod != nullptr, "Load UniversalNativeInputAbiTest.dll");

    auto setProfile = reinterpret_cast<FnSetProfile>(GetProcAddress(mod, "UgevrInput_SetRoutingProfile"));
    auto setSixDof = reinterpret_cast<FnSetSixDof>(GetProcAddress(mod, "UgevrInput_SetSixDofOwnership"));
    auto updateVr = reinterpret_cast<FnUpdateVr>(GetProcAddress(mod, "UgevrInput_UpdateVrControllers"));
    auto beginFrame = reinterpret_cast<FnBeginFrame>(GetProcAddress(mod, "UgevrInput_BeginUnityFrame"));
    auto readDiag = reinterpret_cast<FnReadDiag>(GetProcAddress(mod, "UgevrInput_ReadDiagnostics"));
    auto reset = reinterpret_cast<FnReset>(GetProcAddress(mod, "UgevrInput_Reset"));
    Check(setProfile && setSixDof && updateVr && beginFrame && readDiag && reset, "Resolve all C-ABI exports");

    auto rumble = reinterpret_cast<decltype(&UgevrInput_SetVibration)>(GetProcAddress(mod, "UgevrInput_SetVibration"));
    auto read = reinterpret_cast<decltype(&UgevrInput_ReadGamepad)>(GetProcAddress(mod, "UgevrInput_ReadGamepad"));
    Check(rumble && read && rumble(1, 0, 100, 200) != 0, "Disabled feedback is refused");

    // 1. Default state is Disabled (fail-closed).
    UgevrInputDiagnostics diag{};
    diag.structSize = sizeof(diag);
    diag.abiVersion = UGEVR_INPUT_ABI_VERSION;
    Check(readDiag(&diag) == UGEVR_INPUT_OK && diag.profile == 0u, "Singleton starts in Disabled profile");

    // 2. Reject bad ABI versions, struct sizes, null pointers, invalid profiles, and invalid deltaSeconds.
    Check(setProfile(UGEVR_INPUT_ABI_VERSION + 1u, 1u) == UGEVR_INPUT_UNSUPPORTED_VERSION, "Reject bad ABI version");
    Check(setProfile(UGEVR_INPUT_ABI_VERSION, 99u) == UGEVR_INPUT_INVALID_PROFILE, "Reject invalid profile");
    Check(setSixDof(nullptr) == UGEVR_INPUT_INVALID_ARGUMENT, "Reject null ownership");
    Check(updateVr(nullptr, 0.016f) == UGEVR_INPUT_INVALID_ARGUMENT, "Reject null controller pair");
    Check(readDiag(nullptr) == UGEVR_INPUT_INVALID_ARGUMENT, "Reject null diagnostics");
    Check(beginFrame(UGEVR_INPUT_ABI_VERSION, -0.01f) == UGEVR_INPUT_INVALID_ARGUMENT, "Reject negative dt");
    Check(beginFrame(UGEVR_INPUT_ABI_VERSION, std::numeric_limits<float>::quiet_NaN()) == UGEVR_INPUT_INVALID_ARGUMENT,
          "Reject NaN dt");

    UgevrInputDiagnostics badSizeDiag = diag;
    badSizeDiag.structSize = sizeof(diag) - 4;
    Check(readDiag(&badSizeDiag) == UGEVR_INPUT_STRUCT_SIZE_MISMATCH, "Reject diagnostics structSize mismatch");

    // 3. Valid lifecycle: switch to KeyboardMouseOnly, apply 6DOF right-trigger ownership, feed controllers & frame.
    Check(setProfile(UGEVR_INPUT_ABI_VERSION, 2u) == UGEVR_INPUT_OK, "Set KeyboardMouseOnly profile");
    UgevrInputSixDofOwnership own{};
    own.structSize = sizeof(own);
    own.abiVersion = UGEVR_INPUT_ABI_VERSION;
    own.flags = UGEVR_6DOF_RIGHT_HAND_ATTACHED | UGEVR_6DOF_MANAGED_RIGHT_TRIGGER;
    Check(setSixDof(&own) == UGEVR_INPUT_OK, "Set 6DOF ownership");

    UgevrInputControllerPair pair{};
    pair.structSize = sizeof(pair);
    pair.abiVersion = UGEVR_INPUT_ABI_VERSION;
    pair.timestampNs = 123456789ull;
    pair.left.connected = 1u;
    pair.left.thumbstickY = 1.0f; // W down
    pair.right.connected = 1u;
    pair.right.trigger = 1.0f;    // suppressed by 6DOF ownership
    Check(updateVr(&pair, 0.016f) == UGEVR_INPUT_OK, "UpdateVrControllers succeeds");
    Check(beginFrame(UGEVR_INPUT_ABI_VERSION, 0.016f) == UGEVR_INPUT_OK, "BeginUnityFrame succeeds");

    Check(readDiag(&diag) == UGEVR_INPUT_OK, "ReadDiagnostics succeeds");
    Check(diag.profile == 2u, "Diagnostics report KeyboardMouseOnly");
    Check(diag.activeXInputSuppressionMask != 0u && diag.activeRawInputSuppressionMask != 0u,
          "Diagnostics reflect active 6DOF suppression masks");
    Check(diag.pendingRawInputEvents >= 1u, "KeyboardMouseOnly queued RawInput W event");

    // 4. Reset restores fail-closed Disabled state, clears 6DOF suppression, and
    //    forgets the cached VR controller sample so re-enabling does not replay held inputs.
    reset();
    Check(readDiag(&diag) == UGEVR_INPUT_OK && diag.profile == 0u &&
          diag.activeXInputSuppressionMask == 0u && diag.activeRawInputSuppressionMask == 0u,
          "Reset restores Disabled profile and clears suppression masks");
    const uint64_t pendingAfterReset = diag.pendingRawInputEvents;

    // Re-enable KeyboardMouseOnly without feeding a new VR controller sample:
    // the previously held left stick (W) and right trigger (LMB) must NOT replay.
    Check(setProfile(UGEVR_INPUT_ABI_VERSION, 2u) == UGEVR_INPUT_OK, "Re-enable KeyboardMouseOnly after Reset");
    Check(readDiag(&diag) == UGEVR_INPUT_OK && diag.profile == 2u, "Diagnostics report re-enabled profile");
    Check(diag.pendingRawInputEvents == pendingAfterReset,
          "Re-enabling after Reset without a fresh sample does not replay held inputs");
    reset();

    XINPUT_STATE pad{};
    Check(setProfile(1, 1) == 0 && updateVr(&pair, .01f) == 0, "Enable paired XInput");
    // A real physical stick may cancel any axis on the test machine.
    Check(read(1, 0, &pad, sizeof(pad)) == 0 && pad.Gamepad.bRightTrigger == 255, "Read owned trigger");
    Check(read(1, 1, &pad, sizeof(pad)) != 0 && rumble(1, 1, 0xffff, 0) != 0, "Reject wrong slot");
    Check(rumble(1, 0, 0xffff, 0) == 0 && readDiag(&diag) == 0 && diag.hapticsActive &&
        diag.hapticsLeftAmplitude == 1 && !diag.hapticsRightAmplitude, "Owned hand feedback");
    Check(rumble(1, 0, 0, 0) == 0 && readDiag(&diag) == 0 && !diag.hapticsActive, "Explicit stop");
    reset();
    Check(rumble(1, 0, 0xffff, 0) != 0, "No feedback after reset");
    FreeLibrary(mod);
    std::printf("UniversalNativeInputAbiContract: ALL PASSED\n");
    return 0;
}
