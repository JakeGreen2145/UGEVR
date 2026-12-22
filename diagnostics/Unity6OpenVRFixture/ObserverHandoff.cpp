#include <Windows.h>
#include <array>
#include <cstdint>
#include <cwchar>
#ifdef UGEVR_BACKGROUND_HANDOFF
#include "BackgroundObserverHost.h"
#include <bcrypt.h>
#endif

namespace {
// The offline transport sends exactly one little-endian packet, then closes
// the writer. Respond only after EOF so even a second valid packet is refused.
struct Identity {
    uint64_t pid, created;
};
struct Request {
    uint64_t version;
    Identity scene, observer, broker, compositor;
    uint64_t adapter;
    std::array<uint8_t, 32> nonce, brokerNonce, submitDigest;
};
static_assert(sizeof(Request) == 176);

bool AtEnd(HANDLE input) {
    char extra{};
    DWORD size{};
    const auto success = ReadFile(input, &extra, 1, &size, nullptr);
    return !success && GetLastError() == ERROR_BROKEN_PIPE;
}

bool ReadOnce(HANDLE input, Request& request) {
    auto* bytes = reinterpret_cast<char*>(&request);
    DWORD size{};
    for (DWORD read = 0; read < sizeof(request); read += size) {
        if (!ReadFile(input, bytes + read, static_cast<DWORD>(sizeof(request)) - read, &size, nullptr) || !size)
            return false;
    }
    return AtEnd(input);
}

bool Nonzero(const std::array<uint8_t, 32>& bytes) {
    uint8_t combined{};
    for (auto byte : bytes) combined |= byte;
    return combined != 0;
}

bool Valid(const Request& request) {
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) return false;
    const auto ticks = (uint64_t{created.dwHighDateTime} << 32) | created.dwLowDateTime;
    if (request.version != 1 || !request.adapter || request.observer.pid != GetCurrentProcessId() ||
        request.observer.created != ticks || !Nonzero(request.nonce) || !Nonzero(request.brokerNonce) ||
        !Nonzero(request.submitDigest)) return false;
    const Identity identities[]{request.scene, request.observer, request.broker, request.compositor};
    for (size_t i = 0; i < std::size(identities); ++i) {
        if (!identities[i].pid || identities[i].pid > UINT32_MAX || !identities[i].created) return false;
        for (size_t j = 0; j < i; ++j)
            if (identities[i].pid == identities[j].pid) return false;
    }
    return true;
}

HANDLE ParseHandle(const wchar_t* text) {
    uintptr_t value{};
    for (auto p = text; *p; ++p) {
        if (*p < L'0' || *p > L'9' || value > (UINTPTR_MAX - static_cast<unsigned>(*p - L'0')) / 10)
            return nullptr;
        value = value * 10 + static_cast<unsigned>(*p - L'0');
    }
    return reinterpret_cast<HANDLE>(value);
}

#ifdef UGEVR_BACKGROUND_HANDOFF
using namespace ugevr::d3d12;
struct Command {
    uint64_t action;
    OpenVRFrame frame;
    OpenVRSubmitDigest digest, nonce;
};
struct Reply {
    uint64_t status;
    ObserverReceipt observation;
};
static_assert(sizeof(Command) == 96 && sizeof(Reply) == 256);

enum CaptureExit : int {
    ScoreRefused = 10, PollRefused, GpuCustodyUnresolved, PollTimedOut,
    MirrorCloseFailed, EyeWriteFailed, UnexpectedSentinelEyes, ReplyWriteFailed
};

template<class T>
bool Receive(HANDLE pipe, T& message) {
    auto* data = reinterpret_cast<char*>(&message);
    DWORD count{};
    for (DWORD read = 0; read < sizeof(T); read += count)
        if (!ReadFile(pipe, data + read, static_cast<DWORD>(sizeof(T)) - read, &count, nullptr) || !count)
            return false;
    return true;
}

bool Send(HANDLE pipe, const Reply& reply) {
    DWORD written{};
    return WriteFile(pipe, &reply, sizeof(reply), &written, nullptr) && written == sizeof(reply);
}

