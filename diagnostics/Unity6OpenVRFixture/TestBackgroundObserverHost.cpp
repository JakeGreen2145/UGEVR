#include "BackgroundObserverHost.h"
#include <cstdio>
#include <cwchar>
#include <string>

static bool BrokerPropertiesRefuseMismatches() {
    using namespace ugevr::d3d12;
    struct Hmd {
        BrokerSession values{};
        uint32_t length = 65;
        int32_t pid = 123;
        vr::ETrackedPropertyError nonceError = vr::TrackedProp_Success, pidError = vr::TrackedProp_Success;
        uint32_t* changeTokenOnRead = nullptr;

        uint32_t GetStringTrackedDeviceProperty(vr::TrackedDeviceIndex_t device, vr::ETrackedDeviceProperty property,
                                               char* output, uint32_t size, vr::ETrackedPropertyError* error) const {
            if (device != vr::k_unTrackedDeviceIndex_Hmd || property != kBrokerSessionNonceProperty ||
                size < values.nonce.size()) return 0;
            std::copy(values.nonce.begin(), values.nonce.end(), output);
            *error = nonceError;
            return length;
        }

        int32_t GetInt32TrackedDeviceProperty(vr::TrackedDeviceIndex_t device, vr::ETrackedDeviceProperty property,
                                             vr::ETrackedPropertyError* error) const {
            if (device != vr::k_unTrackedDeviceIndex_Hmd || property != kBrokerServerPidProperty) return 0;
            if (changeTokenOnRead) ++*changeTokenOnRead;
            *error = pidError;
            return pid;
        }
    };
    BrokerSession expected{};
    std::fill_n(expected.nonce.begin(), expected.nonce.size() - 1, 'a');
    const Hmd original{expected};
    if (!expected.Matches(original, 123) || expected.Matches(original, 124) || expected.Matches(original, 0))
        return false;
    uint32_t token = 41;
    const auto current = [&token] { return token == 41; };
    if (!expected.MatchesCurrent(original, 123, current)) return false;
    auto observed = original;
    observed.changeTokenOnRead = &token;
    if (expected.MatchesCurrent(observed, 123, current) || token != 42) return false;
    observed = original;
    observed.values.nonce[63] = 'b';
    if (expected.Matches(observed, 123)) return false;
    observed = original;
    observed.length = 64;
    if (expected.Matches(observed, 123)) return false;
    observed = original;
    observed.nonceError = vr::TrackedProp_UnknownProperty;
    if (expected.Matches(observed, 123)) return false;
    observed = original;
    observed.pidError = vr::TrackedProp_WrongDataType;
    if (expected.Matches(observed, 123)) return false;
    expected.nonce[0] = 'A';
    if (expected.Valid()) return false;
    expected = original.values;
    expected.nonce.back() = 'b';
    return !expected.Valid();
}

