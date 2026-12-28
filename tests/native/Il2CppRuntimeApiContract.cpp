#include "../../src/Il2CppBridgeSupport.h"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>

namespace {

using namespace ugevr::il2cpp;

// Exercise both the native subclass export and the stripped parent fallback.
bool CheckTypedRead(Il2CppRuntimeApi& api, Il2CppObject* camera, void* expected) {
    auto* component = api.FindUnityClass("Component");
    auto* texture = api.FindUnityClass("RenderTexture");
    void* native = nullptr;
    if (!texture || api.TryReadTypedNativePtr(camera, component, &native) != Il2CppRuntimeStatus::Ok ||
        native != expected) return false;
    if (api.TryReadTypedNativePtr(camera, texture, &native) != Il2CppRuntimeStatus::NotUnityObject || native) return false;
    native = expected;
    return api.TryReadTypedNativePtr(camera, nullptr, &native) == Il2CppRuntimeStatus::NotUnityObject && !native;
}

bool CheckIcallSelection() {
    enum class Mode { Unknown, Direct2018To2023, Marshalled6000 };
    auto resolve = [](const char* name) -> void* {
        if (!std::strcmp(name, "Old") || !std::strcmp(name, "Alternate"))
            return reinterpret_cast<void*>(+[] { return 1; });
        if (!std::strcmp(name, "New_Injected") || !std::strcmp(name, "Other_Injected"))
            return reinterpret_cast<void*>(+[] { return 2; });
        return nullptr;
    };

    IcallProbe probe(resolve);
    if (probe.Select(Mode::Unknown) != Mode::Unknown) return false;
    const auto old = probe.Probe("Old", "Alternate");
    const auto newer = probe.Probe("New");
    // Two aliases for a single direct call must still tie one injected call.
    if (probe.Select(Mode::Unknown) != Mode::Direct2018To2023 ||
        probe.Select(Mode::Unknown, IcallPreference::RequireMajority) != Mode::Unknown ||
        probe.Select(Mode::Unknown, IcallPreference::PreferInjected) != Mode::Marshalled6000) return false;
    probe.Probe("Other");
    const auto mode = probe.Select(Mode::Unknown);
    if (mode != Mode::Marshalled6000 ||
        probe.Select(Mode::Unknown, IcallPreference::PreferDirect) != Mode::Direct2018To2023) return false;

    UnityIcalls calls(resolve, mode);
    int (*direct)() = +[] { return 0; };
    int (*injected)() = nullptr;
    return calls.BindVariant(direct, injected, newer) && !direct && injected && injected() == 2 &&
           !calls.Bind(injected, old) && !injected &&
           !calls.Bind(injected, "Missing", "Old") && !injected && calls.count == 1;
}

struct MockControls {
    void (*Reset)() = nullptr;
    void (*SetCachedPtrOffset)(size_t) = nullptr;
    void* (*GetLiveCamera)() = nullptr;
    void* (*GetDestroyedCamera)() = nullptr;
    void* (*GetPlainObject)() = nullptr;
    void* (*GetNativeCameraSentinel)() = nullptr;
    void* (*GetSampleString)() = nullptr;
    float (*GetCameraFov)() = nullptr;
    int32_t (*GetStaticFrameCounter)() = nullptr;
    void (*SetThreadAlreadyAttached)(int32_t) = nullptr;
    int32_t (*GetThreadAttachCount)() = nullptr;
    int32_t (*GetThreadDetachCount)() = nullptr;
    int32_t (*GetActiveGcHandleCount)() = nullptr;
    void (*SimulateGcCollectWeakRefs)() = nullptr;
};

template <typename Fn>
bool LoadControl(HMODULE mod, const char* name, Fn& out) {
    out = reinterpret_cast<Fn>(GetProcAddress(mod, name));
    return out != nullptr;
}

bool LoadControls(HMODULE mod, MockControls& c) {
    return LoadControl(mod, "MockRuntime_Reset", c.Reset) &&
           LoadControl(mod, "MockRuntime_SetCachedPtrOffset", c.SetCachedPtrOffset) &&
           LoadControl(mod, "MockRuntime_GetLiveCamera", c.GetLiveCamera) &&
           LoadControl(mod, "MockRuntime_GetDestroyedCamera", c.GetDestroyedCamera) &&
           LoadControl(mod, "MockRuntime_GetPlainObject", c.GetPlainObject) &&
           LoadControl(mod, "MockRuntime_GetNativeCameraSentinel", c.GetNativeCameraSentinel) &&
           LoadControl(mod, "MockRuntime_GetSampleString", c.GetSampleString) &&
           LoadControl(mod, "MockRuntime_GetCameraFov", c.GetCameraFov) &&
           LoadControl(mod, "MockRuntime_GetStaticFrameCounter", c.GetStaticFrameCounter) &&
           LoadControl(mod, "MockRuntime_SetThreadAlreadyAttached", c.SetThreadAlreadyAttached) &&
           LoadControl(mod, "MockRuntime_GetThreadAttachCount", c.GetThreadAttachCount) &&
           LoadControl(mod, "MockRuntime_GetThreadDetachCount", c.GetThreadDetachCount) &&
           LoadControl(mod, "MockRuntime_GetActiveGcHandleCount", c.GetActiveGcHandleCount) &&
           LoadControl(mod, "MockRuntime_SimulateGcCollectWeakRefs", c.SimulateGcCollectWeakRefs);
}

int TestFullRuntime(HMODULE mod) {
    MockControls ctrl{};
    if (!LoadControls(mod, ctrl)) return 10;
    ctrl.Reset();

    Il2CppRuntimeApi api;
    if (api.Initialize(nullptr) != Il2CppRuntimeStatus::InvalidArgument) return 11;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 12;

    const auto caps = api.Capabilities();
    if (!HasCapability(caps, Il2CppRuntimeCapabilities::Domain) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Assemblies) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Classes) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Fields) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::StaticFields) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Methods) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Invoke) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Threads) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::GcHandles) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::WeakGcHandles) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Exceptions) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::Strings) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::SubclassQuery) ||
        !HasCapability(caps, Il2CppRuntimeCapabilities::CachedPtrLiveness)) {
        return 13;
    }

    // Class lookup with exact, extensionless, mismatched-fallback, and strict assembly hints.
    Il2CppClass* camClass = nullptr;
    if (api.FindClass("UnityEngine", "Camera", &camClass, "UnityEngine.CoreModule") != Il2CppRuntimeStatus::Ok || !camClass) return 14;
    Il2CppClass* camClass2 = nullptr;
    if (api.FindClass("UnityEngine", "Camera", &camClass2, "UnityEngine.CoreModule.dll", true) != Il2CppRuntimeStatus::Ok || camClass2 != camClass) return 15;
    Il2CppClass* camClassFallback = nullptr;
    if (api.FindClass("UnityEngine", "Camera", &camClassFallback, "Assembly-CSharp", false) != Il2CppRuntimeStatus::Ok || camClassFallback != camClass) return 16;
    Il2CppClass* camClassStrictMiss = nullptr;
    if (api.FindClass("UnityEngine", "Camera", &camClassStrictMiss, "Assembly-CSharp", true) != Il2CppRuntimeStatus::NotFound || camClassStrictMiss != nullptr) return 17;

    // Parent-chain field and method discovery (m_CachedPtr is on UnityEngine.Object, m_Enabled on Behaviour).
    FieldInfo* cachedPtrOnCamNoWalk = nullptr;
    if (api.FindField(camClass, "m_CachedPtr", &cachedPtrOnCamNoWalk, false) != Il2CppRuntimeStatus::NotFound) return 18;
    FieldInfo* cachedPtrOnCamWalk = nullptr;
    if (api.FindField(camClass, "m_CachedPtr", &cachedPtrOnCamWalk, true) != Il2CppRuntimeStatus::Ok || !cachedPtrOnCamWalk) return 19;

    const MethodInfo* getInstanceIdMethod = nullptr;
    if (api.FindMethod(camClass, "GetInstanceID", 0, &getInstanceIdMethod, true) != Il2CppRuntimeStatus::Ok || !getInstanceIdMethod) return 20;

    // UnityEngine.Object.m_CachedPtr liveness checks.
    size_t offset = 0u;
    if (api.ResolveUnityObjectCachedPtrOffset(&offset) != Il2CppRuntimeStatus::Ok || offset != 0x10u) return 21;

    auto* liveCam = reinterpret_cast<Il2CppObject*>(ctrl.GetLiveCamera());
    auto* deadCam = reinterpret_cast<Il2CppObject*>(ctrl.GetDestroyedCamera());
    auto* plainObj = reinterpret_cast<Il2CppObject*>(ctrl.GetPlainObject());
    if (!CheckTypedRead(api, liveCam, ctrl.GetNativeCameraSentinel())) return 120;

    void* nativePtr = nullptr;
    if (api.TryReadCachedNativePtr(liveCam, &nativePtr) != Il2CppRuntimeStatus::Ok ||
        nativePtr != ctrl.GetNativeCameraSentinel()) return 22;

    bool alive = false;
    if (api.IsUnityObjectAlive(liveCam, &alive) != Il2CppRuntimeStatus::Ok || !alive) return 23;

    nativePtr = reinterpret_cast<void*>(static_cast<uintptr_t>(0x1234u));
    if (api.TryReadCachedNativePtr(deadCam, &nativePtr) != Il2CppRuntimeStatus::DestroyedObject || nativePtr != nullptr) return 24;
    if (api.IsUnityObjectAlive(deadCam, &alive) != Il2CppRuntimeStatus::Ok || alive) return 25;

    // Plain C# object must be rejected even though it has a non-null pointer at +0x10!
    if (api.TryReadCachedNativePtr(plainObj, &nativePtr) != Il2CppRuntimeStatus::NotUnityObject || nativePtr != nullptr) return 26;
    if (api.IsUnityObjectAlive(plainObj, &alive) != Il2CppRuntimeStatus::NotUnityObject) return 27;

    // Null object reports DestroyedObject / alive = false.
    if (api.IsUnityObjectAlive(nullptr, &alive) != Il2CppRuntimeStatus::Ok || alive) return 28;

    // SEH protection: unreadable PAGE_NOACCESS object, corrupted klass pointer, and page-straddling m_CachedPtr.
    {
        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) return 70;

        nativePtr = reinterpret_cast<void*>(static_cast<uintptr_t>(0x1234u));
        if (api.TryReadCachedNativePtr(reinterpret_cast<Il2CppObject*>(noAccessPage), &nativePtr) != Il2CppRuntimeStatus::ReadFault ||
            nativePtr != nullptr) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 71;
        }
        alive = true;
        if (api.IsUnityObjectAlive(reinterpret_cast<Il2CppObject*>(noAccessPage), &alive) != Il2CppRuntimeStatus::ReadFault || alive) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 72;
        }

        // Readable object header whose klass points into PAGE_NOACCESS memory (faults during inheritance check).
        struct alignas(8) FakeCorruptObject {
            void* klass;
            void* monitor;
            void* cachedPtr;
        };
        FakeCorruptObject corruptObj{noAccessPage, nullptr, ctrl.GetNativeCameraSentinel()};
        if (api.TryReadCachedNativePtr(reinterpret_cast<Il2CppObject*>(&corruptObj), &nativePtr) != Il2CppRuntimeStatus::ReadFault ||
            nativePtr != nullptr) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 73;
        }
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);

        // Two-page guard: readable Camera header at end of page 0, unreadable m_CachedPtr at start of page 1.
        void* twoPages = VirtualAlloc(nullptr, 8192u, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
        if (!twoPages) return 74;
        DWORD oldProtect = 0u;
        if (!VirtualProtect(reinterpret_cast<uint8_t*>(twoPages) + 4096u, 4096u, PAGE_NOACCESS, &oldProtect)) {
            VirtualFree(twoPages, 0u, MEM_RELEASE);
            return 75;
        }
        uint8_t* straddleObj = reinterpret_cast<uint8_t*>(twoPages) + 4096u - 16u;
        std::memcpy(straddleObj, &camClass, sizeof(void*));
        void* zeroMonitor = nullptr;
        std::memcpy(straddleObj + 8u, &zeroMonitor, sizeof(void*));
        if (api.TryReadCachedNativePtr(reinterpret_cast<Il2CppObject*>(straddleObj), &nativePtr) != Il2CppRuntimeStatus::ReadFault ||
            nativePtr != nullptr) {
            VirtualFree(twoPages, 0u, MEM_RELEASE);
            return 76;
        }
        VirtualFree(twoPages, 0u, MEM_RELEASE);
    }

    // Instance & static field reads/writes.
    FieldInfo* fovField = nullptr;
    if (api.FindField(camClass, "m_FieldOfView", &fovField, false) != Il2CppRuntimeStatus::Ok) return 29;
    float fov = 0.0f;
    if (api.ReadFieldValue(liveCam, fovField, &fov) != Il2CppRuntimeStatus::Ok || std::fabs(fov - 75.5f) > 1e-4f) return 30;
    float newFov = 92.25f;
    if (api.WriteFieldValue(liveCam, fovField, &newFov) != Il2CppRuntimeStatus::Ok) return 31;
    if (std::fabs(ctrl.GetCameraFov() - 92.25f) > 1e-4f) return 32;

    FieldInfo* staticField = nullptr;
    if (api.FindField(camClass, "s_FrameCounter", &staticField, false) != Il2CppRuntimeStatus::Ok) return 33;
    int32_t frameCounter = 0;
    if (api.ReadStaticFieldValue(staticField, &frameCounter) != Il2CppRuntimeStatus::Ok || frameCounter != 1234) return 34;
    int32_t updatedCounter = 5678;
    if (api.WriteStaticFieldValue(staticField, &updatedCounter) != Il2CppRuntimeStatus::Ok || ctrl.GetStaticFrameCounter() != 5678) return 35;

    // InvokeMethod: success, parameterized call, and managed exception formatting.
    const MethodInfo* getMainMethod = nullptr;
    if (api.FindMethod(camClass, "get_main", 0, &getMainMethod, false) != Il2CppRuntimeStatus::Ok) return 36;
    Il2CppObject* mainCamResult = nullptr;
    if (api.InvokeMethod(getMainMethod, nullptr, nullptr, &mainCamResult) != Il2CppRuntimeStatus::Ok || mainCamResult != liveCam) return 37;

    const MethodInfo* setFovMethod = nullptr;
    if (api.FindMethod(camClass, "SetFov", 1, &setFovMethod, false) != Il2CppRuntimeStatus::Ok) return 38;
    float invokedFov = 105.0f;
    void* args[1] = {&invokedFov};
    if (api.InvokeMethod(setFovMethod, liveCam, args, nullptr) != Il2CppRuntimeStatus::Ok ||
        std::fabs(ctrl.GetCameraFov() - 105.0f) > 1e-4f) return 39;

    const MethodInfo* throwMethod = nullptr;
    if (api.FindMethod(camClass, "ThrowSimulated", 0, &throwMethod, false) != Il2CppRuntimeStatus::Ok) return 40;
    std::string exText;
    if (api.InvokeMethod(throwMethod, liveCam, nullptr, nullptr, &exText) != Il2CppRuntimeStatus::ManagedException) return 41;
    if (exText.find("Camera stripped in build") == std::string::npos) return 42;

    // UTF-16 string reading.
    std::wstring strVal;
    if (api.ReadStringUtf16(reinterpret_cast<Il2CppString*>(ctrl.GetSampleString()), &strVal) != Il2CppRuntimeStatus::Ok ||
        strVal != L"UGEVR-IL2CPP") return 43;

    // ScopedIl2CppThread: attaches & detaches on unattached thread, no-op on already-attached thread.
    ctrl.SetThreadAlreadyAttached(0);
    {
        ScopedIl2CppThread guard(api);
        if (!guard.IsAttached() || !guard.AttachedByScope()) return 44;
        if (ctrl.GetThreadAttachCount() != 1 || ctrl.GetThreadDetachCount() != 0) return 45;
        ScopedIl2CppThread moved = std::move(guard);
        if (guard.IsAttached() || !moved.IsAttached() || !moved.AttachedByScope()) return 46;
    }
    if (ctrl.GetThreadAttachCount() != 1 || ctrl.GetThreadDetachCount() != 1) return 47;

    ctrl.SetThreadAlreadyAttached(1);
    {
        ScopedIl2CppThread unityGuard(api);
        if (!unityGuard.IsAttached() || unityGuard.AttachedByScope()) return 48;
    }
    if (ctrl.GetThreadAttachCount() != 1 || ctrl.GetThreadDetachCount() != 1) return 49;

    // ScopedIl2CppGcHandle: strong & weak lifecycle + GC collection + zero leaks.
    {
        ScopedIl2CppGcHandle strong(api, liveCam, Il2CppGcHandleKind::Strong);
        ScopedIl2CppGcHandle weak(api, liveCam, Il2CppGcHandleKind::Weak);
        if (!strong.IsValid() || !weak.IsValid()) return 50;
        if (strong.Target() != liveCam || weak.Target() != liveCam) return 51;
        ctrl.SimulateGcCollectWeakRefs();
        if (strong.Target() != liveCam || weak.Target() != nullptr) return 52;
        ScopedIl2CppGcHandle movedStrong = std::move(strong);
        if (strong.IsValid() || !movedStrong.IsValid() || movedStrong.Target() != liveCam) return 53;
    }
    if (ctrl.GetActiveGcHandleCount() != 0) return 54;

    // Dynamic custom m_CachedPtr offset (0x18) and invalid offset (< 0x10) rejection.
    ctrl.Reset();
    ctrl.SetCachedPtrOffset(0x18u);
    Il2CppRuntimeApi customApi;
    if (customApi.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 55;
    if (customApi.CachedPtrOffset() != 0x18u) return 56;
    if (customApi.TryReadCachedNativePtr(liveCam, &nativePtr) != Il2CppRuntimeStatus::Ok ||
        nativePtr != ctrl.GetNativeCameraSentinel()) return 57;

    ctrl.Reset();
    ctrl.SetCachedPtrOffset(0x08u); // Invalid: inside Il2CppObject header!
    Il2CppRuntimeApi badOffsetApi;
    if (badOffsetApi.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 58;
    if (HasCapability(badOffsetApi.Capabilities(), Il2CppRuntimeCapabilities::CachedPtrLiveness)) return 59;
    size_t badOffset = 0u;
    if (badOffsetApi.ResolveUnityObjectCachedPtrOffset(&badOffset) != Il2CppRuntimeStatus::InvalidFieldOffset) return 60;
    if (badOffsetApi.TryReadCachedNativePtr(liveCam, &nativePtr) != Il2CppRuntimeStatus::InvalidFieldOffset) return 61;

    // C ABI smoke check directly against compiled functions.
    ctrl.Reset();
    UgevrIl2CppRuntimeHandle* cHandle = nullptr;
    if (UgevrIl2CppRuntime_CreateForModule(mod, &cHandle) != static_cast<int32_t>(Il2CppRuntimeStatus::Ok) || !cHandle) return 62;
    uint32_t cOffset = 0u;
    if (UgevrIl2CppRuntime_ResolveCachedPtrOffset(cHandle, &cOffset) != static_cast<int32_t>(Il2CppRuntimeStatus::Ok) || cOffset != 0x10u) return 63;
    void* cNative = nullptr;
    if (UgevrIl2CppRuntime_TryReadCachedNativePtr(cHandle, liveCam, &cNative) != static_cast<int32_t>(Il2CppRuntimeStatus::Ok) ||
        cNative != ctrl.GetNativeCameraSentinel()) return 64;
    char exBuf[128]{};
    if (UgevrIl2CppRuntime_InvokeNoArgs(cHandle, const_cast<MethodInfo*>(throwMethod), liveCam, nullptr, exBuf, sizeof(exBuf)) !=
        static_cast<int32_t>(Il2CppRuntimeStatus::ManagedException)) return 65;
    if (std::strstr(exBuf, "Camera stripped in build") == nullptr) return 66;
    UgevrIl2CppRuntime_Destroy(cHandle);

    return 0;
}

int TestStrippedExportsFallback(HMODULE mod) {
    MockControls ctrl{};
    if (!LoadControls(mod, ctrl)) return 100;
    ctrl.Reset();

    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) return 101;

    const auto caps = api.Capabilities();
    if (HasCapability(caps, Il2CppRuntimeCapabilities::Exceptions)) return 102;
    if (HasCapability(caps, Il2CppRuntimeCapabilities::WeakGcHandles)) return 103;
    if (HasCapability(caps, Il2CppRuntimeCapabilities::Strings)) return 104;
    // SubclassQuery and CachedPtrLiveness MUST still work via il2cpp_class_get_parent fallback!
    if (!HasCapability(caps, Il2CppRuntimeCapabilities::SubclassQuery)) return 105;
    if (!HasCapability(caps, Il2CppRuntimeCapabilities::CachedPtrLiveness)) return 106;

    auto* liveCam = reinterpret_cast<Il2CppObject*>(ctrl.GetLiveCamera());
    auto* plainObj = reinterpret_cast<Il2CppObject*>(ctrl.GetPlainObject());
    if (!CheckTypedRead(api, liveCam, ctrl.GetNativeCameraSentinel())) return 120;

    void* nativePtr = nullptr;
    if (api.TryReadCachedNativePtr(liveCam, &nativePtr) != Il2CppRuntimeStatus::Ok ||
        nativePtr != ctrl.GetNativeCameraSentinel()) return 107;
    if (api.TryReadCachedNativePtr(plainObj, &nativePtr) != Il2CppRuntimeStatus::NotUnityObject) return 108;

    // SEH protection on stripped parent-chain fallback path (no il2cpp_class_is_subclass_of).
    {
        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) return 115;
        if (api.TryReadCachedNativePtr(reinterpret_cast<Il2CppObject*>(noAccessPage), &nativePtr) != Il2CppRuntimeStatus::ReadFault ||
            nativePtr != nullptr) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 116;
        }
        struct alignas(8) FakeCorruptObject {
            void* klass;
            void* monitor;
            void* cachedPtr;
        };
        FakeCorruptObject corruptObj{noAccessPage, nullptr, ctrl.GetNativeCameraSentinel()};
        if (api.TryReadCachedNativePtr(reinterpret_cast<Il2CppObject*>(&corruptObj), &nativePtr) != Il2CppRuntimeStatus::ReadFault ||
            nativePtr != nullptr) {
            VirtualFree(noAccessPage, 0u, MEM_RELEASE);
            return 117;
        }
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);
    }

    // Exception formatting must fall back to exception class namespace + name when il2cpp_format_exception is stripped.
    Il2CppClass* camClass = nullptr;
    const MethodInfo* throwMethod = nullptr;
    if (api.FindClass("UnityEngine", "Camera", &camClass) != Il2CppRuntimeStatus::Ok) return 109;
    if (api.FindMethod(camClass, "ThrowSimulated", 0, &throwMethod, false) != Il2CppRuntimeStatus::Ok) return 110;
    std::string exText;
    if (api.InvokeMethod(throwMethod, liveCam, nullptr, nullptr, &exText) != Il2CppRuntimeStatus::ManagedException) return 111;
    if (exText != "System.InvalidOperationException") return 112;

    // Missing optional exports return MissingExport cleanly without crashing.
    Il2CppGcHandle weakHandle = 0u;
    if (api.CreateGcHandle(liveCam, Il2CppGcHandleKind::Weak, &weakHandle) != Il2CppRuntimeStatus::MissingExport) return 113;
    std::wstring strVal;
    if (api.ReadStringUtf16(reinterpret_cast<Il2CppString*>(ctrl.GetSampleString()), &strVal) != Il2CppRuntimeStatus::MissingExport) return 114;

    return 0;
}

} // namespace

