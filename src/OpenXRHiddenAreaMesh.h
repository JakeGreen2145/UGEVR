#pragma once
#include "HiddenAreaMesh.h"
#include "../vendor/openxr/openxr.h"

namespace ugevr::openxr {
// Owned by the serialized D3D11 session. No loader calls on the managed thread.
struct VisibilityMask {
    HiddenAreaMesh mesh;
    XrFovf projection{};
    uint64_t sessionGeneration = 0;
    bool dirty = true;

    void Update(PFN_xrGetVisibilityMaskKHR get, XrSession session, uint64_t generation,
                uint32_t eye, const XrFovf& fov) noexcept {
        if (!dirty && generation == sessionGeneration && projection.angleLeft == fov.angleLeft &&
            projection.angleRight == fov.angleRight && projection.angleUp == fov.angleUp &&
            projection.angleDown == fov.angleDown) return;
        dirty = false;
        sessionGeneration = generation;
        projection = fov;
        mesh.Reset();
        if (!get) return;
        try {
            XrVisibilityMaskKHR mask{XR_TYPE_VISIBILITY_MASK_KHR};
            auto query = [&]() {
                return get(session, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, eye,
                    XR_VISIBILITY_MASK_TYPE_HIDDEN_TRIANGLE_MESH_KHR, &mask);
            };
            if (query() != XR_SUCCESS || !mask.vertexCountOutput || !mask.indexCountOutput ||
                mask.vertexCountOutput > HiddenAreaMesh::Limit || mask.indexCountOutput > HiddenAreaMesh::Limit ||
                mask.indexCountOutput % 3) return;
            std::vector<XrVector2f> vertices(mask.vertexCountOutput);
            std::vector<uint32_t> indices(mask.indexCountOutput);
            mask.vertexCapacityInput = mask.vertexCountOutput;
            mask.indexCapacityInput = mask.indexCountOutput;
            mask.vertices = vertices.data();
            mask.indices = indices.data();
            if (query() != XR_SUCCESS || mask.vertexCountOutput != vertices.size() ||
                mask.indexCountOutput != indices.size()) return;

            // XR_KHR_visibility_mask vertices lie on z = -1. Match OpenXRStereo's
            // asymmetric projection, using the FOV of this exact prediction.
            constexpr double halfPi = 1.5707963267948966;
            if (!(fov.angleLeft > -halfPi && fov.angleLeft < fov.angleRight && fov.angleRight < halfPi &&
                  fov.angleDown > -halfPi && fov.angleDown < fov.angleUp && fov.angleUp < halfPi)) return;
            double left = std::tan(double(fov.angleLeft)), right = std::tan(double(fov.angleRight));
            double down = std::tan(double(fov.angleDown)), up = std::tan(double(fov.angleUp));
            mesh.xy.reserve(indices.size() * 2);
            for (auto index : indices) {
                if (index >= vertices.size()) { mesh.xy.clear(); return; }
                const auto& v = vertices[index];
                if (!mesh.Append((v.x - left) / (right - left), (v.y - down) / (up - down))) return;
            }
        } catch (...) { mesh.xy.clear(); }
    }
};
}
