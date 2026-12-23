#pragma once
#include <stdint.h>

namespace ugevr::test_hmd {
struct DisplayProfile {
    uint32_t width, height, hz, ipdMm, cant;
    const char* model;
};

// Only the diagnostic display can opt into a faster clock. Named headsets own their timing.
constexpr DisplayProfile DiagnosticDisplay(bool highRefresh, bool canted) noexcept {
    return {1024, 1024, highRefresh ? 120u : 90u, 64, canted ? 5u : 0u, "DIAGNOSTIC SIMULATED HMD"};
}
}
