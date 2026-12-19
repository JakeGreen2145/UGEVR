#pragma once
#include "Script.h"
#include "PosePublisher.h"
#include <memory>
#include <string>
#include <thread>

namespace example {
enum class Activation { off, startup, manual };

// Single frame owner. No host operations are exposed to Lua.
class Session final {
public:
    ~Session() {
        if (publisher_.stop() != UGEVR_OK) std::terminate();
    }

    ugevr_status start(Activation mode, std::string_view profile, std::string_view file,
                       std::string_view source, uint64_t generation) {
        if (!owner()) return UGEVR_WRONG_THREAD;
        if (script_) return UGEVR_BUSY;
        if (mode == Activation::off) return UGEVR_STOPPED;
        if ((mode != Activation::startup && mode != Activation::manual) ||
            !label(profile) || !label(file) || !generation) return UGEVR_INVALID;
        if (generation < generation_) return UGEVR_EXPIRED;
        if (last_ == UINT64_MAX) return UGEVR_EXHAUSTED;
        name_ = "@" + std::string(profile) + "/" + std::string(file);
        error_.clear();
        auto candidate = std::make_unique<Script>();
        if (!candidate->load(source, name_.c_str())) {
            error_ = candidate->error();
            return UGEVR_CALLBACK_FAILED;
        }
        auto status = publisher_.start(candidate->client());
        if (status == UGEVR_OK) {
            script_ = std::move(candidate);
            generation_ = generation;
            ++last_;
        }
        return status;
    }

    ugevr_status stop(uint64_t ticket) {
        if (!owner()) return UGEVR_WRONG_THREAD;
        if (!ticket || ticket != active()) return UGEVR_EXPIRED;
        auto status = publisher_.stop();
        if (status == UGEVR_OK) script_.reset();
        return status;
    }

    ugevr_status reload(uint64_t ticket, std::string_view source) {
        auto status = stop(ticket);
        if (status != UGEVR_OK) return status;
        auto slash = name_.find('/');
        return start(Activation::manual, name_.substr(1, slash - 1), name_.substr(slash + 1),
                     source, generation_);
    }

    ugevr::CallbackReport publish(uint64_t generation, uint64_t frame, ugevr::HeadPose head) {
        if (!owner()) return {UGEVR_WRONG_THREAD};
        if (!script_) {
            if (generation > generation_) generation_ = generation;
            return {UGEVR_STOPPED};
        }
        if (generation != generation_) {
            if (generation > generation_) {
                auto status = stop(active());
                if (status != UGEVR_OK) return {status};
                generation_ = generation;
            }
            return {UGEVR_EXPIRED};
        }
        auto report = publisher_.publish(UGEVR_PHASE_POSE_READY, generation, frame, head);
        if (report.status == UGEVR_CALLBACK_FAILED) {
            // Publisher has synchronously detached after callback return.
            auto failed = std::move(script_);
            error_ = failed->error();
        }
        return report;
    }

    uint64_t active() const { return script_ ? last_ : 0; }
    bool step_gc(uint64_t ticket) {
        return owner() && ticket && ticket == active() && script_->step_gc();
    }
    const std::string& name() const { return name_; }
    const std::string& error() const { return error_; }
    double result() const { return script_->result(); } // After successful publish only.

private:
    static bool label(std::string_view s) {
        return !s.empty() && s.size() <= 64 && s != "." && s != ".." &&
            s.find_first_not_of("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-")
                == std::string_view::npos;
    }
    bool owner() const { return owner_ == std::this_thread::get_id(); }

    const std::thread::id owner_ = std::this_thread::get_id();
    ugevr::PosePublisher publisher_;
    std::unique_ptr<Script> script_;
    uint64_t generation_ = 0, last_ = 0;
    std::string name_, error_;
};
}
