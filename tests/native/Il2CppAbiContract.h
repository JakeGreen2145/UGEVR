#pragma once

#include <atomic>
#include <cstdlib>
#include <new>
#include <Windows.h>

// A single contract translation unit exercises the same entry points in
// dynamic and static builds. The module header provides each function type.
namespace {

struct AbiExports {
#define IL2CPP_ENTRY(name, symbol) decltype(&symbol) name = nullptr;
#include <Il2CppExports.inc>
#undef IL2CPP_ENTRY
};

bool LoadAbiExports(HMODULE dll, AbiExports& out) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    (void)dll;
#define IL2CPP_ENTRY(name, symbol) out.name = &symbol;
#else
#define IL2CPP_ENTRY(name, symbol) \
    out.name = reinterpret_cast<decltype(out.name)>(reinterpret_cast<void*>(GetProcAddress(dll, #symbol))); \
    if (!out.name) return false;
#endif
#include <Il2CppExports.inc>
#undef IL2CPP_ENTRY
    return true;
}

} // namespace

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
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
#endif
