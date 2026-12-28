#pragma once

#include "Il2CppRuntimeApi.h"

namespace ugevr::il2cpp {

// One owner-thread table per bridge. Record the first value before any setter,
// preserve it across subsequent writes, and retain failed restores for retry.
// No destructor calls Unity. Only the owner may restore or release GC handles.
template<class Status, class Saved, size_t Capacity>
class TrackedChanges {
public:
    struct Entry {
        Il2CppObject* object = nullptr;
        void* native = nullptr;
        void* dependency = nullptr;
        Il2CppGcHandle handle = 0, dependencyHandle = 0;
        Saved original{};
    };
    struct Change {
        Entry* entry = nullptr;
        bool first = false;
    };

    TrackedChanges(Il2CppRuntimeApi*& api, uint32_t& count, uint64_t& skipped, uint64_t& restored) noexcept
        : api_(api), count_(count), skipped_(skipped), restored_(restored) {}

    // A listener can keep its identity while Unity replaces its Transform.
    // Unity 6000 may supply only a native pointer for that dependency.
    Status Remember(Change& change, Il2CppObject* object, void* native, const Saved& original,
                    Il2CppObject* dependencyObject = nullptr, void* dependency = nullptr) noexcept {
        change = {};
        Entry* available = nullptr;
        for (size_t i = 0; i < used_; ++i) {
            auto& entry = entries_[i];
            if (entry.handle && (entry.object == object || entry.native == native)) {
                if (entry.native == native && entry.dependency == dependency) change.entry = &entry;
                else Skip(entry);
            }
            if (!entry.handle && !available) available = &entry;
        }
        if (change.entry) return Status::Ok;
        if (!available && used_ == Capacity) return Status::CapacityReached;

        Il2CppGcHandle handle = 0, extra = 0;
        if (!Pin(object, handle)) return Status::AllocationFailed;
        if (dependencyObject && !Pin(dependencyObject, extra)) {
            (void)api_->FreeGcHandle(handle);
            return Status::AllocationFailed;
        }
        if (!available) available = &entries_[used_++];
        *available = {object, native, dependency, handle, extra, original};
        change = {available, true};
        ++count_;
        return Status::Ok;
    }

    void DiscardNew(const Change& change) noexcept {
        if (change.first) Release(*change.entry);
    }

    void Skip(Entry& entry) noexcept {
        Release(entry);
        ++skipped_;
    }

    template<class Apply>
    Status RestoreOne(Il2CppObject* object, void* native, Apply apply) noexcept {
        // Prefer the live native identity. A destroyed wrapper can still
        // identify an old record that must be retired without writing.
        Entry* match = nullptr;
        for (size_t i = 0; i < used_; ++i) {
            auto& entry = entries_[i];
            if (!entry.handle) continue;
            if (entry.native == native) { match = &entry; break; }
            if (entry.object == object) match = &entry;
        }
        if (!match) return Status::NotTracked;
        bool skipped = false;
        return Restore(*match, skipped, apply);
    }

    template<class Summary, class Apply>
    Status RestoreAll(Summary* output, Apply apply) noexcept {
        Status firstError = Status::Ok;
        uint32_t attempts = 0, restored = 0, skips = 0, faults = 0;
        for (size_t i = 0; i < used_; ++i) {
            if (!entries_[i].handle) continue;
            ++attempts;
            bool skipped = false;
            const auto status = Restore(entries_[i], skipped, apply);
            if (status != Status::Ok) {
                ++faults;
                if (firstError == Status::Ok) firstError = status;
            } else if (skipped) ++skips;
            else ++restored;
        }
        while (used_ && !entries_[used_ - 1].handle) --used_;
        if (output) *output = {attempts, restored, skips, faults};
        return firstError;
    }

private:
    bool Pin(Il2CppObject* object, Il2CppGcHandle& handle) noexcept {
        return api_->CreateGcHandle(object, Il2CppGcHandleKind::Strong, &handle) == Il2CppRuntimeStatus::Ok && handle;
    }

    void Release(Entry& entry) noexcept {
        if (entry.dependencyHandle) (void)api_->FreeGcHandle(entry.dependencyHandle);
        (void)api_->FreeGcHandle(entry.handle);
        entry = {};
        --count_;
    }

    template<class Apply>
    Status Restore(Entry& entry, bool& skipped, Apply apply) noexcept {
        Il2CppObject* target = nullptr;
        if (api_->GetGcHandleTarget(entry.handle, &target) != Il2CppRuntimeStatus::Ok || !target)
            target = entry.object;
        const auto status = apply(target, entry);
        if (status == Status::DestroyedObject) {
            skipped = true;
            Skip(entry);
        } else if (status == Status::Ok) {
            Release(entry);
            ++restored_;
        } else return status;
        return Status::Ok;
    }

    Il2CppRuntimeApi*& api_;
    uint32_t& count_;
    uint64_t& skipped_;
    uint64_t& restored_;
    Entry entries_[Capacity]{};
    size_t used_ = 0;
};

} // namespace ugevr::il2cpp
