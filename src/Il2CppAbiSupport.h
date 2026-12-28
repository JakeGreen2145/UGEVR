#pragma once

#include "Il2CppRuntimeApi.h"
#include <memory>
#include <new>
#include <atomic>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

namespace ugevr::il2cpp {

// Each ABI translation unit owns its own zero-initialized lock. An IL2CPP call
// can synchronously re-enter either an operation or a diagnostic read. SRW
// locks are nonrecursive, so both paths must check the writer before waiting.
struct AbiStateLock {
    SRWLOCK lock = SRWLOCK_INIT;
    std::atomic<uint32_t> writer{0u};

    bool HeldBy(uint32_t tid) const noexcept {
        // The SRW lock protects state. This thread only needs to see its own
        // earlier store, and no other live thread can store this thread ID.
        return writer.load(std::memory_order_relaxed) == tid;
    }
};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "ABI writer ID must be lock-free");

class SrwExclusiveGuard final {
public:
    explicit SrwExclusiveGuard(AbiStateLock& state) noexcept
        : state_(state), tid_(GetCurrentThreadId()), reentrant_(state.HeldBy(tid_)) {
        if (reentrant_) return;
        AcquireSRWLockExclusive(&state_.lock);
        state_.writer.store(tid_, std::memory_order_relaxed);
    }
    ~SrwExclusiveGuard() noexcept {
        if (reentrant_) return;
        state_.writer.store(0u, std::memory_order_relaxed);
        ReleaseSRWLockExclusive(&state_.lock);
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    uint32_t CallerThreadId() const noexcept { return tid_; }
    SrwExclusiveGuard(const SrwExclusiveGuard&) = delete;
    SrwExclusiveGuard& operator=(const SrwExclusiveGuard&) = delete;

private:
    AbiStateLock& state_;
    const uint32_t tid_;
    const bool reentrant_;
};

class SrwSharedGuard final {
public:
    explicit SrwSharedGuard(AbiStateLock& state) noexcept
        : state_(state), reentrant_(state.HeldBy(GetCurrentThreadId())) {
        if (!reentrant_) AcquireSRWLockShared(&state_.lock);
    }
    ~SrwSharedGuard() noexcept {
        if (!reentrant_) ReleaseSRWLockShared(&state_.lock);
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    SrwSharedGuard(const SrwSharedGuard&) = delete;
    SrwSharedGuard& operator=(const SrwSharedGuard&) = delete;

private:
    AbiStateLock& state_;
    const bool reentrant_;
};

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t size = ptr->structSize;
    const uint32_t version = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = size;
    ptr->abiVersion = version;
}

// Destroy the module's Unity bridges before their runtime and GC handle API.
struct AbiOwner {
    Il2CppRuntimeApi runtimeApi{};
    uint32_t ownerThreadId = 0u;
};

// A failed restore leaves the owner alive. Allow reads and retries, but
// refuse new changes and a second initialization until shutdown succeeds.
template <auto AlreadyInitialized, auto ShuttingDown>
struct ReversibleAbiOwner : AbiOwner {
    bool shuttingDown = false;
    static constexpr auto stopping = ShuttingDown;

    auto DuplicateInitStatus() const noexcept {
        return shuttingDown ? ShuttingDown : AlreadyInitialized;
    }
};

// The seven DLLs share admission and ownership, but each names its own
// status codes and supplies the bridge-specific startup and drain operations.
// Keep static storage trivially destructible. Unloading an unclosed DLL from
// another thread must never call Unity or free GC handles on that thread.
template <typename State, typename Status>
struct AbiModule {
    const uint32_t version;
    const Status ok, invalidArgument, versionMismatch, sizeMismatch;
    const Status busy, notInitialized, wrongThread;
    const Status outOfMemory, missingCapabilities, internalError;
    AbiStateLock lock{};
    State* instance = nullptr;

