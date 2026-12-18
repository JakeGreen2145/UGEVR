// Temporary x64 test DLL. The fixture remains loaded so tests can inspect
// cleanup after the production host releases its own loader reference.
#define XR_NO_PROTOTYPES
#include "../../vendor/openxr/openxr.h"

extern "C" __declspec(dllimport) XrResult ScriptedGet(XrInstance, const char*, PFN_xrVoidFunction*);
extern "C" __declspec(dllimport) XrResult ScriptedDestroy(XrInstance);

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrGetInstanceProcAddr(
    XrInstance instance, const char* name, PFN_xrVoidFunction* out) {
    return ScriptedGet(instance, name, out);
}

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrDestroyInstance(XrInstance instance) {
    return ScriptedDestroy(instance);
}
