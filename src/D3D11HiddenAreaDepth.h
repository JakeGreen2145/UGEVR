#pragma once
#include <d3d11.h>

namespace ugevr {
struct HiddenAreaMesh;

// Event ID: eye in bit 0, reversed Z in bit 1.
bool PrepareHiddenAreaDepth(ID3D11Device* device, const HiddenAreaMesh& mesh, int eventId,
                            ID3D11Resource* expectedColor = nullptr) noexcept;
// CPU-only deferred staging: makes zero D3D11 COM calls on the caller thread;
// HiddenAreaDepthEvent acquires ID3D11Device from expectedColor strictly on the render thread.
bool PrepareHiddenAreaDepthDeferred(ID3D11Resource* expectedColor, const HiddenAreaMesh& mesh,
                                    int eventId) noexcept;
void __stdcall HiddenAreaDepthEvent(int eventId) noexcept;
void ClearStagedHiddenAreaDepth() noexcept;
void ResetHiddenAreaDepth() noexcept;
}
