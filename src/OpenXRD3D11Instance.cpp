#include "OpenXRD3D11Instance.h"

namespace ugevr::openxr {

bool D3D11Instance::Load(const wchar_t* path) { return core.Load(path); }

bool D3D11Instance::Open(PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance release) {
    return core.Open(get, release);
}

void D3D11Instance::Stop() noexcept {
    if (core.status.stopped) return;
    if (session) session->Stop();
    core.Stop();
}

bool D3D11Instance::CreateSession(ID3D11Device* device, DXGI_FORMAT format, SceneColor scene) {
    if (!core.status.ready || session) return false;
    session.emplace(core.api, counter, core.getVisibilityMask);
    return session->Create(core.instance, core.system, device, core.status.width, core.status.height,
                           format, scene, core.status.depthEnabled, core.status.warpExtent);
}

}
