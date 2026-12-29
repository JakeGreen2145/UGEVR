// A synthetic Unity player. No actual graphics device, game or OpenVR session.
#ifdef TEST_GAME_ASSEMBLY
#define il2cpp_resolve_icall ResolveStereo
#include "MockIl2CppStereoDll.cpp"
#undef il2cpp_resolve_icall

MOCK_EXPORT void* il2cpp_runtime_invoke(const void*, void*, void**, void**) { return nullptr; }
static bool active;
static bool XrActive() { return active; }
static int Graphics() { return 2; }
static void Issue(void*, int) { std::abort(); } // No camera, so never submit.
MOCK_EXPORT void MockActive() { active = true; }
MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!strcmp(name, "UnityEngine.XR.XRSettings::get_isDeviceActive")) return reinterpret_cast<void*>(&XrActive);
    if (!strcmp(name, "UnityEngine.SystemInfo::GetGraphicsDeviceType")) return reinterpret_cast<void*>(&Graphics);
    if (!strcmp(name, "UnityEngine.GL::GLIssuePluginEvent")) return reinterpret_cast<void*>(&Issue);
    return ResolveStereo(name);
}
#else
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
#include <cassert>
#include <fstream>
#include <filesystem>
#include <string>
#include "MockIl2CppStereoFlags.h"
#include "../../src/Il2CppPlayerView.h"
#pragma comment(lib, "user32.lib")

bool PumpUntil(const char* expected) {
    wchar_t directory[4096]{};
    assert(GetEnvironmentVariableW(L"UGEVR_SESSION_DIRECTORY", directory, 4096));
    const auto path = std::filesystem::path(directory) / L"injector-status.yaml";
    const auto deadline = GetTickCount64() + 5000;
    while (GetTickCount64() < deadline) {
        MSG message{};
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&message);
        std::ifstream status(path);
        std::string line;
        while (std::getline(status, line))
            if (line == expected) return true;
        Sleep(5);
    }
    fprintf(stderr, "Missing %s, player loaded %d, stereo loaded %d\n", expected,
        GetModuleHandleW(L"UgevrIl2CppPlayer.dll") != nullptr, GetModuleHandleW(L"UgevrIl2CppStereoRuntime.dll") != nullptr);
    return false;
}

int main() {
    using namespace ugevr::il2cpp::view;
    const Il2CppMat4 camera{{1,0,0,0, 0,1,0,0, 0,0,-1,0, -1,-2,3,1}};
    const auto level = LevelCamera(camera);
    for (size_t i = 0; i < 16; ++i) assert(level.m[i] == camera.m[i]);
    const auto p = Projection(-1, 1, -1, 1, 1, 3);
    assert(p.m[0] == 1 && p.m[5] == 1 && p.m[10] == -2 && p.m[11] == -1 && p.m[14] == -3);
    const vr::HmdMatrix34_t offset{{{1,0,0,.03f},{0,1,0,0},{0,0,1,0}}};
    const auto eye = Product(InverseRigid(Pose(offset, 2)), camera);
    assert(std::abs(eye.m[12] + 1.06f) < 1e-5f);

#ifdef TEST_STAGED_PLUGIN
    {
#ifdef _M_IX86
        constexpr auto plugin = L".\\Player_Data\\Plugins\\x86\\UgevrUnityD3D12.dll";
#else
        constexpr auto plugin = L".\\Player_Data\\Plugins\\x86_64\\UgevrUnityD3D12.dll";
#endif
        auto graphics = LoadLibraryW(plugin);
        assert(graphics && GetProcAddress(graphics, "UnityPluginLoad") && GetProcAddress(graphics, "XRSDKPreInit"));
        assert(FreeLibrary(graphics));
    }
#endif
    auto game = LoadLibraryW(L".\\GameAssembly.dll");
    assert(game && LoadLibraryW(L".\\UnityPlayer.dll"));
    reinterpret_cast<void (*)(uint32_t)>(GetProcAddress(game, "MockResetAll"))(stereo_mock::kNoPrimaryCamera);
    auto proxy = LoadLibraryW(L".\\version.dll");
    assert(proxy && GetProcAddress(proxy, "UgevrIl2CppProxy"));
    auto size = reinterpret_cast<decltype(&GetFileVersionInfoSizeW)>(GetProcAddress(proxy, "GetFileVersionInfoSizeW"));
    assert(size && size(L"kernel32.dll", nullptr));
    WNDCLASSW wc{};
    wc.lpfnWndProc = DefWindowProcW;
    wc.lpszClassName = L"UnityWndClass";
    wc.hInstance = GetModuleHandleW(nullptr);
    assert(RegisterClassW(&wc));
    auto window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, wc.lpszClassName, L"",
        WS_POPUP | WS_VISIBLE, -32000, -32000, 1, 1, nullptr, nullptr, wc.hInstance, nullptr);
    assert(window);
    if (!PumpUntil("engine_ready: true")) return 14;
    reinterpret_cast<void (*)()>(GetProcAddress(game, "MockActive"))();
    assert(PumpUntil("initialization_error: \"Unity XR became active\""));
    Sleep(500); // Let the controller sample the refusal before process exit.
    DestroyWindow(window);
    puts("Native proxy, main-thread initialization, camera wait and active XR refusal passed.");
}
#endif
