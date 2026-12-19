#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wincrypt.h>
#include <bcrypt.h>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>
#include "fixture.h"
#include "PosePublisher.h"
#include "approved.h"

namespace {
constexpr wchar_t leaf[] = L"ApprovedPoseFixture.dll";

// The build fixes both the basename and SHA-256. No command-line path,
// directory search, manifest supplied by a plugin, or probing by loading.
HMODULE discover(bool& verified) {
    wchar_t path[32768];
    const DWORD length = GetModuleFileNameW(nullptr, path, 32768);
    if (!length || length >= 32768 || GetModuleHandleW(leaf)) return nullptr;
    const std::wstring exe(path, length);
    const auto file = exe.substr(0, exe.find_last_of(L'\\') + 1) + leaf;
    HANDLE input = CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                               OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (input == INVALID_HANDLE_VALUE) return nullptr;
    struct Close { HANDLE h; ~Close() { CloseHandle(h); } } close{input};
    BY_HANDLE_FILE_INFORMATION info{};
    if (!GetFileInformationByHandle(input, &info) || info.nNumberOfLinks != 1 ||
        (info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
        info.nFileSizeHigh || !info.nFileSizeLow || info.nFileSizeLow > 1024 * 1024) return nullptr;
    std::vector<BYTE> bytes(info.nFileSizeLow);
    DWORD read = 0;
    BYTE digest[32];
    DWORD size = sizeof digest;
    static_assert(sizeof approved == sizeof digest);
    if (!ReadFile(input, bytes.data(), info.nFileSizeLow, &read, nullptr) || read != info.nFileSizeLow ||
        !CryptHashCertificate2(BCRYPT_SHA256_ALGORITHM, 0, nullptr, bytes.data(), read, digest, &size) ||
        size != sizeof digest || std::memcmp(digest, approved, size)) return nullptr;
    verified = true;
    return LoadLibraryExW(file.c_str(), nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
}

class Host {
    ugevr::PosePublisher poses;
    HMODULE module = nullptr;
    bool draining = false;
    const std::thread::id owner = std::this_thread::get_id();
    static ugevr_status UGEVR_CALL request_stop(void* self) {
        return static_cast<Host*>(self)->unload();
    }
public:
    fixture_receipt receipt{0, 0, this, request_stop};

    ugevr_status load(uint32_t version) {
        if (owner != std::this_thread::get_id()) return UGEVR_WRONG_THREAD;
        if (module) return UGEVR_BUSY;
        bool verified = false;
        module = discover(verified);
        if (!module) return verified ? UGEVR_INVALID : UGEVR_UNSUPPORTED;
        draining = false;
        auto entry = GetProcAddress(module, "QueryPoseFixture");
        fixture_query query = nullptr;
        static_assert(sizeof entry == sizeof query);
        std::memcpy(&query, &entry, sizeof query);
        ugevr_pose_client client{sizeof(ugevr_pose_client)};
        auto status = query ? query(version, &receipt, &client) : UGEVR_INVALID;
        if (status == UGEVR_OK) status = poses.start(client);
        if (status != UGEVR_OK && unload() != UGEVR_OK) return UGEVR_BUSY;
        return status;
    }
    ugevr_status send(uint64_t frame) {
        if (owner != std::this_thread::get_id()) return UGEVR_WRONG_THREAD;
        if (draining && module) return UGEVR_BUSY;
        return poses.publish(UGEVR_PHASE_POSE_READY, 1, frame, {0,1,0,0,0,0,1}).status;
    }
    ugevr_status unload() {
        if (owner != std::this_thread::get_id()) return UGEVR_WRONG_THREAD;
        draining = true;
        auto stopped = poses.stop();
        if (stopped != UGEVR_OK) return stopped;
        if (module && !FreeLibrary(module)) return UGEVR_BUSY;
        module = nullptr;
        return UGEVR_OK;
    }
};
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2 || std::wstring(argv[1]) != L"--approved-fixture") return 2;
    Host host;
    auto status = host.load(UGEVR_POSE_ABI + 1);
    if (status == UGEVR_UNSUPPORTED && !GetModuleHandleW(leaf)) return 3;
    if (status != UGEVR_VERSION || GetModuleHandleW(leaf) || host.send(1) != UGEVR_STOPPED) return 1;
    if (host.load(UGEVR_POSE_ABI) != UGEVR_OK || !GetModuleHandleW(leaf) ||
        host.load(UGEVR_POSE_ABI) != UGEVR_BUSY || host.send(1) != UGEVR_OK) return 1;
    std::thread foreign([&] { status = host.unload(); });
    foreign.join();
    if (status != UGEVR_WRONG_THREAD || host.send(2) != UGEVR_OK || !GetModuleHandleW(leaf) ||
        host.send(3) != UGEVR_BUSY || host.unload() != UGEVR_OK || GetModuleHandleW(leaf) ||
        host.send(3) != UGEVR_STOPPED || host.receipt.ready != 2 || host.receipt.last_frame != 2 ||
        host.unload() != UGEVR_OK) return 1;
    std::puts("Approved extension version refusal, two ready callbacks, drain and module unload passed");
}
