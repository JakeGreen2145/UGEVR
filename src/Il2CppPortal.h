#pragma once
#include "Il2CppPlayerMethods.h"
#include "Il2CppTransport.h"
#include "Il2CppCameraDiscovery.h"

namespace ugevr::il2cpp {
// Tracking is in metres, with -Z forward. Keep the window independent of
// game camera motion, snap turns, and the player's tracking-units scale.
struct Portal {
    bool enabled = Setting("UGEVR_PORTAL_MODE","0") == "1" || Setting("UGEVR_PORTAL_MODE","0") == "true";
    float width = Number("UGEVR_PORTAL_WIDTH_METERS",1.8f,.05f,100);
    float height = Number("UGEVR_PORTAL_HEIGHT_METERS",1.0125f,.05f,100);
    float distance = Number("UGEVR_PORTAL_DISTANCE_METERS",2,.05f,100);
    bool recenter = Setting("UGEVR_PORTAL_LOCK_MODE","world-locked") == "recenter-on-command";
    Il2CppMat4 viewer{};

    const Il2CppCameraInfo* Select(const Il2CppCameraDiscoverySnapshot& snapshot) const {
        auto primary = snapshot.PrimaryCamera();
        if (primary || !enabled) return primary;
        // 2D players may have no perspective camera at all. Preserve their
        // desktop projection, and prefer the main camera over a HUD layer.
        for (auto& c : snapshot.cameras) {
            if (!c.orthographic || !c.isActiveAndEnabled || c.targetTexture || !c.cullingMask) continue;
            if (!primary || c.isMainCamera || (!primary->isMainCamera && c.depth < primary->depth)) primary = &c;
        }
        return primary;
    }

    bool Track(const Il2CppMat4& head, bool requested) {
        if (viewer.m[15] && !(requested && recenter)) return true;
        const float length = std::hypot(head.m[8], head.m[10]);
        if (length < .0001f || !head.IsFinite()) return false;
        const float x = head.m[8]/length, z = head.m[10]/length;
        viewer = {{z,0,-x,0, 0,1,0,0, x,0,z,0, head.m[12],head.m[13],head.m[14],1}};
        return true;
    }

    bool Eye(const Il2CppMat4& eye, const Il2CppMat4& base, float units, float n, float f,
             Il2CppMat4& source, Il2CppMat4& projection) const {
        const auto offset = view::Product(view::InverseRigid(viewer),eye);
        const float x = offset.m[12], y = offset.m[13], z = offset.m[14], depth = distance+z;
        if (!viewer.m[15] || !(depth > .01f && n > 0 && f > n)) return false;
        source = base;
        for (int i = 12; i < 15; ++i) source.m[i] -= offset.m[i]*units;
        projection = view::Projection((-.5f*width-x)/depth,(.5f*width-x)/depth,
            (y-.5f*height)/depth,(y+.5f*height)/depth,n,f);
        return source.IsFinite() && projection.IsFinite();
    }

    // DrawTexture's unit rectangle starts in the upper left. Transform all
    // four corners, including depth, so the panel foreshortens during turns.
    static Il2CppMat4 Panel(const Il2CppMat4& eye, const Il2CppMat4& anchor,
                            const float* b, float w, float h, float d) {
        const Il2CppMat4 rect{{w,0,0,0, 0,-h,0,0, 0,0,1,0, -.5f*w,.5f*h,-d,1}};
        const auto local = view::Product(view::InverseRigid(eye),anchor);
        return view::Product(view::Projection(b[0],b[1],b[2],b[3],.01f,1000.f),view::Product(local,rect));
    }
};
}
