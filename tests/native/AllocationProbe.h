#pragma once

// Include in one translation unit per test executable. Static ABI probes
// link the bridge into that executable so the same hooks observe its calls.
#include "Il2CppContract.h"
#include <atomic>
#include <cstdlib>
#include <new>

namespace {
std::atomic<bool> g_countAllocs{false};
std::atomic<size_t> g_allocCount{0u};
} // namespace

void* operator new(std::size_t size) {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size == 0 ? 1u : size);
    if (!p) throw std::bad_alloc();
    return p;
}
void* operator new(std::size_t size, const std::nothrow_t&) noexcept {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    return std::malloc(size == 0 ? 1u : size);
}
void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }
void operator delete(void* p, const std::nothrow_t&) noexcept { std::free(p); }

// Prove the hook is active before trusting a zero count. Use an explicit
// operator call so the compiler cannot elide a new/delete expression.
inline void CheckAllocationProbe() {
    g_allocCount = 0;
    g_countAllocs = true;
    ::operator delete(::operator new(1));
    g_countAllocs = false;
    Require(g_allocCount != 0, "operator new probe is inactive");
}
