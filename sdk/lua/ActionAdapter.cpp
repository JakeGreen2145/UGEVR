#include "Script.h"
#include <ugevr/actions.h>
#include <cstdio>
#include <new>
extern "C" {
#include <lua.h>
#include <lauxlib.h>
}

namespace {
struct ActionScript {
    example::Script script;
    const ugevr_actions* current = nullptr;
    void* token = nullptr;
};

// Decimal strings preserve unsigned identities outside Lua's signed integer range.
void identity(lua_State* L, uint64_t id) {
    char text[21];
    std::snprintf(text, sizeof text, "%llu", static_cast<unsigned long long>(id));
    lua_pushstring(L, text);
}

int read(lua_State* L) {
    auto* self = static_cast<ActionScript*>(lua_touserdata(L, lua_upvalueindex(1)));
    if (!self->current || self->token != lua_touserdata(L, lua_upvalueindex(2)))
        return luaL_error(L, "action reader expired");
    if (lua_gettop(L) != 1 || lua_type(L, 1) != LUA_TSTRING)
        return luaL_error(L, "expected one action field");
    size_t length = 0;
    const auto* key = lua_tolstring(L, 1, &length);
    const std::string_view field(key, length);
    const auto& a = *self->current;
    if (field == "event") lua_pushstring(L, a.event_kind == UGEVR_ACTION_ADMITTED ? "admitted" :
        a.event_kind == UGEVR_ACTION_SAMPLE ? "sample" : "cancelled");
    else if (field == "binding") identity(L, a.origin.binding);
    else if (field == "source") lua_pushliteral(L, "openxr");
    else if (field == "profile") lua_pushstring(L, a.origin.profile == UGEVR_PROFILE_TOUCH ? "touch" : "index");
    else if (field == "generation") identity(L, a.generation);
    else if (field == "frame") identity(L, a.frame);
    else if (field == "epoch") identity(L, a.epoch);
    else if (field == "display_time") lua_pushinteger(L, a.display_time);
    else if (field == "move_x") lua_pushnumber(L, a.move_x);
    else if (field == "move_y") lua_pushnumber(L, a.move_y);
    else if (field == "look_x") lua_pushnumber(L, a.look_x);
    else if (field == "look_y") lua_pushnumber(L, a.look_y);
    else if (field == "trigger") lua_pushnumber(L, a.trigger);
    else if (field == "west") lua_pushboolean(L, a.buttons & UGEVR_BUTTON_WEST);
    else if (field == "east") lua_pushboolean(L, a.buttons & UGEVR_BUTTON_EAST);
    else if (field == "south") lua_pushboolean(L, a.buttons & UGEVR_BUTTON_SOUTH);
    else if (field == "start") lua_pushboolean(L, a.buttons & UGEVR_BUTTON_START);
    else return luaL_error(L, "unknown action field");
    return 1;
}

int reject_write(lua_State* L) {
    return luaL_error(L, "action settings are read-only");
}

int invoke(lua_State* L) {
    auto* self = static_cast<ActionScript*>(lua_touserdata(L, 1));
    lua_pushlightuserdata(L, self);
    // A retained reader roots its unique token, never the snapshot or next lease.
    self->token = lua_newuserdatauv(L, 1, 0);
    lua_pushcclosure(L, read, 2);
    const bool configured = self->script.push_settings(L);
    if (configured) {
        // Keep all keys off the exposed table so even an existing field's
        // assignment goes through __newindex. No raw or metatable library.
        lua_newtable(L);
        lua_createtable(L, 0, 2);
        lua_pushvalue(L, -3);
        lua_setfield(L, -2, "__index");
        lua_pushcfunction(L, reject_write);
        lua_setfield(L, -2, "__newindex");
        lua_setmetatable(L, -2);
        lua_remove(L, -2);
    }
    lua_call(L, configured ? 2 : 1, 1);
    return 1;
}
}

#define EXPORT extern "C" __declspec(dllexport)
EXPORT ActionScript* UGEVR_CALL CreateActionsLua() noexcept { return new (std::nothrow) ActionScript; }

EXPORT void UGEVR_CALL ConfigureActionsLua(ActionScript* self, int invert, int gain, int offset) noexcept {
    self->script.settings(invert != 0, gain, offset);
}

EXPORT int UGEVR_CALL LoadActionsLua(ActionScript* self, const char* bytes, uint32_t length,
                                     const char* name) noexcept {
    return self->script.load({bytes, length}, name, "expected an action callback")
        ? UGEVR_OK : UGEVR_CALLBACK_FAILED;
}

EXPORT int UGEVR_CALL InvokeActionsLua(ActionScript* self, const ugevr_actions* value, double* result) noexcept {
    if (!value || value->size < sizeof(*value) || value->version != UGEVR_ACTION_ABI ||
        value->origin.source != UGEVR_SOURCE_OPENXR ||
        (value->origin.profile != UGEVR_PROFILE_TOUCH && value->origin.profile != UGEVR_PROFILE_INDEX) ||
        (value->event_kind != UGEVR_ACTION_ADMITTED && value->event_kind != UGEVR_ACTION_SAMPLE &&
         value->event_kind != UGEVR_ACTION_CANCELLED)) return UGEVR_INVALID;
    self->current = value;
    const auto status = self->script.call(invoke, self);
    self->token = nullptr;
    self->current = nullptr;
    if (status) return UGEVR_CALLBACK_FAILED;
    *result = self->script.result();
    return UGEVR_OK;
}

EXPORT const char* UGEVR_CALL ActionsLuaError(ActionScript* self) noexcept { return self->script.error(); }
EXPORT void UGEVR_CALL ReleaseActionsLua(ActionScript* self) noexcept { delete self; }
