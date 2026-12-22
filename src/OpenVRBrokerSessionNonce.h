#pragma once
#include "../diagnostics/test-hmd-driver/source/broker_session_nonce.h"
#include "../vendor/openvr.h"
#include <cstdint>
#include <string_view>

namespace ugevr::d3d12 {

using ugevr::test_hmd::BrokerSessionNonce;
using ugevr::test_hmd::BrokerSessionStatus;
using ugevr::test_hmd::BrokerSessionVerification;
using ugevr::test_hmd::kBrokerSettingsSection;
using ugevr::test_hmd::kBrokerSessionNonceSettingKey;
using ugevr::test_hmd::kBrokerSessionNonceHexLength;

inline constexpr vr::ETrackedDeviceProperty kBrokerSessionNonceProperty =
    static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerSessionNonceString);
inline constexpr vr::ETrackedDeviceProperty kBrokerServerPidProperty =
    static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerServerPidInt32);

static_assert(ugevr::test_hmd::kPropBrokerSessionNonceString >= vr::Prop_VendorSpecific_Reserved_Start &&
              ugevr::test_hmd::kPropBrokerSessionNonceString <= vr::Prop_VendorSpecific_Reserved_End,
              "kBrokerSessionNonceProperty must stay within OpenVR vendor-specific reserved range.");
static_assert(ugevr::test_hmd::kPropBrokerServerPidInt32 >= vr::Prop_VendorSpecific_Reserved_Start &&
              ugevr::test_hmd::kPropBrokerServerPidInt32 <= vr::Prop_VendorSpecific_Reserved_End,
              "kBrokerServerPidProperty must stay within OpenVR vendor-specific reserved range.");
static_assert(vr::k_unTrackedDeviceIndex_Hmd == 0u,
              "OpenVR HMD device index must be 0.");
static_assert(static_cast<int32_t>(vr::TrackedProp_Success) == 0 &&
              static_cast<int32_t>(vr::TrackedProp_UnknownProperty) == 4 &&
              static_cast<int32_t>(vr::TrackedProp_ValueNotProvidedByDevice) == 7,
              "OpenVR tracked property error codes must match broker_session_nonce.h constants.");

// Shared helper for player and observer processes to verify the connected OpenVR
// broker's HMD session nonce (constant-time) and optionally vrserver.exe PID.
// Templated on SystemT for offline unit testing with a lightweight mock alongside vr::IVRSystem.
template<class SystemT>
inline BrokerSessionVerification VerifyHmdBrokerSessionNonceWithSystem(SystemT& system,
                                                                       std::string_view expectedNonceHex,
                                                                       uint32_t expectedServerPid = 0) noexcept {
    auto readString = [&system](uint32_t deviceIndex, uint32_t propKey, char* buffer, uint32_t bufferLen,
                                int32_t* outError) noexcept -> uint32_t {
        vr::ETrackedPropertyError err = vr::TrackedProp_Success;
        const uint32_t written = system.GetStringTrackedDeviceProperty(
            deviceIndex, static_cast<vr::ETrackedDeviceProperty>(propKey), buffer, bufferLen, &err);
        if (outError) {
            *outError = static_cast<int32_t>(err);
        }
        return written;
    };

    auto readInt32 = [&system](uint32_t deviceIndex, uint32_t propKey, int32_t* outError) noexcept -> int32_t {
        vr::ETrackedPropertyError err = vr::TrackedProp_Success;
        const int32_t value = system.GetInt32TrackedDeviceProperty(
            deviceIndex, static_cast<vr::ETrackedDeviceProperty>(propKey), &err);
        if (outError) {
            *outError = static_cast<int32_t>(err);
        }
        return value;
    };

    return ugevr::test_hmd::VerifyHmdBrokerSessionWithReaders(expectedNonceHex, expectedServerPid,
                                                              readString, readInt32);
}

inline BrokerSessionVerification VerifyHmdBrokerSessionNonce(vr::IVRSystem& system,
                                                             std::string_view expectedNonceHex,
                                                             uint32_t expectedServerPid = 0) noexcept {
    return VerifyHmdBrokerSessionNonceWithSystem(system, expectedNonceHex, expectedServerPid);
}

} // namespace ugevr::d3d12
