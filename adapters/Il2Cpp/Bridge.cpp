#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cmath>
#include <cstdint>
#include <mutex>

#ifndef _M_X64
#error Requires Windows x64
#endif

namespace {
struct Snapshot {
    int32_t sequence, generation, camera, scene, destroyed;
    float x, y, z, qx, qy, qz, qw;
};
static_assert(sizeof(Snapshot) == 48);
std::mutex gate;
DWORD owner;
Snapshot last{};
bool drained;

bool valid(const Snapshot& s) {
    if (s.destroyed < 0 || s.destroyed > 1 || s.generation < last.generation) return false;
    if (!s.camera)
        return !s.scene && !s.x && !s.y && !s.z && !s.qx && !s.qy && !s.qz && !s.qw;
    const float norm = s.qx*s.qx + s.qy*s.qy + s.qz*s.qz + s.qw*s.qw;
    return s.generation > 0 && std::isfinite(s.x) && std::isfinite(s.y) &&
        std::isfinite(s.z) && std::abs(norm - 1.f) < .001f;
}
}

// One startup lifetime per player. Every operation copies under the same
// lock. No managed pointers, Unity objects or asynchronous work escape.
extern "C" __declspec(dllexport) int __cdecl UgevrCameraV1(int op, int size, Snapshot* value) {
    if (!value || size != sizeof(Snapshot)) return 1;
    std::lock_guard<std::mutex> lock(gate);
    if (drained) return 2;
    if (op == 0) {
        if (owner) return 3;
        owner = GetCurrentThreadId();
        return 0;
    }
    if (!owner) return 4;
    if (op == 2) {
        *value = last;
        return 0;
    }
    if (owner != GetCurrentThreadId()) return 5;
    if (op == 3) {
        last = {};
        drained = true;
        return 0;
    }
    if (op != 1 || last.sequence == INT32_MAX || value->sequence != last.sequence + 1 ||
        !valid(*value)) return 6;
    last = *value;
    return 0;
}
