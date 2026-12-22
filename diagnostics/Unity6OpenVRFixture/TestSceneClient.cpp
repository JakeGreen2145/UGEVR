#include <Windows.h>
#include <array>
#include <cstdio>

// Exercise the actual exports without loading the SteamVR client or a device.
int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 1;
    const auto fixture = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!fixture) return 2;
    const auto open = reinterpret_cast<void* (*)(const wchar_t*)>(GetProcAddress(fixture, "UgevrSceneOpen"));
    const auto authenticated = reinterpret_cast<void* (*)(const wchar_t*, const char*, uint32_t,
        uint32_t)>(GetProcAddress(fixture, "UgevrSceneOpenAuthenticated"));
    const auto current = reinterpret_cast<void* (*)()>(GetProcAddress(fixture, "UgevrSceneCurrent"));
    const auto pace = reinterpret_cast<int (*)()>(GetProcAddress(fixture, "UgevrScenePace"));
    const auto paceTimed = reinterpret_cast<int (*)(double*)>(GetProcAddress(fixture, "UgevrScenePaceTimed"));
    const auto presentation = reinterpret_cast<int (*)(void*)>(GetProcAddress(fixture, "UgevrScenePresentation"));
    const auto timed = reinterpret_cast<int (*)(void*, uint32_t)>(GetProcAddress(fixture, "UgevrScenePresentationTimed"));
    const auto close = reinterpret_cast<int (*)()>(GetProcAddress(fixture, "UgevrSceneClose"));
    const auto park = reinterpret_cast<bool (*)(const void*, void*)>(GetProcAddress(fixture, "UgevrD3D12ParkWarmup"));
    const auto queueCopy = reinterpret_cast<bool (*)(const void*, void*)>(GetProcAddress(fixture, "UgevrD3D12SceneQueueCopy"));
    if (!open || !authenticated || !current || !pace || !paceTimed || !presentation || !timed || !close || !park || !queueCopy) return 3;
    std::array<char, 65> nonce{};
    nonce.fill('a');
    nonce.back() = 0;
    constexpr wchar_t wrong[] = L"X:\\wrong\\openvr_api.dll";
    if (authenticated(wrong, nonce.data(), 64, 123) || authenticated(wrong, nullptr, 65, 123) ||
        authenticated(wrong, nonce.data(), 65, 0) || authenticated(wrong, nonce.data(), 65, 123)) return 6;
    const unsigned long long warmup[] = {1, 16, 1};
    const unsigned long long scored[] = {1, 65, 1};
    unsigned long long queueEvidence[5]{};
    if (queueCopy(nullptr, queueEvidence) || queueCopy(scored, nullptr) || queueCopy(scored, queueEvidence)) return 7;
    if (park(nullptr, nullptr) || park(warmup, reinterpret_cast<void*>(1))) return 5;
    if (open(nullptr) || open(L"X:\\wrong\\openvr_api.dll") || current() || pace() || close() ||
        GetModuleHandleW(L"openvr_api.dll") || GetModuleHandleW(L"vrclient_x64.dll")) return 4;
    double waitMs = 0;
    if (paceTimed(&waitMs) || waitMs != -1 || paceTimed(nullptr)) return 8;
    alignas(double) std::array<unsigned char, 48 + 16> receipt{};
    receipt.fill(0xA5);
    const auto unchanged = receipt;
    if (presentation(receipt.data()) || timed(receipt.data(), 48) ||
        timed(receipt.data(), 64) || timed(receipt.data(), 65) || timed(nullptr, 64) ||
        receipt != unchanged) return 9;
    FreeLibrary(fixture);
    std::puts("Scene exports refuse absent or wrong loader and stale warmup parking without native initialization.");
    return 0;
}
