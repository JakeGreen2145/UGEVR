#include "Script.h"
#include <new>
extern "C" {
#include <lua.h>
}

namespace {
struct Hand {
    example::Script script;
    const double* pose = nullptr;
    void* token = nullptr;
    bool right = false, requested = false;
};

// Offer a single operation on this callback's approved leaf. A saved
// closure keeps its own token alive but never a pointer to a Transform.
int follow(lua_State* L) {
    auto* self = static_cast<Hand*>(lua_touserdata(L, lua_upvalueindex(1)));
    bool ok = lua_gettop(L) == 0 && self->pose && !self->requested &&
              self->token == lua_touserdata(L, lua_upvalueindex(2));
    if (ok) self->requested = true;
    lua_pushboolean(L, ok);
    return 1;
}

int invoke(lua_State* L) {
    auto* self = static_cast<Hand*>(lua_touserdata(L, 1));
    lua_pushlightuserdata(L, self);
    self->token = lua_newuserdatauv(L, 1, 0);
    lua_pushcclosure(L, follow, 2);
    lua_pushstring(L, self->right ? "right" : "left");
    for (int i = 0; i < 7; ++i) lua_pushnumber(L, self->pose[i]);
    lua_call(L, 9, 1);
    return 1;
}
}

#define EXPORT extern "C" __declspec(dllexport)
EXPORT Hand* UGEVR_CALL LoadHand(const char* bytes, uint32_t count) noexcept {
    if (!bytes || !count || count > example::Script::max_source) return nullptr;
    auto* self = new (std::nothrow) Hand;
    if (self && !self->script.load({bytes, count}, "approved-hand", "expected hand callback")) {
        delete self;
        return nullptr;
    }
    return self;
}

EXPORT int UGEVR_CALL OfferHand(Hand* self, int right, const double* pose) noexcept {
    if (!self || !pose || self->pose) return -1;
    self->pose = pose;
    self->right = right != 0;
    self->requested = false;
    int status = self->script.call(invoke, self);
    self->token = nullptr;
    self->pose = nullptr;
    if (status || self->script.result() != (self->requested ? 1.0 : 0.0)) return -1;
    return self->requested ? 1 : 0;
}

EXPORT void UGEVR_CALL CloseHand(Hand* self) noexcept { delete self; }