int wmain(int argc, wchar_t** argv) {
    if (argc == 2 && std::wcscmp(argv[1], L"--inert-scene") == 0) {
        Sleep(1300);
        return 0;
    }
    using namespace ugevr::d3d12;
    if (!BrokerPropertiesRefuseMismatches()) return 9;
    FILETIME created{}, ended{}, kernel{}, user{};
    wchar_t image[32768]{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &ended, &kernel, &user) ||
        !GetModuleFileNameW(nullptr, image, static_cast<DWORD>(std::size(image)))) return 1;
    const uint64_t ticks = (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime;
    const OpenVRSceneIdentity self{GetCurrentProcessId(), ticks};
    const HANDLE original = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, self.pid);
    if (!original) return 2;
    BackgroundProcessPin scene;
    const bool pinned = !scene.Bind({original, {self.pid, ticks + 1}, image}) &&
        !scene.Bind({original, self, L"X:\\other.exe"}) && scene.Bind({original, self, image}) &&
        !scene.Bind({original, self, image});
    CloseHandle(original);
    if (!pinned || !scene.Current()) return 2;
    auto host = OpenVRBackgroundHost::Create();
    if (!host) return 3;
    using Result = OpenVRBackgroundHost::ConnectResult;
    ArmStatus status = ArmStatus::Held;
    ObserverReceipt receipt{};
    std::array<std::vector<uint8_t>, 2> eyes;
    OpenVRSubmitDigest digest{};
    const BackgroundProcess selfProcess{GetCurrentProcess(), self, image};
    if (host->Connect(L"X:\\openvr_api.dll", nullptr, nullptr, selfProcess, selfProcess, self, {}, {}, {}, {}) != Result::Refused ||
        host->ArmObserver({2, 17, 1}, status) || status != ArmStatus::Refused ||
        host->Score(digest) != ObserverResult::Refused || host->Poll(receipt, eyes) != ObserverResult::Refused ||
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

    // Natural Scene exit revokes observation but not the original observer's
    // local Init custody. This child does
    // no loader, editor, game or graphics work, and is never terminated by us.
    std::wstring command = L"\"" + std::wstring(image) + L"\" --inert-scene";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(image, command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                        nullptr, nullptr, &startup, &child)) return 6;
    CloseHandle(child.hThread);
    bool before = false, missingAuthority = false, member = false;
    BackgroundProcessPin childPin;
    const HANDLE job = CreateJobObjectW(nullptr, nullptr);
    if (GetProcessTimes(child.hProcess, &created, &ended, &kernel, &user)) {
        const OpenVRSceneIdentity childId{child.dwProcessId,
            (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime};
        const BackgroundProcess childProcess{child.hProcess, childId, image};
        before = childPin.Bind(childProcess) && childPin.Current();
        member = job && !childPin.InJob(job) && AssignProcessToJobObject(job, child.hProcess) &&
            childPin.InJob(job) && !scene.InJob(job);
        auto absent = OpenVRBackgroundHost::Create();
        auto proofRoot = std::make_shared<int>(0);
        BackgroundPeerAuthority missing{};
        missing.context = proofRoot.get();
        missingAuthority = absent && absent->Connect(L"X:\\openvr_api.dll", job, job, childProcess,
            selfProcess, self, {}, {}, missing, proofRoot) == Result::Refused;
    }
    const auto waited = WaitForSingleObject(child.hProcess, 6000);
    DWORD childResult{};
    const bool exited = waited == WAIT_OBJECT_0 && GetExitCodeProcess(child.hProcess, &childResult) && childResult == 0;
    CloseHandle(child.hProcess);
    const bool stale = childPin.InJob(job);
    if (job) CloseHandle(job);
    if (!before || !member || !missingAuthority || !exited || stale || childPin.Current() ||
        GetModuleHandleW(L"openvr_api.dll")) return 7;
    const bool local = MatchesLocalOpenVRScene(self);
    if (!CanShutdownKnownBackground(true, true, 0, false, local, 4, 4) ||
        CanShutdownKnownBackground(true, true, 0, false, false, 4, 4) ||
        CanShutdownKnownBackground(true, false, 0, false, local, 4, 4) ||
        CanShutdownKnownBackground(true, true, 9, false, local, 4, 4) ||
        CanShutdownKnownBackground(true, true, 0, false, local, 4, 5)) return 8;
    using Clock = std::chrono::steady_clock;
    auto time = Clock::time_point{};
    unsigned queries = 0, closes = 0, shutdowns = 0;
    const auto now = [&] { return time; };
    const auto tick = [&] { time += std::chrono::milliseconds(500); };
    const auto join = [&] { return ++queries == 2; };
    const auto close = [&] { ++closes; return queries == 2; };
    const auto shutdown = [&] {
        ++shutdowns;
        return closes == 1 && !childPin.Current() && CanShutdownKnownBackground(true, true, 0, false, local, 4, 4);
    };
    if (!StopBackground(join, close, shutdown, now, tick) || closes != 1 || shutdowns != 1 ||
        StopBackground([] { return false; }, close, shutdown, now, tick) || closes != 1 || shutdowns != 1) return 10;
    std::puts("Background broker properties, original process/Job custody and exact shutdown window passed.");
}
