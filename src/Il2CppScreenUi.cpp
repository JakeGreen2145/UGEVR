#define NOMINMAX
#include "Il2CppScreenUi.h"
#include "Il2CppPlayerView.h"
#include <algorithm>

namespace ugevr::il2cpp {
bool ScreenUi::Eligible(int mode, bool root, bool active) {
    return root && active && (mode == 0 || mode == 1);
}

bool ScreenUi::Dedicated(const Il2CppCameraInfo& info) {
    return info.role == Il2CppCameraRole::OrthographicUi && info.isActiveAndEnabled &&
        !info.targetTexture && info.cullingMask == (1 << 5) && info.managedObject;
}

ScreenUi::Rect ScreenUi::Project(const Il2CppMat4& view, const Il2CppMat4& projection,
                                float span, float depth, float aspect, int w, int h) {
    const auto& p = projection.m;
    const float x = view.m[12] - depth*view.m[8], y = view.m[13] - depth*view.m[9];
    const float z = depth*view.m[10] - view.m[14];
    if (!(z > .01f && aspect > 0)) return {};
    float width = w*.5f*p[0]*span/z, height = h*.5f*p[5]*span/(aspect*z);
    float left = w*.5f*(1 + p[0]*x/z - p[8]) - width*.5f;
    float top = h*.5f*(1 - p[5]*y/z + p[9]) - height*.5f;
    if (!(left < w && top < h && left+width > 0 && top+height > 0)) return {};
    // Preserve the full destination. Unity clips against the eye viewport,
    // so a partially visible texture never stretches to fill the remainder.
    return {left,top,width,height};
}

bool ScreenUi::Mode(Object* root, int mode) {
    if (setMode) return m.Set(setMode,root,&mode);
    if (!writeMode) return false;
    writeMode(root,mode);
    return true;
}

bool ScreenUi::Distance(Object* root, float distanceValue) {
    if (setDistance) return m.Set(setDistance,root,&distanceValue);
    if (!writePlane) return false;
    writePlane(root,distanceValue);
    return true;
}

bool ScreenUi::Capture(const Il2CppCameraDiscoverySnapshot& snapshot, const UgevrIl2CppFrameDescC& frame,
                       const Il2CppMat4& headView, float units) {
    End();
    auto& api = m.api;
    const auto& exports = api.Exports();
    if (!enabled || !m.unbox || !exports.gchandle_new || !exports.gchandle_get_target ||
        !exports.gchandle_free) return false;
    auto find = m.Find("Object","FindObjectsOfType",1,"Type");
    auto canvasType = m.Type("Canvas");
    auto getRoot = m.Find("Canvas","get_isRootCanvas");
    auto getMode = m.Find("Canvas","get_renderMode");
    auto getCamera = m.Find("Canvas","get_worldCamera");
    auto getDistance = m.Find("Canvas","get_planeDistance");
    // Some IL2CPP builds retain the canvas getters but strip their C#
    // setters. Only legacy icalls accept a managed object directly.
    auto resolve = exports.resolve_icall;
    if (resolve && snapshot.abiMode == Il2CppCameraAbiMode::Direct2018To2023) {
        if (!getDistance) readPlane = reinterpret_cast<decltype(readPlane)>(resolve("UnityEngine.Canvas::get_planeDistance"));
        if (!writePlane) writePlane = reinterpret_cast<decltype(writePlane)>(resolve("UnityEngine.Canvas::set_planeDistance"));
        if (!writeMode) writeMode = reinterpret_cast<decltype(writeMode)>(resolve("UnityEngine.Canvas::set_renderMode"));
    }
    auto active = m.Find("Behaviour","get_isActiveAndEnabled");
    auto getObject = m.Find("Component","get_gameObject");
    auto layer = m.Find("GameObject","get_layer");
    size_t count = 0;
    int mask = 0;
    if (exports.array_length && find && canvasType && getRoot && getMode && getCamera && (getDistance || readPlane) && active) {
        roots = ScopedIl2CppGcHandle(api, m.Get(find, nullptr, canvasType));
        if (auto array = roots.Target()) {
            auto n = exports.array_length(reinterpret_cast<Il2CppArray*>(array));
            if (n > 4096) return false;
            auto list = reinterpret_cast<Object**>(reinterpret_cast<char*>(array) + Il2CppCameraDiscovery::kDefaultArrayDataOffset);
            for (uint32_t i = 0; i < n && count < saved.size(); ++i) {
                Canvas item{list[i]};
                bool root{}, live{};
                int index{};
                if (!item.root || !m.Read(getRoot,item.root,root) || !m.Read(active,item.root,live) ||
                    !m.Read(getMode,item.root,item.mode) || !Eligible(item.mode,root,live) ||
                    !m.Call(getCamera,item.root,nullptr,&item.camera)) continue;
                if (!getDistance) item.distance = readPlane(item.root);
                else if (!m.Read(getDistance,item.root,item.distance)) continue;
                auto object = m.Get(getObject,item.root);
                if (!object || !m.Read(layer,object,index) || index < 0 || index > 31) continue;
                mask |= static_cast<int>(1u << index);
                saved[count++] = item;
            }
        }
    }
    Object* camera{};
    for (const auto& info : snapshot.cameras)
        if (info.managedObject != frame.overrideCamera && Dedicated(info) && (info.cullingMask & mask) == mask) { camera = info.managedObject; break; }
    if (!camera && !count) return false;

    auto setTarget = m.Find("Camera","set_targetTexture",1);
    auto getClear = m.Find("Camera","get_clearFlags");
    auto setClear = m.Find("Camera","set_clearFlags",1);
    auto getBackground = m.Find("Camera","get_backgroundColor");
    auto setBackground = m.Find("Camera","set_backgroundColor",1);
    auto render = m.Find("Camera","Render");
    setMode = m.Find("Canvas","set_renderMode",1);
    setCamera = m.Find("Canvas","set_worldCamera",1);
    setDistance = m.Find("Canvas","set_planeDistance",1);
    force = m.Find("Canvas","ForceUpdateCanvases");
    if (!BindComposition() || !setTarget || !getClear || !setClear || !getBackground || !setBackground || !render ||
        (!pixel && !CanProject()) ||
        (count && (!force || (!setMode && !writeMode) || !setCamera || (!setDistance && !writePlane)))) return false;
    int w{}, h{}, depth = 24;
    if (!m.Read(m.Find("Screen","get_width"),nullptr,w) || !m.Read(m.Find("Screen","get_height"),nullptr,h) ||
        w <= 0 || h <= 0 || w > 8192 || h > 8192) return false;
    if (!camera) {
        auto type = m.Type("Camera");
        auto gameObject = api.FindUnityClass("GameObject");
        auto construct = m.Find("GameObject",".ctor");
        auto add = m.Find("GameObject","AddComponent",1,"Type");
        auto disable = m.Find("Behaviour","set_enabled",1);
        auto ortho = m.Find("Camera","set_orthographic",1);
        auto cull = m.Find("Camera","set_cullingMask",1);
        destroy = m.Find("Object","Destroy",1);
        if (!type || !gameObject || !construct || !add || !disable || !ortho || !cull || !destroy || !exports.object_new)
            return false;
        auto object = helper.Target();
        void* ptr{};
        if (!object || api.TryReadCachedNativePtr(object,&ptr) != Il2CppRuntimeStatus::Ok) {
            object = exports.object_new(gameObject);
            if (!object || !m.Call(construct,object)) return false;
            helper = ScopedIl2CppGcHandle(api,object);
            bool off = false, on = true;
            camera = m.Get(add,object,type);
            if (!helper.IsValid() || !camera || !m.Set(disable,camera,&off) || !m.Set(ortho,camera,&on)) {
                m.Set(destroy,nullptr,object);
                helper.Release();
                return false;
            }
        } else camera = m.Get(m.Find("GameObject","GetComponent",1,"Type"),object,type);
        if (!camera || !m.Set(cull,camera,&mask)) return false;
    }
    Object* oldTarget{};
    int clear{}, solid = 2;
    float background[4]{}, transparent[4]{};
    if (!m.Call(getTarget,camera,nullptr,&oldTarget) || oldTarget || !m.Read(getClear,camera,clear) ||
        !m.Read(getBackground,camera,background)) return false;
    void* args[]{&w,&h,&depth};
    Object* rt{};
    if (!m.Call(temporary,nullptr,args,&rt) || !rt) return false;
    texture = ScopedIl2CppGcHandle(api,rt);
    if (!texture.IsValid()) { m.Set(release,nullptr,rt); return false; }

    bool ok = m.Set(setTarget,camera,rt) && m.Set(setClear,camera,&solid) && m.Set(setBackground,camera,transparent);
    int screenCamera = 1;
    float plane = 1;
    while (ok && changed < count) {
        auto root = saved[changed++].root;
        ok = Mode(root,screenCamera) && m.Set(setCamera,root,camera) && Distance(root,plane);
    }
    ok = ok && (!count || m.Call(force)) && m.Call(render,camera);
    m.Set(setBackground,camera,background);
    m.Set(setClear,camera,&clear);
    m.Set(setTarget,camera,oldTarget);
    if (!ok) { End(); return false; }
    if (follow || !fallbackAnchor.m[15]) fallbackAnchor = view::InverseRigid(headView);
    uiAspect = static_cast<float>(w)/h;
    for (int i = 0; i < 2; ++i) {
        const auto& v = i ? frame.rightWorldToCameraMatrix : frame.leftWorldToCameraMatrix;
        const auto& p = i ? frame.rightProjectionMatrix : frame.leftProjectionMatrix;
        rects[i] = Project(view::Product(v,fallbackAnchor),p,width*units,distance*units,uiAspect,frame.width,frame.height);
    }
    return true;
}

bool ScreenUi::BindComposition() {
    if (bound) return true;
    temporary = m.Find("RenderTexture","GetTemporary",3,"Int32");
    release = m.Find("RenderTexture","ReleaseTemporary",1);
    getActive = m.Find("RenderTexture","get_active");
    setActive = m.Find("RenderTexture","set_active",1);
    getTarget = m.Find("Camera","get_targetTexture");
    push = m.Find("GL","PushMatrix");
    pop = m.Find("GL","PopMatrix");
    pixel = m.Find("GL","LoadPixelMatrix",4);
    draw = m.Find("Graphics","DrawTexture",2,"Rect");
    if (!draw) draw = m.Find("Graphics","DrawTexture",8,"Rect","Color");
    identity = m.Find("GL","LoadIdentity");
    if (!identity) modelView = m.Find("GL","set_modelview",1);
    projection = m.Find("GL","LoadProjectionMatrix",1);
    bound = temporary && release && getActive && setActive && getTarget && push && pop && draw;
    return bound;
}

bool ScreenUi::ResetModelView() {
    if (identity) return m.Call(identity);
    // Some players strip LoadIdentity but retain the managed GL.modelview
    // setter. Both operate on the matrix stack bracketed by Push/PopMatrix.
    Il2CppMat4 value{{1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1}};
    return m.Set(modelView,nullptr,&value);
}

bool ScreenUi::Prepare(const Portal& window, const Tracking& t, bool captured) {
    portal = window.enabled;
    capturedUi = captured;
    composed = 0;
    if (!portal && !captured) return false;
    // Scene composition is independent of canvas availability.
    if (!BindComposition()) return false;
    projected = CanProject();
    if (portal) {
        if (!blit) blit = m.Find("Graphics","Blit",2,"Texture");
        if (!clearTarget) clearTarget = m.Find("GL","Clear",3);
        if (!projected || !blit || !clearTarget || !m.unbox) return false;
    }
    if (!projected) return true;
    if (!portal && (follow || !anchor.m[15])) anchor = t.head;
    for (int i = 0; i < 2; ++i) {
        panel[i] = Portal::Panel(t.eyes[i],portal ? window.viewer : anchor,t.bounds[i],
            portal ? window.width : width,portal ? window.height : width/uiAspect,portal ? window.distance : distance);
        if (!panel[i].IsFinite()) return false;
    }
    return true;
}

bool ScreenUi::Draw(Rect rect, Object* source) {
    Rect uv{0,0,1,1};
    int border = 0;
    float tint[]{.5f,.5f,.5f,.5f}; // Unity's default DrawTexture modulation
    void* args[]{&rect,source,&uv,&border,&border,&border,&border,tint};
    return source && m.Call(draw,nullptr,args);
}

void __cdecl ScreenUi::Composite(void* user, void* camera, uint32_t eye, uint32_t after,
                                 const UgevrIl2CppEyeEventsC*) {
    if (!after || eye > 1) return;
    auto& ui = *static_cast<ScreenUi*>(user);
    auto& m = ui.m;
    Object* previous{};
    auto target = m.Get(ui.getTarget,static_cast<Object*>(camera));
    if (!target || !m.Call(ui.getActive,nullptr,nullptr,&previous)) return;
    int w{},h{},depth{};
    if (!m.Read(m.Find("Texture","get_width"),target,w) || !m.Read(m.Find("Texture","get_height"),target,h) ||
        w <= 0 || h <= 0) return;
    // Never sample the active eye while writing it. Copy the game image
    // before clearing the surround, then draw the HUD on the same plane.
    Object* scene{};
    if (ui.portal) {
        void* args[]{&w,&h,&depth};
        if (!m.Call(ui.temporary,nullptr,args,&scene) || !scene) return;
    }
    void* copy[]{target,scene};
    bool ok = !scene || m.Call(ui.blit,nullptr,copy);
    if (ok && m.Set(ui.setActive,nullptr,target) && m.Call(ui.push)) {
        if (ui.projected) {
            ok = ui.ResetModelView() && m.Set(ui.projection,nullptr,&ui.panel[eye]);
            if (scene) {
                bool yes = true;
                float black[]{0,0,0,1};
                void* clear[]{&yes,&yes,black};
                ok = ok && m.Call(ui.clearTarget,nullptr,clear) && ui.Draw({0,0,1,1},scene);
            }
            if (ui.capturedUi) ok = ok && ui.Draw({0,0,1,1},ui.texture.Target());
        } else {
            float zero{}, right = static_cast<float>(w), bottom = static_cast<float>(h);
            void* coords[]{&zero,&right,&bottom,&zero};
            ok = ui.rects[eye].width > 0 && m.Call(ui.pixel,nullptr,coords) &&
                ui.Draw(ui.rects[eye],ui.texture.Target());
        }
        ok = m.Call(ui.pop) && ok;
    } else ok = false;
    ok = m.Set(ui.setActive,nullptr,previous) && ok;
    if (scene) ok = m.Set(ui.release,nullptr,scene) && ok;
    if (ok) ui.composed |= 1u << eye;
}

void ScreenUi::End() {
    const bool update = changed != 0;
    while (changed) {
        auto& item = saved[--changed];
        Distance(item.root,item.distance);
        m.Set(setCamera,item.root,item.camera);
        Mode(item.root,item.mode);
    }
    if (update) m.Call(force);
    if (auto rt = texture.Target()) m.Set(release,nullptr,rt);
    texture.Release();
    roots.Release();
}

void ScreenUi::Stop() {
    End();
    if (auto object = helper.Target()) m.Set(destroy,nullptr,object);
    helper.Release();
}
}
