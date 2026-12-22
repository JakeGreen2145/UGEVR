#include "IndependentObserverAbi.h"
#include <cstdio>
#include <cstring>

static_assert(sizeof(OpenVRSceneIdentity) == 16 && sizeof(OpenVRFrame) == 24);
static_assert(sizeof(ObserverReceipt) == 248 && offsetof(ObserverReceipt, submitSha256) == 120 &&
              offsetof(ObserverReceipt, eyeSha256) == 184);

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 1;
    const auto module = LoadLibraryExW(argv[1], nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return 2;
    const auto arm = reinterpret_cast<decltype(&UgevrObserverArm)>(GetProcAddress(module, "UgevrObserverArm"));
    const auto score = reinterpret_cast<decltype(&UgevrObserverScore)>(GetProcAddress(module, "UgevrObserverScore"));
    const auto poll = reinterpret_cast<decltype(&UgevrObserverPoll)>(GetProcAddress(module, "UgevrObserverPoll"));
    const auto reconcile = reinterpret_cast<decltype(&UgevrObserverReconcile)>(GetProcAddress(module, "UgevrObserverReconcile"));
    const auto close = reinterpret_cast<decltype(&UgevrObserverClose)>(GetProcAddress(module, "UgevrObserverClose"));
    if (!arm || !score || !poll || !reconcile || !close) return 3;

    FILETIME creation{}, exit{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user)) return 4;
    const OpenVRSceneIdentity self{GetCurrentProcessId(),
        (uint64_t{creation.dwHighDateTime} << 32) | creation.dwLowDateTime};
    const OpenVRFrame frame{2, 17, 1};
    const LUID luid{1, 0};
    const OpenVRObserverAuthority absent{};
    ArmStatus status = ArmStatus::Armed;
    if (arm(nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, &status, true) ||
        status != ArmStatus::Refused) return 5;
    status = ArmStatus::Held;
    auto token = arm(&self, &self, &frame, &luid, nullptr, &absent, &status, true);
    if (token || status != ArmStatus::Refused || close(&token) || close(&token)) return 6;

    ObserverReceipt receipt{};
    receipt.scenePid = 0x12345678;
    const auto before = receipt;
    constexpr uint8_t digest[32]{1};
    token = 1; // Never issued by this exact DLL instance.
    if (score(token, digest, sizeof(digest)) != ObserverResult::Refused ||
        poll(token, &receipt, nullptr) != ObserverResult::Refused ||
        std::memcmp(&receipt, &before, sizeof(receipt)) || reconcile(token) ||
        close(&token) || close(&token) || token != 1 || close(nullptr)) return 7;
    if (!FreeLibrary(module)) return 8;
    std::puts("Actual observer exports: failed Arm, never-issued token, duplicate Close refusal and unchanged output passed.");
}
