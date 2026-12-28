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
#include "AllocationProbe.h"
#endif
