#pragma once
#include "../../src/OpenVRBrokerSessionNonce.h"
#include <array>

namespace ugevr::d3d12 {

// Matches the unityvrtest driver broker property contract. The two clients
// use the same expected nonce and the supervisor's original broker PID.
struct BrokerSession {
    std::array<char, kBrokerSessionNonceHexLength + 1> nonce{};

    bool Valid() const noexcept {
        BrokerSessionNonce parsed{};
        const auto valid = ugevr::test_hmd::ParseBrokerSessionNonce(Hex(), parsed) &&
            nonce == parsed.text && Hex().find_first_not_of('0') != std::string_view::npos;
        ugevr::test_hmd::ScrubNonce(parsed);
        return valid;
    }

    template<class System>
    bool Matches(System& system, uint32_t expectedPid) const noexcept {
        return expectedPid && Valid() && VerifyHmdBrokerSessionNonceWithSystem(system, Hex(), expectedPid).ok();
    }

    template<class System, class ClientCurrent>
    bool MatchesCurrent(System& system, uint32_t expectedPid, ClientCurrent current) const noexcept {
        return current() && Matches(system, expectedPid) && current();
    }

private:
    std::string_view Hex() const noexcept { return {nonce.data(), nonce.size() - 1}; }
};

}
