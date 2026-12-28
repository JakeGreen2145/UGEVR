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

namespace {

inline void Require(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "IL2CPP contract failed: %s\n", message);
        std::exit(1);
    }
}

inline HMODULE LoadContractDll(const wchar_t* path) {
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

// Keep the mock loaded until all bridge objects and their GC handles have
// been destroyed, including when a suite returns early.
inline int RunBridgeContract(int argc, wchar_t** argv, int (*run)(HMODULE, bool),
                             int (*preflight)() = nullptr, int (*stripped)(HMODULE) = nullptr) {
    Require(argc == (stripped ? 4 : 3), "expected direct and injected mocks, plus stripped if applicable");
    if (preflight) {
        if (int rc = preflight()) {
            std::fprintf(stderr, "Uninitialized bridge failed at check %d\n", rc);
            return rc;
        }
    }
    for (int i = 1; i < argc; ++i) {
        const auto mock = LoadContractDll(argv[i]);
        const int rc = i == 3 ? stripped(mock) : run(mock, i == 2);
        Require(FreeLibrary(mock) != 0, "mock unload");
        if (rc) {
            std::fprintf(stderr, "%ls failed at check %d\n", argv[i], rc);
            return rc;
        }
    }
    std::printf("%ls passed (direct + injected%s)\n", argv[0], stripped ? " + stripped" : "");
    return 0;
}

} // namespace
