#pragma once
#include <d3d11.h>

namespace ugevr {
struct HiddenAreaMesh;

// Event ID: eye in bit 0, reversed Z in bit 1.
bool PrepareHiddenAreaDepth(ID3D11Device* device, const HiddenAreaMesh& mesh, int eventId) noexcept;
void __stdcall HiddenAreaDepthEvent(int eventId) noexcept;
void ResetHiddenAreaDepth() noexcept;
}
