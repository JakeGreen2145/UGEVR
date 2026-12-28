#pragma once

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

// Status numbers differ between DLLs. Keep the named values at each ABI
// boundary and share only the validation order and owner-thread rules.
template <typename Status>
struct AbiChecks {
    uint32_t version;
    Status ok, invalidArgument, versionMismatch, sizeMismatch;
    Status busy, notInitialized, wrongThread;

    template <typename T>
    Status ValidateHeader(const T* ptr) const noexcept {
        if (!ptr) return invalidArgument;
        if (ptr->abiVersion != version) return versionMismatch;
        if (ptr->structSize != sizeof(T)) return sizeMismatch;
        return ok;
    }

    // Shutdown is deliberately checked separately: it is idempotent, and
    // some APIs must still allow restoration after an unsuccessful shutdown.
    template <typename State>
    Status RequireOwner(const SrwExclusiveGuard& guard, const State* state) const noexcept {
        if (guard.IsReentrant()) return busy;
        if (!state) return notInitialized;
        if (guard.CallerThreadId() != state->ownerThreadId) return wrongThread;
        return ok;
    }
};

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t size = ptr->structSize;
    const uint32_t version = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = size;
    ptr->abiVersion = version;
}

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
