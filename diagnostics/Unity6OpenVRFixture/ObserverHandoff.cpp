#include <Windows.h>
#include <array>
#include <cstdint>
#include <cwchar>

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

bool ReadOnce(HANDLE input, Request& request) {
    auto* bytes = reinterpret_cast<char*>(&request);
    DWORD size{};
    for (DWORD read = 0; read < sizeof(request); read += size) {
        if (!ReadFile(input, bytes + read, static_cast<DWORD>(sizeof(request)) - read, &size, nullptr) || !size)
            return false;
    }
    char extra{};
    const auto success = ReadFile(input, &extra, 1, &size, nullptr);
    return !success && GetLastError() == ERROR_BROKEN_PIPE;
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
}

int wmain(int argc, wchar_t** argv) {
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
