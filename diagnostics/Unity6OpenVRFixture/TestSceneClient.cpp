#include <Windows.h>
#include <cstdio>

// Exercise the actual exports without loading the SteamVR client or a device.
int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 1;
    const auto fixture = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!fixture) return 2;
    const auto open = reinterpret_cast<void* (*)(const wchar_t*)>(GetProcAddress(fixture, "UgevrSceneOpen"));
    const auto current = reinterpret_cast<void* (*)()>(GetProcAddress(fixture, "UgevrSceneCurrent"));
    const auto pace = reinterpret_cast<int (*)()>(GetProcAddress(fixture, "UgevrScenePace"));
    const auto close = reinterpret_cast<int (*)()>(GetProcAddress(fixture, "UgevrSceneClose"));
    const auto park = reinterpret_cast<bool (*)(const void*, void*)>(GetProcAddress(fixture, "UgevrD3D12ParkWarmup"));
    if (!open || !current || !pace || !close || !park) return 3;
    const unsigned long long warmup[] = {1, 16, 1};
    if (park(nullptr, nullptr) || park(warmup, reinterpret_cast<void*>(1))) return 5;
    if (open(nullptr) || open(L"X:\\wrong\\openvr_api.dll") || current() || pace() || close() ||
        GetModuleHandleW(L"openvr_api.dll") || GetModuleHandleW(L"vrclient_x64.dll")) return 4;
    FreeLibrary(fixture);
    std::puts("Scene exports refuse absent or wrong loader and stale warmup parking without native initialization.");
    return 0;
}