bool WriteEyes(const HANDLE (&files)[2], ObserverReceipt& receipt,
               const std::array<std::vector<uint8_t>, 2>& eyes) {
    if (!MirrorExtentSupported(receipt.width, receipt.height)) return false;
    const auto size = receipt.width * receipt.height * 4;
    BCRYPT_ALG_HANDLE sha{};
    if (BCryptOpenAlgorithmProvider(&sha, BCRYPT_SHA256_ALGORITHM, nullptr, 0) < 0) return false;
    bool success = true;
    for (unsigned eye = 0; eye < 2; ++eye) {
        DWORD written{};
        if (eyes[eye].size() != size ||
            BCryptHash(sha, nullptr, 0, const_cast<PUCHAR>(eyes[eye].data()), size, receipt.eyeSha256[eye], 32) < 0 ||
            !WriteFile(files[eye], eyes[eye].data(), size, &written, nullptr) ||
            written != size || !FlushFileBuffers(files[eye])) {
            success = false;
            break;
        }
    }
    BCryptCloseAlgorithmProvider(sha, 0);
    const auto leftClosed = CloseHandle(files[0]);
    const auto rightClosed = CloseHandle(files[1]);
    return success && leftClosed && rightClosed;
}

struct Authority {
    HANDLE pinnedLoader{};
    OpenVRFrame frame{};
    OpenVRSubmitDigest digest{};
    bool submitted = false;
};

bool SameFile(HANDLE original, HANDLE opened) {
    BY_HANDLE_FILE_INFORMATION a{}, b{};
    return GetFileInformationByHandle(original, &a) && GetFileInformationByHandle(opened, &b) &&
        a.dwVolumeSerialNumber == b.dwVolumeSerialNumber && a.nFileIndexHigh == b.nFileIndexHigh &&
        a.nFileIndexLow == b.nFileIndexLow;
}

