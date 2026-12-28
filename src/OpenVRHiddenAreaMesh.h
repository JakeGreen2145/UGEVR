#pragma once
#include "HiddenAreaMesh.h"
#include "../vendor/openvr.h"

namespace ugevr {
struct OpenVrMask {
    HiddenAreaMesh mesh;
    uint32_t token = 0;

    template<class Query>
    const HiddenAreaMesh& Update(uint32_t initToken, Query query) noexcept {
        if (mesh.generation && token == initToken) return mesh;
        token = initToken;
        mesh.Reset();
        try {
            const auto source = query();
            if (!source.pVertexData || source.unTriangleCount > HiddenAreaMesh::Limit / 3) return mesh;
            mesh.xy.reserve(source.unTriangleCount * 6);
            for (uint32_t i = 0; i < source.unTriangleCount * 3; ++i) {
                const auto& v = source.pVertexData[i].v;
                // OpenVR unit view coordinates are Y-up. RenderBridge submits
                // inverted V bounds (1 -> 0), unlike the direct OpenXR copy.
                if (!mesh.Append(v[0], 1.0 - v[1])) break;
            }
        } catch (...) { mesh.xy.clear(); }
        return mesh;
    }
};
}
