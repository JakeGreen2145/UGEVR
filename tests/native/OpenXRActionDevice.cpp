#include "OpenXRWarp.h"
#include "OpenXRProbePixels.h"

extern "C" __declspec(dllexport) Texture* EyeAt(int x) {
    static Warp warp;
    return Square(warp,x).Detach();
}