    template <typename T>
    Status ValidateHeader(const T* ptr) const noexcept {
        if (!ptr) return invalidArgument;
        if (ptr->abiVersion != version) return versionMismatch;
        if (ptr->structSize != sizeof(T)) return sizeMismatch;
        return ok;
    }

    template <typename T>
    Status PrepareOutput(T* ptr) const noexcept {
        const auto status = ValidateHeader(ptr);
        if (status == ok) ClearOutputKeepingHeader(ptr);
        return status;
    }

    template <typename Params>
    Status ValidateInit(const Params* params) const noexcept {
        const auto status = ValidateHeader(params);
        if (status != ok) return status;
        return params->gameAssemblyModule ? ok : invalidArgument;
    }

    template <typename Start>
    Status Initialize(void* module, Start start) noexcept {
        try {
            SrwExclusiveGuard guard(lock);
            if (guard.IsReentrant()) return busy;
            if (instance) return instance->DuplicateInitStatus();

            std::unique_ptr<State> pending(new (std::nothrow) State());
            if (!pending) return outOfMemory;
            pending->ownerThreadId = guard.CallerThreadId();
            const auto rt = pending->runtimeApi.Initialize(static_cast<HMODULE>(module));
            if (rt != Il2CppRuntimeStatus::Ok)
                return rt == Il2CppRuntimeStatus::MissingExport ? missingCapabilities : invalidArgument;

            const auto status = start(pending.get());
            if (status == ok) instance = pending.release();
            else pending->runtimeApi.Reset();
            return status;
        } catch (...) { return internalError; }
    }

    template <typename Operation>
    Status Invoke(Operation operation) noexcept {
        try {
            SrwExclusiveGuard guard(lock);
            if (guard.IsReentrant()) return busy;
            if (!instance) return notInitialized;
            if (guard.CallerThreadId() != instance->ownerThreadId) return wrongThread;
            return operation(instance);
        } catch (...) { return internalError; }
    }

    // Check admission under the same writer lock as the Unity operation.
    template <typename Operation>
    Status Submit(Operation operation) noexcept {
        return Invoke([&](State* state) {
            return state->shuttingDown ? State::stopping : operation(state);
        });
    }

    // Large snapshots are fully written on success. Zero them only on refusal.
    template <typename Output, typename Operation>
    Status Read(Output* output, Operation operation) noexcept {
        const auto header = ValidateHeader(output);
        if (header != ok) return header;
        const auto status = Invoke(operation);
        if (status != ok) ClearOutputKeepingHeader(output);
        return status;
    }

    template <typename Output, typename Copy>
    Status ReadDiagnostics(Output* output, Copy copy) noexcept {
        const auto header = PrepareOutput(output);
        if (header != ok) return header;
        try {
            SrwSharedGuard guard(lock);
            if (guard.IsReentrant()) return busy;
            if (instance) {
                output->ownerThreadId = instance->ownerThreadId;
                copy(instance);
            }
            return ok;
        } catch (...) {
            ClearOutputKeepingHeader(output);
            return internalError;
        }
    }

    template <typename Drain>
    Status RestoreAndShutdown(Drain drain) noexcept {
        return Shutdown([&](State* state) {
            state->shuttingDown = true;
            return drain(state);
        });
    }

    template <typename Drain>
    Status Shutdown(Drain drain) noexcept {
        try {
            SrwExclusiveGuard guard(lock);
            if (guard.IsReentrant()) return busy;
            if (!instance) return ok;
            if (guard.CallerThreadId() != instance->ownerThreadId) return wrongThread;
            // Keep handles and GPU leases reachable until the owner can retry.
            const auto status = drain(instance);
            if (status != ok) return status;
            instance->runtimeApi.Reset();
            delete instance;
            instance = nullptr;
            return ok;
        } catch (...) { return internalError; }
    }
};

template <size_t N>
void CopyFixed(char (&dst)[N], const char* src) noexcept {
    dst[0] = '\0';
    if (!src) return;
    size_t i = 0u;
    while (i + 1u < N && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
}

} // namespace ugevr::il2cpp