int main() {
    if (!CheckIcallSelection()) {
        std::fprintf(stderr, "Mixed Unity call selection failed\n");
        return 3;
    }

    HMODULE fullMod = LoadLibraryW(L"MockIl2CppRuntimeFull.dll");
    if (!fullMod) {
        std::fprintf(stderr, "Failed to load MockIl2CppRuntimeFull.dll (err=%lu)\n", GetLastError());
        return 1;
    }
    const int fullRc = TestFullRuntime(fullMod);
    FreeLibrary(fullMod);
    if (fullRc != 0) {
        std::fprintf(stderr, "TestFullRuntime failed: %d\n", fullRc);
        return fullRc;
    }

    HMODULE strippedMod = LoadLibraryW(L"MockIl2CppRuntimeStripped.dll");
    if (!strippedMod) {
        std::fprintf(stderr, "Failed to load MockIl2CppRuntimeStripped.dll (err=%lu)\n", GetLastError());
        return 2;
    }
    const int strippedRc = TestStrippedExportsFallback(strippedMod);
    FreeLibrary(strippedMod);
    if (strippedRc != 0) {
        std::fprintf(stderr, "TestStrippedExportsFallback failed: %d\n", strippedRc);
        return strippedRc;
    }

    std::printf("Il2CppRuntimeApiContract passed\n");
    return 0;
}
