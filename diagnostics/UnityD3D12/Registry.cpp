// Read-only registry inspection. Never dereference a D3D12 interface table.
// GUIDs from IUnityGraphicsD3D12.h at Unity's NativeRenderingPlugin 522254181faf.
// SHA256 7E6322A1F280E4D7DEA9AA567E5085875F05AC373C1DC134D4DADC7985C21617
#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <atomic>

namespace {
std::atomic<int> result{-1};
int Inspect(IUnityInterfaces* registry) {
    if (!registry || !registry->GetInterface) return -2;
    auto* graphics = registry->Get<IUnityGraphics>();
    if (!graphics || !graphics->GetRenderer) return -3;
    if (graphics->GetRenderer() != kUnityGfxRendererD3D12) return -4;
    const UnityInterfaceGUID v5(0xF5C8D8A37D37BC42ULL, 0xB02DFE93B5064A27ULL);
    const UnityInterfaceGUID v6(0xA396DCE58CAC4D78ULL, 0xAFDD9B281F20B840ULL);
    const UnityInterfaceGUID v7(0x4624B0DA41B64AACULL, 0x915AABCB9BC3F0D3ULL);
    int mask = 0;
    if (registry->GetInterface(v5)) mask |= 1;
    if (registry->GetInterface(v6)) mask |= 2;
    if (registry->GetInterface(v7)) mask |= 4;
    return mask;
}
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* registry) {
    result.store(Inspect(registry));
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    result.store(-1);
}

extern "C" __declspec(dllexport) int __cdecl UgevrRegistryMask() {
    return result.load();
}
