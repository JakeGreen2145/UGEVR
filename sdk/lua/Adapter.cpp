#include "Script.h"
#include <new>

using example::Script;

// Private bindings for LuaPose.cs. The managed owner keeps the pointer alive
// until the injector confirms synchronous detach, including after failure.
extern "C" __declspec(dllexport) Script* UGEVR_CALL LuaCreate(ugevr_pose_client* client) noexcept {
    auto script = new (std::nothrow) Script;
    if (script) *client = script->client();
    return script;
}

extern "C" __declspec(dllexport) int UGEVR_CALL LuaLoad(
    Script* script, const char* source, uint32_t length, const char* name) noexcept {
    return script->load({source, length}, name) ? UGEVR_OK : UGEVR_CALLBACK_FAILED;
}

extern "C" __declspec(dllexport) const char* UGEVR_CALL LuaReport(
    Script* script, uint64_t* generation, uint64_t* frame, double* value) noexcept {
    *generation = script->generation();
    *frame = script->frame();
    *value = script->result();
    return script->error();
}

extern "C" __declspec(dllexport) void UGEVR_CALL LuaSettings(
    Script* script, int invert, int gain, int offset) noexcept {
    script->settings(invert != 0, gain, offset);
}

extern "C" __declspec(dllexport) void UGEVR_CALL LuaEyeResize(
    Script* script, uint64_t previous, uint64_t next) noexcept {
    script->eye_resize(previous, next);
}

extern "C" __declspec(dllexport) void UGEVR_CALL LuaRelease(Script* script) noexcept {
    delete script;
}
