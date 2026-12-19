#include "Script.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
extern "C" {
#include <lua.h>
#include <lauxlib.h>
}

namespace example {
namespace {
void limit(lua_State* L, lua_Debug*) {
    luaL_error(L, "instruction budget exceeded");
}

int run(lua_State* L, int args = 0) {
    lua_sethook(L, limit, LUA_MASKCOUNT, 10000);
    int status = lua_pcall(L, args, 1, 0);
    lua_sethook(L, nullptr, 0, 0);
    return status;
}
}

void* Script::allocate(void* data, void* ptr, size_t oldSize, size_t size) {
    auto& used = static_cast<Script*>(data)->used_;
    // Lua passes a type tag for fresh allocations.
    size_t retained = used - (ptr ? oldSize : 0);
    if (!size) {
        std::free(ptr);
        used = retained;
        return nullptr;
    }
    if (size > 256 * 1024 - retained) return nullptr;
    void* next = std::realloc(ptr, size);
    if (next) used = retained + size;
    return next;
}

Script::~Script() {
    if (state_) lua_close(state_);
}

bool Script::finish(int status) {
    if (status == LUA_OK) return true;
    // Never coerce an error object or allocate inside an unprotected Lua call.
    const char* message = lua_type(state_, -1) == LUA_TSTRING
        ? lua_tostring(state_, -1) : "Lua execution failed";
    std::snprintf(error_, sizeof error_, "%s", message);
    return false;
}

bool Script::step_gc() noexcept {
    return state_ && lua_gc(state_, LUA_GCSTEP, 0) >= 0;
}

bool Script::load(std::string_view source, const char* name, const char* expected) {
    if (state_ || source.empty() || source.size() > max_source) {
        std::snprintf(error_, sizeof error_, "invalid source or already loaded");
        return false;
    }
    state_ = lua_newstate(allocate, this);
    if (!state_) {
        std::snprintf(error_, sizeof error_, "Lua allocation failed");
        return false;
    }
    // No libraries. Keep the returned function rooted at stack index 1.
    if (!finish(luaL_loadbufferx(state_, source.data(), source.size(), name, "t")) ||
        !finish(run(state_))) return false;
    if (!lua_isfunction(state_, 1)) {
        std::snprintf(error_, sizeof error_, "%s", expected);
        return false;
    }
    return true;
}

int Script::read(lua_State* L) {
    auto* self = static_cast<Script*>(lua_touserdata(L, lua_upvalueindex(1)));
    ugevr_pose_handle handle;
    std::memcpy(&handle, lua_touserdata(L, lua_upvalueindex(2)), sizeof handle);
    ugevr_pose pose{};
    auto status = ugevr::read_pose(self->api_, handle, pose);
    if (status != UGEVR_OK) return luaL_error(L, "pose read failed (%d)", int(status));
    for (double value : {pose.x, pose.y, pose.z, pose.qx, pose.qy, pose.qz, pose.qw})
        lua_pushnumber(L, value);
    return 7;
}

int Script::invoke(lua_State* L) {
    auto* self = static_cast<Script*>(lua_touserdata(L, 1));
    // Each reader captures its own lease, never the next frame's handle.
    // Argument 2 is the script function, already at the top.
    lua_pushlightuserdata(L, self);
    std::memcpy(lua_newuserdatauv(L, sizeof self->handle_, 0), &self->handle_, sizeof self->handle_);
    lua_pushcclosure(L, read, 2);
    const bool configured = self->push_settings(L);
    lua_call(L, configured ? 2 : 1, 1);
    return 1;
}

bool Script::push_settings(lua_State* L) const {
    if (!configured_) return false;
    lua_createtable(L, 0, 3);
    lua_pushboolean(L, invert_);
    lua_setfield(L, -2, "invert");
    lua_pushinteger(L, gain_);
    lua_setfield(L, -2, "gain_percent");
    lua_pushinteger(L, offset_);
    lua_setfield(L, -2, "offset_mm");
    return true;
}

int32_t UGEVR_CALL Script::callback(void* data, const ugevr_pose_api* api,
                                    ugevr_pose_handle handle) noexcept {
    auto& self = *static_cast<Script*>(data);
    if (!self.state_ || self.error_[0]) return UGEVR_STOPPED;
    // The injector owns generation selection. Pin on first delivery, including
    // for scripts that never call their reader.
    ugevr_pose pose{};
    auto status = ugevr::read_pose(api, handle, pose);
    if (status != UGEVR_OK) {
        std::snprintf(self.error_, sizeof self.error_, "pose unavailable (%d)", int(status));
        return status;
    }
    const auto previous = self.generation_;
    self.generation_ = pose.generation;
    self.frame_ = pose.frame;
    if (previous && previous != pose.generation) {
        std::snprintf(self.error_, sizeof self.error_, "pose generation changed");
        return UGEVR_EXPIRED;
    }
    self.api_ = api;
    self.handle_ = handle;
    const int result = self.call(invoke, &self);
    self.api_ = nullptr;
    self.handle_ = {};
    return result;
}

int Script::call(int (*invoke_reader)(lua_State*), void* context) noexcept {
    auto* L = state_;
    if (!L || error_[0] || !lua_isfunction(L, 1)) return UGEVR_STOPPED;
    // Only nonallocating pushes outside pcall, even with an exhausted heap.
    lua_pushcfunction(L, invoke_reader);
    lua_pushlightuserdata(L, context);
    lua_pushvalue(L, 1);
    if (!finish(run(L, 2))) return 1;
    if (lua_type(L, -1) != LUA_TNUMBER || !std::isfinite(lua_tonumber(L, -1))) {
        std::snprintf(error_, sizeof error_, "expected finite number");
        return 2;
    }
    result_ = lua_tonumber(L, -1);
    lua_pop(L, 1);
    return 0;
}
}
