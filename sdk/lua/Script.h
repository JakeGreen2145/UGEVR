#pragma once
#include <ugevr/pose.hpp>
#include <cstddef>
#include <string_view>

struct lua_State;
namespace example {
// Only the public SDK is needed here. The owner must detach before destruction.
class Script final {
public:
    static constexpr size_t max_source = 16384;
    Script() = default;
    Script(const Script&) = delete;
    Script& operator=(const Script&) = delete;
    ~Script();
    bool load(std::string_view source, const char* name, const char* expected = "expected a pose callback");
    int call(int (*invoke_reader)(lua_State*), void* context) noexcept;
    ugevr_pose_client client() { return ugevr::pose_client(callback, this); }
    const char* error() const { return error_; }
    double result() const { return result_; }
    uint64_t generation() const { return generation_; }
    uint64_t frame() const { return frame_; }
    // Host maintenance only, between protected calls.
    bool step_gc() noexcept;
    void eye_resize(uint64_t previous, uint64_t next) noexcept {
        if (api_ || error_[0] || !previous || generation_ != previous || next <= previous) return;
        generation_ = next;
        frame_ = 0;
        result_ = 0;
    }
    // Called only inside the protected Lua invocation.
    bool push_settings(lua_State*) const;
    void settings(bool invert, int gain, int offset) noexcept {
        configured_ = true;
        invert_ = invert;
        gain_ = gain;
        offset_ = offset;
    }

private:
    static void* allocate(void*, void*, size_t, size_t);
    static int invoke(lua_State*);
    static int read(lua_State*);
    static int32_t UGEVR_CALL callback(void*, const ugevr_pose_api*, ugevr_pose_handle) noexcept;
    bool finish(int status);

    lua_State* state_ = nullptr;
    size_t used_ = 0;
    char error_[256]{};
    double result_ = 0;
    bool configured_ = false, invert_ = false;
    int gain_ = 100, offset_ = 0;
    uint64_t generation_ = 0, frame_ = 0;
    const ugevr_pose_api* api_ = nullptr;
    ugevr_pose_handle handle_{};
};
}
