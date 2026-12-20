// Read-only registry inspection. Never dereference a D3D12 interface table.
// GUIDs from IUnityGraphicsD3D12.h at Unity's NativeRenderingPlugin 522254181faf.
// SHA256 7E6322A1F280E4D7DEA9AA567E5085875F05AC373C1DC134D4DADC7985C21617
#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <mutex>

namespace {
// Never hold the lock across host calls. A nested load or unload supersedes
// the active inspection even if the registry address and mask are identical.
std::mutex guard;
struct Inspection {};
const Inspection* active = nullptr;
int result = -1;
bool Current(const Inspection& inspection) {
    std::lock_guard<std::mutex> lock(guard);
    return active == &inspection;
}
int Inspect(IUnityInterfaces* registry, const Inspection& inspection) {
    if (!registry || !registry->GetInterface) return -2;
    auto* graphics = registry->Get<IUnityGraphics>();
    if (!Current(inspection) || !graphics || !graphics->GetRenderer) return -3;
    if (graphics->GetRenderer() != kUnityGfxRendererD3D12 || !Current(inspection)) return -4;
    const UnityInterfaceGUID v5(0xF5C8D8A37D37BC42ULL, 0xB02DFE93B5064A27ULL);
    const UnityInterfaceGUID v6(0xA396DCE58CAC4D78ULL, 0xAFDD9B281F20B840ULL);
    const UnityInterfaceGUID v7(0x4624B0DA41B64AACULL, 0x915AABCB9BC3F0D3ULL);
    int mask = 0;
    if (registry->GetInterface(v5)) mask |= 1;
    if (!Current(inspection)) return -1;
    if (registry->GetInterface(v6)) mask |= 2;
    if (!Current(inspection)) return -1;
    if (registry->GetInterface(v7)) mask |= 4;
    return mask;
}
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* registry) {
    Inspection inspection;
    {
        std::lock_guard<std::mutex> lock(guard);
        active = &inspection;
        result = -1;
    }
    const int mask = Inspect(registry, inspection);
    std::lock_guard<std::mutex> lock(guard);
    if (active == &inspection) {
        result = mask;
        active = nullptr;
    }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    std::lock_guard<std::mutex> lock(guard);
    active = nullptr;
    result = -1;
}

extern "C" __declspec(dllexport) int __cdecl UgevrRegistryMask() {
    std::lock_guard<std::mutex> lock(guard);
    return result;
}
