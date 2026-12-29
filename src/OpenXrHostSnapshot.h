#pragma once
#include "OpenXRD3D11Handoff.h"
namespace ugevr::openxr {
enum class Phase { Created, Waiting, Running, Failed, Stopping, Drained, CleanupFailed };
constexpr int absent = INT_MIN;

struct Snapshot {
    uint64_t generation = 0, finished = 0, abandoned = 0;
    Phase phase = Phase::Created;
    int tick = 0;
    XrSessionState state{};
    Restart restart{};
    Stage reason{};
    Outcome outcome{};
    DWORD loaderError = 0;
    int failure = absent, color = absent, space = absent, session = absent, instance = absent;
    const char* failedCall = nullptr;
};
static_assert(sizeof(Snapshot) == 80 && (sizeof(void*) == 8 || sizeof(void*) == 4));

}
