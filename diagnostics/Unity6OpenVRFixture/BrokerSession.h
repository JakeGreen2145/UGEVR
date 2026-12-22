#pragma once
#include "../../vendor/openvr.h"
#include <array>

namespace ugevr::d3d12 {

// Matches the unityvrtest driver broker property contract. The two clients
// use the same expected nonce and the supervisor's original broker PID.
struct BrokerSession {
    static constexpr auto nonceProperty = static_cast<vr::ETrackedDeviceProperty>(10401);
    static constexpr auto pidProperty = static_cast<vr::ETrackedDeviceProperty>(10402);
    std::array<char, 65> nonce{};

    bool Valid() const noexcept {
        if (nonce.back()) return false;
        bool nonzero = false;
        for (size_t i = 0; i < nonce.size() - 1; ++i) {
            const auto c = nonce[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            nonzero |= c != '0';
        }
        return nonzero;
    }

    template<class System>
    bool Matches(System& system, uint32_t expectedPid) const noexcept {
        if (!expectedPid || !Valid()) return false;
        std::array<char, 65> actual{};
        vr::ETrackedPropertyError nonceError = vr::TrackedProp_UnknownProperty;
        vr::ETrackedPropertyError pidError = vr::TrackedProp_UnknownProperty;
        constexpr auto hmd = vr::k_unTrackedDeviceIndex_Hmd;
        const auto length = system.GetStringTrackedDeviceProperty(hmd, nonceProperty,
            actual.data(), static_cast<uint32_t>(actual.size()), &nonceError);
        const auto pid = system.GetInt32TrackedDeviceProperty(hmd, pidProperty, &pidError);
        unsigned difference = 0;
        for (size_t i = 0; i < actual.size(); ++i)
            difference |= static_cast<unsigned char>(actual[i]) ^ static_cast<unsigned char>(nonce[i]);
        return length == actual.size() && nonceError == vr::TrackedProp_Success &&
            pidError == vr::TrackedProp_Success && static_cast<uint32_t>(pid) == expectedPid && difference == 0;
    }

    template<class System, class ClientCurrent>
    bool MatchesCurrent(System& system, uint32_t expectedPid, ClientCurrent current) const noexcept {
        return current() && Matches(system, expectedPid) && current();
    }
};

}
