// Game-local Windows version facade. All Unity and OpenVR work is deferred
// until the selected player's own window thread is pumping messages.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <atomic>
#include <cwchar>

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "comctl32.lib")
#define VERSION_API(name, ordinal) __pragma(comment(linker, "/export:" #name "=KERNELBASE." #name ",@" #ordinal))
VERSION_API(GetFileVersionInfoA, 1)
VERSION_API(GetFileVersionInfoByHandle, 2)
VERSION_API(GetFileVersionInfoExA, 3)
VERSION_API(GetFileVersionInfoExW, 4)
VERSION_API(GetFileVersionInfoSizeA, 5)
VERSION_API(GetFileVersionInfoSizeExA, 6)
VERSION_API(GetFileVersionInfoSizeExW, 7)
VERSION_API(GetFileVersionInfoSizeW, 8)
VERSION_API(GetFileVersionInfoW, 9)
VERSION_API(VerFindFileA, 10)
VERSION_API(VerFindFileW, 11)
VERSION_API(VerLanguageNameA, 14)
VERSION_API(VerLanguageNameW, 15)
VERSION_API(VerQueryValueA, 16)
VERSION_API(VerQueryValueW, 17)

// VerInstallFile is implemented in version.dll itself.
static HMODULE SystemVersion() {
    wchar_t path[MAX_PATH]{};
    const auto n = GetSystemDirectoryW(path, MAX_PATH);
    if (!n || n >= MAX_PATH || wcscat_s(path, L"\\version.dll")) return nullptr;
    return LoadLibraryW(path);
}
#ifdef _M_IX86
#define INSTALL_SYMBOL(suffix) "=_Install" #suffix "@32"
#else
#define INSTALL_SYMBOL(suffix) "=Install" #suffix
#endif
#define INSTALL_API(suffix, type, ordinal) \
    __pragma(comment(linker, "/export:VerInstallFile" #suffix INSTALL_SYMBOL(suffix) ",@" #ordinal)) \
    extern "C" DWORD WINAPI Install##suffix(DWORD flags, const type* a, const type* b, const type* c, \
        const type* d, const type* e, type* temp, UINT* size) { \
        static const auto module = SystemVersion(); \
        static const auto call = reinterpret_cast<decltype(&Install##suffix)>( \
            module ? GetProcAddress(module, "VerInstallFile" #suffix) : nullptr); \
        return call ? call(flags, a, b, c, d, e, temp, size) : VIF_CANNOTREADSRC; \
    }
INSTALL_API(A, char, 12)
INSTALL_API(W, wchar_t, 13)

extern "C" __declspec(dllexport) DWORD __cdecl UgevrIl2CppProxy() { return 1; }

namespace {
using Tick = void (__cdecl*)(bool);
Tick tick;
HWND player;
UINT_PTR timer;
std::atomic<HHOOK> startup;
bool dispatching;

void CALLBACK OnTimer(HWND, UINT, UINT_PTR id, DWORD) {
    if (timer != id || dispatching) return;
    dispatching = true;
    tick(false);
    dispatching = false;
}

LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR) {
    if (message == WM_CLOSE || message == WM_DESTROY) {
        RemoveWindowSubclass(window, WindowProc, id);
        if (timer) KillTimer(nullptr, timer);
        timer = 0;
        if (!dispatching) tick(true);
    }
    return DefSubclassProc(window, message, w, l);
}

LRESULT CALLBACK StartOnPlayerThread(int code, WPARAM w, LPARAM l) {
    if (code == HC_ACTION && (w & PM_REMOVE)) {
        if (auto hook = startup.exchange(nullptr)) {
            UnhookWindowsHookEx(hook);
            if (SetWindowSubclass(player, WindowProc, 1, 0))
                timer = SetTimer(nullptr, 0, USER_TIMER_MINIMUM, OnTimer);
        }
    }
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL CALLBACK FindPlayer(HWND window, LPARAM) {
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    wchar_t name[64]{};
    if (pid != GetCurrentProcessId() || !IsWindowVisible(window) ||
        !GetClassNameW(window, name, 64) || wcscmp(name, L"UnityWndClass")) return TRUE;
    player = window;
    return FALSE;
}

DWORD WINAPI Start(void* self) {
    wchar_t path[32768]{};
    const DWORD n = GetModuleFileNameW(static_cast<HMODULE>(self), path, 32768);
    if (!n || n >= 32768) return 0;
    auto* file = wcsrchr(path, L'\\');
    if (!file || wcscpy_s(file + 1, 32768 - (file + 1 - path), L"UGEVR\\UgevrIl2CppPlayer.dll")) return 0;
    for (int retry = 0; retry < 1200; ++retry) {
        if (GetModuleHandleW(L"GameAssembly.dll") && GetModuleHandleW(L"UnityPlayer.dll")) {
            EnumWindows(FindPlayer, 0);
            if (player) break;
        }
        Sleep(100);
    }
    DWORD pid = 0;
    const DWORD thread = GetWindowThreadProcessId(player, &pid);
    if (!thread || pid != GetCurrentProcessId()) return 0;
    auto module = LoadLibraryExW(path, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return 0;
    tick = reinterpret_cast<Tick>(GetProcAddress(module, "UgevrIl2CppTick"));
    if (tick) {
        startup.store(SetWindowsHookExW(WH_GETMESSAGE, StartOnPlayerThread, nullptr, thread));
        // A thread-specific hook is removed when the installing thread exits.
        // Keep it alive just through the handoff, never through the session.
        for (int attempt = 0; attempt < 300 && startup.load(); ++attempt) {
            PostMessageW(player, WM_NULL, 0, 0);
            Sleep(100);
        }
        if (auto hook = startup.exchange(nullptr)) UnhookWindowsHookEx(hook);
    }
    return 0;
}
} // namespace

BOOL WINAPI DllMain(HINSTANCE self, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        wchar_t enabled[2]{};
        wchar_t standalone[2]{};
        const bool stereo = GetEnvironmentVariableW(L"UGEVR_IL2CPP_STEREO", enabled, 2) == 1 && enabled[0] == L'1';
        const bool hasSession = GetEnvironmentVariableW(L"UGEVR_SESSION_DIRECTORY", nullptr, 0) > 0 &&
            (GetEnvironmentVariableW(L"UGEVR_SESSION_ID", nullptr, 0) == 37 ||
             GetEnvironmentVariableW(L"UGEVR_FRAME_OPENXR_ID", nullptr, 0) == 37);
        const bool frameStandalone = GetEnvironmentVariableW(L"UGEVR_FRAME_STANDALONE", standalone, 2) == 1 &&
            standalone[0] == L'1';
        if (stereo && (hasSession || frameStandalone)) {
            HMODULE pinned = nullptr;
            if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                    reinterpret_cast<LPCWSTR>(self), &pinned)) {
                if (auto worker = CreateThread(nullptr, 0, Start, pinned, 0, nullptr)) CloseHandle(worker);
            }
        }
    }
    return TRUE;
}
