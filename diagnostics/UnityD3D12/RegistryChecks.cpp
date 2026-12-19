#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <cstdio>

extern "C" int __cdecl UgevrRegistryMask();
namespace {
IUnityGraphics graphics{};
UnityGfxRenderer renderer = kUnityGfxRendererD3D12;
int available, queried;
UnityGfxRenderer UNITY_INTERFACE_API Renderer() { return renderer; }

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID id) {
    if (id == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    int bit = 0;
    if (id == UnityInterfaceGUID(0xF5C8D8A37D37BC42ULL, 0xB02DFE93B5064A27ULL)) bit = 1;
    if (id == UnityInterfaceGUID(0xA396DCE58CAC4D78ULL, 0xAFDD9B281F20B840ULL)) bit = 2;
    if (id == UnityInterfaceGUID(0x4624B0DA41B64AACULL, 0x915AABCB9BC3F0D3ULL)) bit = 4;
    if (!bit || (queried & bit)) queried = -1;
    queried |= bit;
    // Intentionally no callable device or queue table.
    return available & bit ? reinterpret_cast<IUnityInterface*>(static_cast<uintptr_t>(1)) : nullptr;
}
}

int main() {
    IUnityInterfaces registry{};
    if (UgevrRegistryMask() != -1) return 1;
    UnityPluginLoad(&registry);
    if (UgevrRegistryMask() != -2) return 2;
    registry.GetInterface = Lookup;
    UnityPluginLoad(&registry);
    if (UgevrRegistryMask() != -3) return 3;
    graphics.GetRenderer = Renderer;
    renderer = kUnityGfxRendererD3D11;
    UnityPluginLoad(&registry);
    if (UgevrRegistryMask() != -4 || queried) return 4;
    renderer = kUnityGfxRendererD3D12;
    for (available = 0; available < 8; ++available) {
        queried = 0;
        UnityPluginLoad(&registry);
        if (UgevrRegistryMask() != available || queried != 7) return 5;
        UnityPluginUnload();
        if (UgevrRegistryMask() != -1) return 6;
    }
    puts("Scripted registry masks, renderer refusal and unload passed.");
}
