#pragma once

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <thread>
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
#include "AllocationProbe.h"
#endif

namespace {

void Require(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "ABI contract failed: %s\n", message);
        std::exit(1);
    }
}

HMODULE LoadContractDll(const wchar_t* path) {
    const auto dll = LoadLibraryW(path);
    if (!dll) {
        std::fprintf(stderr, "Cannot load %ls (error %lu)\n", path, GetLastError());
        std::exit(1);
    }
    return dll;
}

template <typename Fn>
Fn Symbol(HMODULE dll, const char* name) {
    auto address = reinterpret_cast<void*>(GetProcAddress(dll, name));
    Require(address != nullptr, name);
    return reinterpret_cast<Fn>(address);
}

// The same header-derived function table drives the shipped DLL surface
// and the statically linked allocation probe.
struct AbiExports {
#define IL2CPP_ENTRY(name, symbol) decltype(&symbol) name;
#include <Il2CppExports.inc>
#undef IL2CPP_ENTRY

    explicit AbiExports(HMODULE dll) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        (void)dll;
#define IL2CPP_ENTRY(name, symbol) name = &symbol;
#else
#define IL2CPP_ENTRY(name, symbol) name = Symbol<decltype(name)>(dll, #symbol);
#endif
#include <Il2CppExports.inc>
#undef IL2CPP_ENTRY
    }
};

// Mock hooks are synchronous C callbacks with no user-data parameter.
// Scope the callback to the triggering operation on this thread.
template <typename Diagnostics, typename SetHook, typename Trigger, typename Nested>
void CheckReentry(const AbiExports& abi, int32_t busy, SetHook setHook, Trigger trigger, Nested nested) {
    bool fired = false;
    auto check = [&] {
        fired = true;
        Diagnostics diag;
        std::memset(&diag, 0xCC, sizeof(diag));
        diag.structSize = sizeof(diag);
        diag.abiVersion = abi.GetAbiVersion();
        Require(abi.ReadDiagnostics(&diag) == busy && !diag.initialized && !diag.ownerThreadId,
                "reentrant diagnostics must refuse and clear the payload");
        Require(abi.Shutdown() == busy, "reentrant shutdown");
        nested();
    };
    static thread_local decltype(check)* current = nullptr;
    current = &check;
    setHook([] { (*current)(); });
    const auto status = trigger();
    setHook(nullptr);
    current = nullptr;
    Require(status == 0 && fired, "reentry trigger did not complete");
}

template <typename Diagnostics, typename Operations>
Diagnostics CheckWorker(const AbiExports& abi, int32_t wrongThread, Operations operations) {
    const auto owner = GetCurrentThreadId();
    Diagnostics diag{sizeof(Diagnostics), abi.GetAbiVersion()};
    std::thread worker([&] {
        operations();
        Require(abi.Shutdown() == wrongThread, "worker shutdown");
        Require(abi.ReadDiagnostics(&diag) == 0 && diag.initialized == 1 && diag.ownerThreadId == owner,
                "worker diagnostics must identify the original owner");
    });
    worker.join();
    return diag;
}

template <typename Frame>
void CheckSteadyState(Frame frame) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    // Prove the hook is active before trusting a zero count.
    g_allocCount = 0;
    g_countAllocs = true;
    ::operator delete(::operator new(1));
    g_countAllocs = false;
    Require(g_allocCount != 0, "operator new probe is inactive");
    g_allocCount = 0;
    g_countAllocs = true;
#endif
    for (int i = 0; i < 1000; ++i) frame(i);
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    g_countAllocs = false;
    Require(g_allocCount == 0, "steady-state ABI calls allocated");
#endif
}

struct HeaderContract {
    uint32_t version;
    int32_t invalidArgument, versionMismatch, sizeMismatch;
};

template <typename Init, typename Diagnostics>
void CheckHeaders(const AbiExports& abi, HMODULE mock, HeaderContract expected) {
    Require(abi.GetAbiVersion() == expected.version, "ABI version");
    Require(abi.Initialize(nullptr) == expected.invalidArgument, "null init");
    Init init{sizeof(Init), expected.version};
    Require(abi.Initialize(&init) == expected.invalidArgument, "null GameAssembly");
    init.gameAssemblyModule = mock;
    ++init.abiVersion;
    Require(abi.Initialize(&init) == expected.versionMismatch, "init version");
    --init.structSize;
    Require(abi.Initialize(&init) == expected.versionMismatch, "version takes precedence over size");
    init.abiVersion = expected.version;
    Require(abi.Initialize(&init) == expected.sizeMismatch, "init size");

    Require(abi.ReadDiagnostics(nullptr) == expected.invalidArgument, "null diagnostics");
    Diagnostics diag;
    std::memset(&diag, 0xAA, sizeof(diag));
    diag.structSize = sizeof(diag) - 1;
    diag.abiVersion = expected.version + 1;
    Require(abi.ReadDiagnostics(&diag) == expected.versionMismatch, "diagnostics version");
    diag.abiVersion = expected.version;
    Require(abi.ReadDiagnostics(&diag) == expected.sizeMismatch, "diagnostics size");
    Require(diag.ownerThreadId == 0xAAAAAAAAu, "invalid diagnostics header must leave the payload intact");
    diag.structSize = sizeof(diag);
    Require(abi.ReadDiagnostics(&diag) == 0 && !diag.initialized && !diag.ownerThreadId,
            "rejected init must leave an empty diagnostic snapshot");
}

using Suite = int (*)(const AbiExports&, HMODULE, bool);
using UnloadTest = void (*)(const AbiExports&, HMODULE, HMODULE);

// Each suite receives the actual output paths from the module build. Keep
// the mock loaded while exercising unload with outstanding Unity resources.
template <typename Init, typename Diagnostics>
int RunAbiContract(int argc, wchar_t** argv, HeaderContract expected, Suite run, UnloadTest unload = nullptr) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    (void)unload;
    constexpr int firstMock = 1;
    HMODULE runtime = nullptr;
#else
    constexpr int firstMock = 2;
#endif
    Require(argc == firstMock + 2, "expected runtime (DLL mode only), direct mock and injected mock");
#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    HMODULE runtime = LoadContractDll(argv[1]);
#endif
    const AbiExports abi(runtime);
    for (int mode = 0; mode < 2; ++mode) {
        const auto mock = LoadContractDll(argv[firstMock + mode]);
        CheckHeaders<Init, Diagnostics>(abi, mock, expected);
        if (int result = run(abi, mock, mode == 1)) {
            std::fprintf(stderr, "%ls contract failed at check %d\n", argv[firstMock + mode], result);
            return result;
        }
        Diagnostics diag{sizeof(Diagnostics), expected.version};
        Require(abi.ReadDiagnostics(&diag) == 0 && !diag.initialized && !diag.ownerThreadId,
                "suite left its owner active");
        Require(abi.Shutdown() == 0, "shutdown must be idempotent");
        Require(FreeLibrary(mock) != 0, "mock unload");
    }
#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    Require(FreeLibrary(runtime) != 0, "runtime unload");
    if (unload) {
        const auto mock = LoadContractDll(argv[firstMock]);
        const auto dll = LoadContractDll(argv[1]);
        unload(AbiExports(dll), mock, dll);
        Require(FreeLibrary(mock) != 0, "mock unload after custody test");
    }
#endif
    std::printf("%ls passed (direct + injected, 1000 frames each)\n", argv[0]);
    return 0;
}

inline void UnloadOffThread(HMODULE dll) {
    std::thread worker([dll] { Require(FreeLibrary(dll) != 0, "off-thread unload"); });
    worker.join();
}

} // namespace