int Background(wchar_t** argv) {
    // Child capabilities are inherited by an explicit handle list. No named
    // broker or Submit channel is opened by this process.
    const auto clientJob = ParseHandle(argv[2]), runtimeJob = ParseHandle(argv[3]);
    const auto input = ParseHandle(argv[4]), output = ParseHandle(argv[5]);
    const auto sceneHandle = ParseHandle(argv[6]), brokerHandle = ParseHandle(argv[7]), loaderHandle = ParseHandle(argv[8]);
    const HANDLE eyeFiles[]{ParseHandle(argv[12]), ParseHandle(argv[13])};
    if (!clientJob || !runtimeJob || !sceneHandle || !brokerHandle || !loaderHandle || input == output ||
        GetFileType(input) != FILE_TYPE_PIPE || GetFileType(output) != FILE_TYPE_PIPE ||
        eyeFiles[0] == eyeFiles[1] || GetFileType(eyeFiles[0]) != FILE_TYPE_DISK ||
        GetFileType(eyeFiles[1]) != FILE_TYPE_DISK) return 2;
    Request request{};
    if (!Receive(input, request) || !Valid(request)) return 3;
    BrokerSession session{};
    constexpr char digits[] = "0123456789abcdef";
    for (size_t i = 0; i < request.brokerNonce.size(); ++i) {
        session.nonce[2 * i] = digits[request.brokerNonce[i] >> 4];
        session.nonce[2 * i + 1] = digits[request.brokerNonce[i] & 15];
    }
    SecureZeroMemory(request.brokerNonce.data(), request.brokerNonce.size());
    const auto identity = [](Identity item) { return OpenVRSceneIdentity{static_cast<uint32_t>(item.pid), item.created}; };
    auto proof = std::make_shared<Authority>();
    proof->pinnedLoader = loaderHandle;
    const BackgroundPeerAuthority callbacks{proof.get(),
        [](void* context, const wchar_t*, HANDLE loader, LUID) {
            return SameFile(static_cast<Authority*>(context)->pinnedLoader, loader);
        },
        [](void* context, OpenVRSceneIdentity, OpenVRFrame frame, const OpenVRSubmitDigest& digest) {
            const auto& p = *static_cast<Authority*>(context);
            return p.submitted && frame == p.frame && digest == p.digest;
        },
        [](void*, uint32_t) { return true; }};
    auto host = OpenVRBackgroundHost::Create();
    if (!host) return 4;
    const LUID adapter{static_cast<DWORD>(request.adapter), static_cast<LONG>(request.adapter >> 32)};
    const auto connected = host->Connect(argv[9], clientJob, runtimeJob,
        {sceneHandle, identity(request.scene), argv[10]}, {brokerHandle, identity(request.broker), argv[11]},
        identity(request.observer), adapter, session, callbacks, proof);
    SecureZeroMemory(session.nonce.data(), session.nonce.size());
    const auto hold = [&]() -> int {
        Send(output, {2, {}});
        for (;;) Sleep(1000); // Original owning Job remains under the supervisor.
    };
    if (connected == OpenVRBackgroundHost::ConnectResult::Held) return hold();
    if (connected != OpenVRBackgroundHost::ConnectResult::Connected) return 4;
    const auto stop = [&](int code) {
        if (!StopBackground([&] { return host->ReconcileObserver(); }, [&] { return host->CloseObserver(); },
                            [&] { return host->Shutdown(); }, std::chrono::steady_clock::now, [] { Sleep(1); }))
            return hold();
        return code;
    };
    OpenVRFrame scored{};
    for (unsigned stage = 0; stage < 2; ++stage) {
        Command arm{}, score{};
        ArmStatus armStatus{};
        if (!Receive(input, arm) || arm.action != 1 || !Nonzero(arm.nonce) || arm.nonce == request.nonce ||
            arm.frame.number != SceneScoredFrame + stage * 4 ||
            (stage && (arm.frame.generation != scored.generation || arm.frame.revision != scored.revision)) ||
            !host->ArmObserver(arm.frame, armStatus, stage == 0)) return stop(5);
        if (!stage) scored = arm.frame;
        request.nonce = arm.nonce;
        if (!Send(output, {1, {}}) || !Receive(input, score) || score.action != 2 ||
            !(score.frame == arm.frame) || score.nonce != arm.nonce || !Nonzero(score.digest)) return stop(5);
        proof->frame = score.frame;
        proof->digest = score.digest;
        proof->submitted = true;
        auto result = host->Score(score.digest);
        if (result == ObserverResult::Refused) {
            proof->submitted = false;
            return stop(ScoreRefused);
        }
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
        Reply reply{1, {}};
        std::array<std::vector<uint8_t>, 2> eyes;
        const auto poll = [&] { return host->Poll(reply.observation, eyes); };
        while (result == ObserverResult::Pending && std::chrono::steady_clock::now() < deadline) {
            result = PollSameIssuer(poll, std::chrono::steady_clock::now, [] { SwitchToThread(); },
                                    std::chrono::microseconds(4000), ObserverResult::Pending);
            if (result == ObserverResult::Pending) Sleep(1);
        }
        proof->submitted = false;
        if (result == ObserverResult::Held) return stop(GpuCustodyUnresolved);
        if (result == ObserverResult::Pending) return stop(PollTimedOut);
        if (result != ObserverResult::Complete) return stop(PollRefused);
        if (!host->CloseObserver()) return stop(MirrorCloseFailed);
        if (!stage && !WriteEyes(eyeFiles, reply.observation, eyes)) return stop(EyeWriteFailed);
        if (stage && (!eyes[0].empty() || !eyes[1].empty())) return stop(UnexpectedSentinelEyes);
        if (!Send(output, reply)) return stop(ReplyWriteFailed);
    }
    Command close{};
    if (!Receive(input, close) || close.action != 3 || !AtEnd(input)) return stop(5);
    return stop(0);
}
#endif
}

int wmain(int argc, wchar_t** argv) {
#ifdef UGEVR_BACKGROUND_HANDOFF
    if (argc == 14 && std::wcscmp(argv[1], L"--background-handoff") == 0) return Background(argv);
#endif
    // This entry exercises only custody/transport. It has no OpenVR or D3D
    // imports and cannot initialize a client or publish a mirror observation.
    if (argc != 5 || std::wcscmp(argv[1], L"--offline-handoff") != 0) return 2;
    const auto job = ParseHandle(argv[2]);
    const auto input = ParseHandle(argv[3]);
    const auto output = ParseHandle(argv[4]);
    if (!job || !input || !output || input == output) return 2;
    if (GetFileType(input) != FILE_TYPE_PIPE || GetFileType(output) != FILE_TYPE_PIPE) return 2;
    Request request{};
    if (!ReadOnce(input, request)) return 3;
    BOOL member = FALSE;
    if (!IsProcessInJob(GetCurrentProcess(), job, &member) || !member ||
        !Valid(request)) return 4;
    DWORD written{};
    return WriteFile(output, &request, sizeof(request), &written, nullptr) && written == sizeof(request) ? 0 : 5;
}
