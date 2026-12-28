#pragma once

#include <atomic>
#include <cstdint>

// Each mock DLL owns a bounded table. Zero is the invalid handle.
// A fixture reset must not hide outstanding references unless requested.
namespace {
#ifndef MOCK_HANDLE_CAPACITY
#define MOCK_HANDLE_CAPACITY 127u
#endif
void* g_gcHandles[MOCK_HANDLE_CAPACITY + 1]{};
uint32_t g_nextGcSlot = 1u;
std::atomic<uint32_t> g_activeGcHandles{0};
std::atomic<uint32_t> g_gcHandleFreeCalls{0};
}

MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0;
    for (uint32_t i = 0; i < MOCK_HANDLE_CAPACITY; ++i) {
        const uint32_t slot = (g_nextGcSlot - 1 + i) % MOCK_HANDLE_CAPACITY + 1;
        if (g_gcHandles[slot]) continue;
        g_gcHandles[slot] = obj;
#ifndef MOCK_REUSE_FIRST_HANDLE
        g_nextGcSlot = slot % MOCK_HANDLE_CAPACITY + 1;
#endif
        g_activeGcHandles.fetch_add(1, std::memory_order_relaxed);
        return slot;
    }
    return 0;
}

MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t handle) {
    return handle <= MOCK_HANDLE_CAPACITY ? g_gcHandles[handle] : nullptr;
}

MOCK_EXPORT void il2cpp_gchandle_free(uint32_t handle) {
    g_gcHandleFreeCalls.fetch_add(1, std::memory_order_relaxed);
    if (!il2cpp_gchandle_get_target(handle)) return;
    g_gcHandles[handle] = nullptr;
    g_activeGcHandles.fetch_sub(1, std::memory_order_relaxed);
}

MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockGcHandleFreeCalls() { return g_gcHandleFreeCalls.load(std::memory_order_relaxed); }
