#include "BackgroundObserverHost.h"
#include <cstdio>

int wmain() {
    using namespace ugevr::d3d12;
    FILETIME created{}, ended{}, kernel{}, user{};
    wchar_t image[32768]{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &ended, &kernel, &user) ||
        !GetModuleFileNameW(nullptr, image, static_cast<DWORD>(std::size(image)))) return 1;
    const uint64_t ticks = (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime;
    const OpenVRSceneIdentity self{GetCurrentProcessId(), ticks};
    const HANDLE original = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, self.pid);
    if (!original) return 2;
    BackgroundScenePin scene;
    const bool pinned = !scene.Bind(original, {self.pid, ticks + 1}, image) &&
        !scene.Bind(original, self, L"X:\\other.exe") && scene.Bind(original, self, image) &&
        !scene.Bind(original, self, image);
    CloseHandle(original);
    if (!pinned || !scene.Current()) return 2;
    OpenVRBackgroundHost host;
    ArmStatus status = ArmStatus::Held;
    ObserverReceipt receipt{};
    OpenVRSubmitDigest digest{};
    if (host.Connect(L"X:\\openvr_api.dll", GetCurrentProcess(), image, self, self, {}, {}) ||
        host.Compositor() || host.ArmObserver({2, 17, 1}, status) || status != ArmStatus::Refused ||
        host.Score(digest) != ObserverResult::Refused || host.Poll(receipt) != ObserverResult::Refused ||
        !host.CloseObserver() || host.Shutdown() || GetModuleHandleW(L"openvr_api.dll")) return 3;
    std::puts("Background host process pin, same-process rejection, absent authority and false-start refusal passed.");
}
