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
    auto active = m.Find("Behaviour","get_isActiveAndEnabled");
    auto getObject = m.Find("Component","get_gameObject");
    auto layer = m.Find("GameObject","get_layer");
    size_t count = 0;
    int mask = 0;
    if (exports.array_length && find && canvasType && getRoot && getMode && getCamera && getDistance && active) {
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
                    !m.Read(getDistance,item.root,item.distance) || !m.Call(getCamera,item.root,nullptr,&item.camera)) continue;
                auto object = m.Get(getObject,item.root);
                if (!object || !m.Read(layer,object,index) || index < 0 || index > 31) continue;
                mask |= static_cast<int>(1u << index);
                saved[count++] = item;
            }
        }
    }
    Object* camera{};
    for (const auto& info : snapshot.cameras)
        if (Dedicated(info) && (info.cullingMask & mask) == mask) { camera = info.managedObject; break; }
    if (!camera && !count) return false;

    auto temporary = m.Find("RenderTexture","GetTemporary",3,"Int32");
    release = m.Find("RenderTexture","ReleaseTemporary",1);
    getActive = m.Find("RenderTexture","get_active");
    setActive = m.Find("RenderTexture","set_active",1);
    getTarget = m.Find("Camera","get_targetTexture");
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
    push = m.Find("GL","PushMatrix");
    pop = m.Find("GL","PopMatrix");
    pixel = m.Find("GL","LoadPixelMatrix",4);
    draw = m.Find("Graphics","DrawTexture",2,"Rect");
    if (!temporary || !release || !getActive || !setActive || !getTarget || !setTarget ||
        !getClear || !setClear || !getBackground || !setBackground || !render ||
        !push || !pop || !pixel || !draw || (count && (!force || !setMode || !setCamera || !setDistance))) return false;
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
        ok = m.Set(setMode,root,&screenCamera) && m.Set(setCamera,root,camera) && m.Set(setDistance,root,&plane);
    }
    ok = ok && (!count || m.Call(force)) && m.Call(render,camera);
    m.Set(setBackground,camera,background);
    m.Set(setClear,camera,&clear);
    m.Set(setTarget,camera,oldTarget);
    if (!ok) { End(); return false; }
    if (follow || !anchor.m[15]) anchor = view::InverseRigid(headView);
    auto aspect = static_cast<float>(w)/h;
    for (int i = 0; i < 2; ++i) {
        const auto& v = i ? frame.rightWorldToCameraMatrix : frame.leftWorldToCameraMatrix;
        const auto& p = i ? frame.rightProjectionMatrix : frame.leftProjectionMatrix;
        rects[i] = Project(view::Product(v,anchor),p,width*units,distance*units,aspect,frame.width,frame.height);
    }
    return true;
}

void __cdecl ScreenUi::Composite(void* user, void* camera, uint32_t eye, uint32_t after,
                                 const UgevrIl2CppEyeEventsC*) {
    if (!after || eye > 1) return;
    auto& ui = *static_cast<ScreenUi*>(user);
    auto& m = ui.m;
    auto& rect = ui.rects[eye];
    Object* previous{};
    auto target = m.Get(ui.getTarget,static_cast<Object*>(camera));
    if (!target || !(rect.width > 0) || !m.Call(ui.getActive,nullptr,nullptr,&previous)) return;
    int w{},h{};
    if (!m.Read(m.Find("Texture","get_width"),target,w) || !m.Read(m.Find("Texture","get_height"),target,h)) return;
    float zero{}, right = static_cast<float>(w), bottom = static_cast<float>(h);
    void* coords[]{&zero,&right,&bottom,&zero};
    void* args[]{&rect,ui.texture.Target()};
    if (args[1] && m.Set(ui.setActive,nullptr,target) && m.Call(ui.push)) {
        if (m.Call(ui.pixel,nullptr,coords)) m.Call(ui.draw,nullptr,args);
        m.Call(ui.pop);
    }
    m.Set(ui.setActive,nullptr,previous);
}

void ScreenUi::End() {
    const bool update = changed != 0;
    while (changed) {
        auto& item = saved[--changed];
        m.Set(setDistance,item.root,&item.distance);
        m.Set(setCamera,item.root,item.camera);
        m.Set(setMode,item.root,&item.mode);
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
