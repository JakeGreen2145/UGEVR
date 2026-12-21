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
    if (!open || !current || !pace || !close) return 3;
    if (open(nullptr) || open(L"X:\\wrong\\openvr_api.dll") || current() || pace() || close() ||
        GetModuleHandleW(L"openvr_api.dll") || GetModuleHandleW(L"vrclient_x64.dll")) return 4;
    FreeLibrary(fixture);
    std::puts("Scene exports refuse absent or wrong loader without native OpenVR initialization.");
    return 0;
}
