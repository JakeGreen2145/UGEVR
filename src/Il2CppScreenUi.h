#pragma once
#include "Il2CppCameraDiscovery.h"
#include "Il2CppPlayerMethods.h"
#include "Il2CppStereoRuntimeAbi.h"
#include "Il2CppPortal.h"
#include <array>

namespace ugevr::il2cpp {
struct ScreenUi {
    using Object = Methods::Object;
    using Method = Methods::Method;
    struct Rect { float x,y,width,height; };
    struct Canvas {
        Object* root{};
        Object* camera{};
        int mode{};
        float distance{};
    };
    static bool Eligible(int mode, bool root, bool active);
    static bool Dedicated(const Il2CppCameraInfo& info);
    static Rect Project(const Il2CppMat4& view, const Il2CppMat4& projection, float width,
                        float distance, float aspect, int w, int h);
    explicit ScreenUi(Il2CppRuntimeApi& api) : m{api} {}
    bool Capture(const Il2CppCameraDiscoverySnapshot&, const UgevrIl2CppFrameDescC&, const Il2CppMat4&, float units);
    static void __cdecl Composite(void*, void*, uint32_t, uint32_t, const UgevrIl2CppEyeEventsC*);
    bool BindComposition();
    bool CanProject() const { return (identity || modelView) && projection; }
    bool ResetModelView();
    bool Prepare(const Portal&, const Tracking&, bool captured);
    bool Draw(Rect rect, Object* source);
    bool Mode(Object*, int);
    bool Distance(Object*, float);
    void End();
    void Stop();

    Methods m;
    ScopedIl2CppGcHandle helper, texture, roots;
    Il2CppMat4 anchor{}, fallbackAnchor{}, panel[2]{};
    Method temporary{}, blit{}, identity{}, modelView{}, projection{}, clearTarget{};
    float (*readPlane)(Object*){};
    void (*writePlane)(Object*,float){};
    void (*writeMode)(Object*,int){};
    float uiAspect = 1;
    bool bound{}, portal{}, projected{}, capturedUi{};
    unsigned composed{};
    Rect rects[2]{};
    Method getActive{}, setActive{}, getTarget{}, push{}, pop{}, pixel{}, draw{}, release{}, destroy{};
    Method setMode{}, setCamera{}, setDistance{}, force{};
    std::array<Canvas,64> saved{};
    size_t changed{};
    bool enabled = Setting("UGEVR_OVERLAY_ENABLED","true") != "false";
    bool follow = Setting("UGEVR_OVERLAY_HEAD_FOLLOW",
        Setting("UGEVR_OVERLAY_FOLLOW",Setting("UGEVR_Rendering_OverlayFollow","fixed").c_str()) == "head"
            ? "true" : "false") == "true";
    float distance = Number("UGEVR_OVERLAY_DISTANCE",
        Number("UGEVR_Rendering_OverlayPlaneDistanceMeters",1.5f,.25f,5),.1f,20);
    float width = Number("UGEVR_OVERLAY_WIDTH",
        Number("UGEVR_Rendering_OverlayPanelWidthMeters",1.6f,.25f,5),.1f,20);
};
}
