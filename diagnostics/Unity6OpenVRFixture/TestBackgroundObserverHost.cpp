#include "BackgroundObserverHost.h"
#include <cstdio>
#include <cwchar>
#include <string>

int wmain(int argc, wchar_t** argv) {
    if (argc == 2 && std::wcscmp(argv[1], L"--inert-scene") == 0) {
        Sleep(1300);
        return 0;
    }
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
    auto host = OpenVRBackgroundHost::Create();
    if (!host) return 3;
    using Result = OpenVRBackgroundHost::ConnectResult;
    ArmStatus status = ArmStatus::Held;
    ObserverReceipt receipt{};
    OpenVRSubmitDigest digest{};
    if (host->Connect(L"X:\\openvr_api.dll", GetCurrentProcess(), image, self, self, {}, {}, {}) != Result::Refused ||
        host->ArmObserver({2, 17, 1}, status) || status != ArmStatus::Refused ||
        host->Score(digest) != ObserverResult::Refused || host->Poll(receipt) != ObserverResult::Refused ||
        !host->CloseObserver() || host->Shutdown() || GetModuleHandleW(L"openvr_api.dll")) return 4;

    // Both retained Init and retained observer tickets keep the callback address
    // and owning proof alive if a wrapper is abandoned.
    unsigned destructions = 0;
    struct Proof { unsigned* count; ~Proof() { ++*count; } };
    auto* context = new Proof{&destructions};
    auto destroy = [&context] { delete context; context = nullptr; };
    if (ReclaimBackgroundContext(true, 0, destroy) || ReclaimBackgroundContext(false, 17, destroy) ||
        destructions || !context || context->count != &destructions ||
        !ReclaimBackgroundContext(false, 0, destroy) || destructions != 1 || context) return 5;

    // Natural scene exit closes the normal retirement window. This child does
    // no loader, editor, game or graphics work, and is never terminated by us.
    std::wstring command = L"\"" + std::wstring(image) + L"\" --inert-scene";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(image, command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                        nullptr, nullptr, &startup, &child)) return 6;
    CloseHandle(child.hThread);
    bool before = false, missingAuthority = false;
    BackgroundScenePin childPin;
    if (GetProcessTimes(child.hProcess, &created, &ended, &kernel, &user)) {
        const OpenVRSceneIdentity childId{child.dwProcessId,
            (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime};
        before = childPin.Bind(child.hProcess, childId, image) && childPin.Current();
        auto absent = OpenVRBackgroundHost::Create();
        auto proofRoot = std::make_shared<int>(0);
        BackgroundPeerAuthority missing{};
        missing.context = proofRoot.get();
        missingAuthority = absent && absent->Connect(L"X:\\openvr_api.dll", child.hProcess, image,
            self, childId, {}, missing, proofRoot) == Result::Refused;
    }
    const auto waited = WaitForSingleObject(child.hProcess, 6000);
    DWORD childResult{};
    const bool exited = waited == WAIT_OBJECT_0 && GetExitCodeProcess(child.hProcess, &childResult) && childResult == 0;
    CloseHandle(child.hProcess);
    if (!before || !missingAuthority || !exited || childPin.Current() || GetModuleHandleW(L"openvr_api.dll")) return 7;
    if (!CanShutdownKnownBackground(true, true, 0, false, before, 4, 4) ||
        CanShutdownKnownBackground(true, true, 0, false, childPin.Current(), 4, 4) ||
        CanShutdownKnownBackground(true, false, 0, false, before, 4, 4) ||
        CanShutdownKnownBackground(true, true, 9, false, before, 4, 4) ||
        CanShutdownKnownBackground(true, true, 0, false, before, 4, 5)) return 8;
    std::puts("Background host held context, distinct-scene absent authority and exact shutdown window passed.");
}
