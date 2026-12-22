// Native contract tests for Il2CppRenderTextureBridge across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs, stripped icalls, wrong-type/destroyed/unreadable
// objects, and zero-allocation steady-state reuse.
#include "../../src/Il2CppRenderTextureBridge.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <new>

namespace {

// Deterministic heap allocation counter for verifying zero steady-state allocations.
std::atomic<bool> g_trackAllocations{false};
std::atomic<uint64_t> g_allocationCount{0u};

} // namespace

void* operator new(std::size_t size) {
    if (g_trackAllocations.load(std::memory_order_relaxed)) {
        g_allocationCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size ? size : 1u);
    if (!p) throw std::bad_alloc();
    return p;
}

void operator delete(void* p) noexcept {
    std::free(p);
}

void operator delete(void* p, std::size_t) noexcept {
    std::free(p);
}

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripNativePtr = 1u << 1;
constexpr uint32_t kStripFormat = 1u << 2;
constexpr uint32_t kStripCreateRelease = 1u << 3;
constexpr uint32_t kStripPrimaryWidthHeight = 1u << 4;
constexpr uint32_t kStripColorFormat = 1u << 5;
constexpr uint32_t kHideRenderTextureClass = 1u << 6;
constexpr uint32_t kHideTextureClass = 1u << 7;
constexpr uint32_t kStripAllGetters = 1u << 8;
constexpr uint32_t kStripPrimaryNativePtr = 1u << 9;

struct MockExports {
    void (*resetState)(uint32_t) = nullptr;
    uint32_t (*getIcallCount)() = nullptr;
    void* (*getLeftEyeManaged)() = nullptr;
    void* (*getLeftEyeNative)() = nullptr;
    void* (*getRightEyeManaged)() = nullptr;
    void* (*getRightEyeNative)() = nullptr;
    void* (*getFailCreateManaged)() = nullptr;
    void* (*getCustomRtManaged)() = nullptr;
    void* (*getDestroyedRtManaged)() = nullptr;
    void* (*getTexture2DManaged)() = nullptr;
    void* (*getCameraManaged)() = nullptr;
    void* (*getPlainManaged)() = nullptr;
    uint8_t (*getLeftEyeSuppressWarnings)() = nullptr;
    uint32_t (*getRightEyeCreateCalls)() = nullptr;
    uint32_t (*getLeftEyeReleaseCalls)() = nullptr;
};

bool LoadMockExports(HMODULE mod, MockExports& out) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    out.resetState = reinterpret_cast<decltype(out.resetState)>(load("MockResetState"));
    out.getIcallCount = reinterpret_cast<decltype(out.getIcallCount)>(load("MockGetIcallCount"));
    out.getLeftEyeManaged = reinterpret_cast<decltype(out.getLeftEyeManaged)>(load("MockGetLeftEyeManaged"));
    out.getLeftEyeNative = reinterpret_cast<decltype(out.getLeftEyeNative)>(load("MockGetLeftEyeNative"));
    out.getRightEyeManaged = reinterpret_cast<decltype(out.getRightEyeManaged)>(load("MockGetRightEyeManaged"));
    out.getRightEyeNative = reinterpret_cast<decltype(out.getRightEyeNative)>(load("MockGetRightEyeNative"));
    out.getFailCreateManaged = reinterpret_cast<decltype(out.getFailCreateManaged)>(load("MockGetFailCreateManaged"));
    out.getCustomRtManaged = reinterpret_cast<decltype(out.getCustomRtManaged)>(load("MockGetCustomRtManaged"));
    out.getDestroyedRtManaged = reinterpret_cast<decltype(out.getDestroyedRtManaged)>(load("MockGetDestroyedRtManaged"));
    out.getTexture2DManaged = reinterpret_cast<decltype(out.getTexture2DManaged)>(load("MockGetTexture2DManaged"));
    out.getCameraManaged = reinterpret_cast<decltype(out.getCameraManaged)>(load("MockGetCameraManaged"));
    out.getPlainManaged = reinterpret_cast<decltype(out.getPlainManaged)>(load("MockGetPlainManaged"));
    out.getLeftEyeSuppressWarnings = reinterpret_cast<decltype(out.getLeftEyeSuppressWarnings)>(load("MockGetLeftEyeSuppressWarnings"));
    out.getRightEyeCreateCalls = reinterpret_cast<decltype(out.getRightEyeCreateCalls)>(load("MockGetRightEyeCreateCalls"));
    out.getLeftEyeReleaseCalls = reinterpret_cast<decltype(out.getLeftEyeReleaseCalls)>(load("MockGetLeftEyeReleaseCalls"));
    return out.resetState && out.getIcallCount && out.getLeftEyeManaged && out.getLeftEyeNative &&
           out.getRightEyeManaged && out.getRightEyeNative && out.getFailCreateManaged &&
           out.getCustomRtManaged && out.getDestroyedRtManaged && out.getTexture2DManaged &&
           out.getCameraManaged && out.getPlainManaged && out.getLeftEyeSuppressWarnings &&
           out.getRightEyeCreateCalls && out.getLeftEyeReleaseCalls;
}

int RunAbiSuite(const char* dllName, Il2CppRenderTextureAbiMode expectedAbi) {
    HMODULE mod = LoadLibraryA(dllName);
    if (!mod) {
        std::fprintf(stderr, "Failed to load %s (err=%lu)\n", dllName, GetLastError());
        return 1;
    }

    MockExports mock{};
    if (!LoadMockExports(mod, mock)) {
        FreeLibrary(mod);
        return 2;
    }

    // --- 1. Full resolution, inspection, lifecycle, native ptr extraction, and steady-state zero-alloc ---
    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) {
        FreeLibrary(mod);
        return 3;
    }

    Il2CppRenderTextureBridge bridge;
    if (bridge.Initialize(api) != Il2CppRuntimeStatus::Ok) {
        FreeLibrary(mod);
        return 4;
    }
    if (!bridge.IsInitialized() || bridge.AbiMode() != expectedAbi) return 5;
    if (!bridge.SupportsDimensions() || !bridge.SupportsFormat() ||
        !bridge.SupportsLifecycle() || !bridge.SupportsNativeTextureExtraction()) return 6;

    const auto& diag = bridge.Diagnostics();
    if (!diag.initialized || !diag.hasResolveIcallExport || !diag.hasRenderTextureClass ||
        !diag.hasTextureClass || !diag.hasCachedPtrOffset) return 7;
    if (diag.resolvedIcallCount != 12u || diag.missingIcallCount != 1u) return 8; // get_graphicsFormat intentionally absent when GetColorFormat exists

    const Il2CppRenderTextureHandle leftHandle{
        static_cast<Il2CppObject*>(mock.getLeftEyeManaged()), nullptr
    };
    const Il2CppRenderTextureHandle rightHandle{
        static_cast<Il2CppObject*>(mock.getRightEyeManaged()), nullptr
    };
    const Il2CppRenderTextureHandle customHandle{
        static_cast<Il2CppObject*>(mock.getCustomRtManaged()), nullptr
    };
    const Il2CppRenderTextureHandle tex2dHandle{
        static_cast<Il2CppObject*>(mock.getTexture2DManaged()), nullptr
    };

    Il2CppRenderTextureInfo info{};
    if (bridge.Inspect(leftHandle, &info) != Il2CppRuntimeStatus::Ok) return 9;
    if (!info.HasValidDimensions() || info.width != 2048 || info.height != 2048) return 10;
    if (!info.hasGraphicsFormat || info.graphicsFormat != 8 || mock.getLeftEyeSuppressWarnings() != 1u) return 11;
    if (!info.hasLegacyFormat || info.legacyFormat != 0) return 12;
    if (!info.hasDepthStencilFormat || info.depthStencilFormat != 94) return 13;
    if (!info.hasAntiAliasing || info.antiAliasing != 1) return 14;
    if (!info.hasSrgb || !info.srgb) return 15;
    if (!info.hasIsCreated || !info.isCreated) return 16;
    if (!info.hasNativeTexturePtr || info.nativeTexturePtr != reinterpret_cast<void*>(0x00001000D3D12001ull)) return 17;
    if (!info.hasNativeDepthBufferPtr || info.nativeDepthBufferPtr != reinterpret_cast<void*>(0x00001000D3D12D01ull)) return 18;
    if (info.nativeObjectPtr != mock.getLeftEyeNative()) return 19;

    // Subclass of RenderTexture (CustomRenderTexture) must pass validation.
    if (bridge.Inspect(customHandle, &info) != Il2CppRuntimeStatus::Ok) return 20;
    if (info.width != 512 || info.height != 512 || info.graphicsFormat != 48 ||
        info.nativeTexturePtr != reinterpret_cast<void*>(0x00001000D3D12003ull)) return 21;

    // Right eye starts uncreated -> GetNativeTexturePtr returns Ok with nullptr;
    // EnsureCreatedAndGetNativeTexturePtr calls Create() and returns the GPU texture pointer.
    void* rightGpuPtr = reinterpret_cast<void*>(0x1);
    if (bridge.GetNativeTexturePtr(rightHandle, &rightGpuPtr) != Il2CppRuntimeStatus::Ok || rightGpuPtr != nullptr) return 22;

    bool createdNow = false;
    if (bridge.EnsureCreatedAndGetNativeTexturePtr(rightHandle, &rightGpuPtr, &createdNow) != Il2CppRuntimeStatus::Ok) return 23;
    if (!createdNow || rightGpuPtr != reinterpret_cast<void*>(0x00001000D3D12002ull) || mock.getRightEyeCreateCalls() != 1u) return 24;

    // Second EnsureCreatedAndGetNativeTexturePtr must NOT call Create() again.
    createdNow = true;
    if (bridge.EnsureCreatedAndGetNativeTexturePtr(rightHandle, &rightGpuPtr, &createdNow) != Il2CppRuntimeStatus::Ok) return 25;
    if (createdNow || mock.getRightEyeCreateCalls() != 1u) return 26;

    // Failing Create() must return NotFound and leave outNativeTexturePtr == nullptr.
    const Il2CppRenderTextureHandle failCreateHandle{
        static_cast<Il2CppObject*>(mock.getFailCreateManaged()), nullptr
    };
    void* failPtr = reinterpret_cast<void*>(0x1234);
    createdNow = true;
    if (bridge.EnsureCreatedAndGetNativeTexturePtr(failCreateHandle, &failPtr, &createdNow) != Il2CppRuntimeStatus::NotFound) return 27;
    if (failPtr != nullptr || createdNow) return 28;

    // Release + IsCreated + Create roundtrip on left eye.
    if (bridge.Release(leftHandle) != Il2CppRuntimeStatus::Ok || mock.getLeftEyeReleaseCalls() != 1u) return 29;
    bool isCreated = true;
    if (bridge.IsCreated(leftHandle, &isCreated) != Il2CppRuntimeStatus::Ok || isCreated) return 30;
    bool didCreate = false;
    if (bridge.Create(leftHandle, &didCreate) != Il2CppRuntimeStatus::Ok || !didCreate) return 31;
    if (bridge.IsCreated(leftHandle, &isCreated) != Il2CppRuntimeStatus::Ok || !isCreated) return 32;

    // Texture2D is a UnityEngine.Texture (valid for GetNativeTexturePtr) but NOT a RenderTexture.
    void* tex2dPtr = nullptr;
    if (bridge.GetNativeTexturePtr(tex2dHandle, &tex2dPtr) != Il2CppRuntimeStatus::Ok ||
        tex2dPtr != reinterpret_cast<void*>(0x00001000D3D11004ull)) return 33;
    int32_t dummyW = 99;
    if (bridge.GetWidth(tex2dHandle, &dummyW) != Il2CppRuntimeStatus::NotUnityObject || dummyW != 0) return 34;
    if (bridge.Inspect(tex2dHandle, &info) != Il2CppRuntimeStatus::NotUnityObject) return 35;

    // Native-pointer-only handles must be rejected fail-closed on BOTH Direct 2018-2023 and
    // Marshalled 6000 ABIs so unvalidated pointers never reach icalls.
    const Il2CppRenderTextureHandle nativeOnlyHandle{nullptr, mock.getLeftEyeNative()};
    int32_t w = 0, h = 0;
    const uint32_t icallCountBeforeNativeOnly = mock.getIcallCount();
    if (bridge.GetDimensions(nativeOnlyHandle, &w, &h) != Il2CppRuntimeStatus::InvalidArgument || w != 0 || h != 0) {
        return 36;
    }
    if (bridge.Release(nativeOnlyHandle) != Il2CppRuntimeStatus::InvalidArgument) return 36;
    if (mock.getIcallCount() != icallCountBeforeNativeOnly) return 37;

    // Matching (managedObject, nativePtr) pair succeeds on both ABIs.
    const Il2CppRenderTextureHandle matchedPair{
        static_cast<Il2CppObject*>(mock.getLeftEyeManaged()),
        mock.getLeftEyeNative()
    };
    if (bridge.GetDimensions(matchedPair, &w, &h) != Il2CppRuntimeStatus::Ok || w != 2048 || h != 2048) return 37;

    // Mismatched (managedObject, nativePtr) pair must fail closed.
    const Il2CppRenderTextureHandle mismatchedPair{
        static_cast<Il2CppObject*>(mock.getLeftEyeManaged()),
        mock.getRightEyeNative()
    };
    if (bridge.GetDimensions(mismatchedPair, &w, &h) != Il2CppRuntimeStatus::InvalidArgument) return 38;

    // --- 2. Wrong-type, destroyed, empty, and unreadable PAGE_NOACCESS objects ---
    const Il2CppRenderTextureHandle emptyHandle{};
    if (bridge.ValidateRenderTexture(emptyHandle) != Il2CppRuntimeStatus::InvalidArgument) return 40;

    const Il2CppRenderTextureHandle destroyedHandle{
        static_cast<Il2CppObject*>(mock.getDestroyedRtManaged()), nullptr
    };
    if (bridge.ValidateRenderTexture(destroyedHandle) != Il2CppRuntimeStatus::DestroyedObject) return 41;
    if (bridge.GetNativeTexturePtr(destroyedHandle, &tex2dPtr) != Il2CppRuntimeStatus::DestroyedObject) return 42;

    const Il2CppRenderTextureHandle cameraHandle{
        static_cast<Il2CppObject*>(mock.getCameraManaged()), nullptr
    };
    if (bridge.ValidateRenderTexture(cameraHandle) != Il2CppRuntimeStatus::NotUnityObject) return 43;
    if (bridge.GetNativeTexturePtr(cameraHandle, &tex2dPtr) != Il2CppRuntimeStatus::NotUnityObject) return 44;

    const Il2CppRenderTextureHandle plainHandle{
        static_cast<Il2CppObject*>(mock.getPlainManaged()), nullptr
    };
    if (bridge.ValidateRenderTexture(plainHandle) != Il2CppRuntimeStatus::NotUnityObject) return 45;

    void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccessPage) return 46;
    const uint32_t icallCountBeforeNoAccess = mock.getIcallCount();
    const Il2CppRenderTextureHandle unreadableManagedHandle{static_cast<Il2CppObject*>(noAccessPage), nullptr};
    const Il2CppRuntimeStatus faultStatus = bridge.Inspect(unreadableManagedHandle, &info);

    // Native-only PAGE_NOACCESS pointer must fail closed before invoking any icall (on both 2018-2023 and 6000).
    const Il2CppRenderTextureHandle unreadableNativeOnlyHandle{nullptr, noAccessPage};
    bool createdOut = true;
    void* nativePtrOut = reinterpret_cast<void*>(0x1);
    const Il2CppRuntimeStatus createNoAccessStatus = bridge.Create(unreadableNativeOnlyHandle, &createdOut);
    const Il2CppRuntimeStatus releaseNoAccessStatus = bridge.Release(unreadableNativeOnlyHandle);
    const Il2CppRuntimeStatus dimNoAccessStatus = bridge.GetDimensions(unreadableNativeOnlyHandle, &w, &h);
    const Il2CppRuntimeStatus ptrNoAccessStatus = bridge.GetNativeTexturePtr(unreadableNativeOnlyHandle, &nativePtrOut);
    const uint32_t icallCountAfterNoAccess = mock.getIcallCount();
    VirtualFree(noAccessPage, 0u, MEM_RELEASE);
    if (faultStatus != Il2CppRuntimeStatus::ReadFault) return 47;
    if (createNoAccessStatus != Il2CppRuntimeStatus::InvalidArgument || createdOut) return 48;
    if (releaseNoAccessStatus != Il2CppRuntimeStatus::InvalidArgument) return 48;
    if (dimNoAccessStatus != Il2CppRuntimeStatus::InvalidArgument || w != 0 || h != 0) return 48;
    if (ptrNoAccessStatus != Il2CppRuntimeStatus::InvalidArgument || nativePtrOut != nullptr) return 48;
    if (icallCountAfterNoAccess != icallCountBeforeNoAccess) return 48;

    // --- 3. Zero steady-state heap allocation verification ---
    // First prove our global operator new hook is active under /MD.
    g_allocationCount.store(0u, std::memory_order_relaxed);
    g_trackAllocations.store(true, std::memory_order_release);
    int* probeAlloc = new int(42);
    delete probeAlloc;
    g_trackAllocations.store(false, std::memory_order_release);
    if (g_allocationCount.load(std::memory_order_acquire) == 0u) {
        std::fprintf(stderr, "%s operator new probe did not fire\n", dllName);
        return 49;
    }

    g_allocationCount.store(0u, std::memory_order_relaxed);
    g_trackAllocations.store(true, std::memory_order_release);
    for (int i = 0; i < 1000; ++i) {
        if (bridge.Inspect(leftHandle, &info) != Il2CppRuntimeStatus::Ok) {
            g_trackAllocations.store(false, std::memory_order_release);
            return 50;
        }
        void* gpuPtr = nullptr;
        if (bridge.GetNativeTexturePtr(leftHandle, &gpuPtr) != Il2CppRuntimeStatus::Ok || !gpuPtr) {
            g_trackAllocations.store(false, std::memory_order_release);
            return 51;
        }
        int32_t rw = 0, rh = 0, gf = 0;
        if (bridge.GetDimensions(leftHandle, &rw, &rh) != Il2CppRuntimeStatus::Ok ||
            bridge.GetGraphicsFormat(leftHandle, &gf) != Il2CppRuntimeStatus::Ok) {
            g_trackAllocations.store(false, std::memory_order_release);
            return 52;
        }
    }
    g_trackAllocations.store(false, std::memory_order_release);
    if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
        std::fprintf(stderr, "%s steady-state allocated %llu times\n",
                     dllName, static_cast<unsigned long long>(g_allocationCount.load()));
        return 53;
    }

    // --- 4. Alternate icall resolution (Texture::GetDataWidth/Height + get_graphicsFormat + RenderTexture::GetNativeTexturePtr) ---
    mock.resetState(kStripPrimaryWidthHeight | kStripColorFormat | kStripPrimaryNativePtr);
    Il2CppRenderTextureBridge altBridge;
    if (altBridge.Initialize(api) != Il2CppRuntimeStatus::Ok) return 60;
    const auto& altDiag = altBridge.Diagnostics();
    const auto expectedAltSource = (expectedAbi == Il2CppRenderTextureAbiMode::Marshalled6000)
        ? Il2CppRenderTextureIcallSource::MarshalledAlternate
        : Il2CppRenderTextureIcallSource::DirectAlternate;
    if (altDiag.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetWidth)] != expectedAltSource ||
        altDiag.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetHeight)] != expectedAltSource ||
        altDiag.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetNativeTexturePtr)] != expectedAltSource) return 61;
    if (altDiag.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetColorFormat)] != Il2CppRenderTextureIcallSource::Missing ||
        altDiag.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetGraphicsFormat)] == Il2CppRenderTextureIcallSource::Missing) return 62;
    int32_t altGf = 0;
    if (altBridge.GetDimensions(leftHandle, &w, &h) != Il2CppRuntimeStatus::Ok || w != 2048 || h != 2048) return 63;
    if (altBridge.GetGraphicsFormat(leftHandle, &altGf) != Il2CppRuntimeStatus::Ok || altGf != 8) return 64;
    // When GetNativeTexturePtr resolved from the RenderTexture-only alternate, RenderTexture works and Texture2D fails closed.
    void* altPtr = nullptr;
    if (altBridge.GetNativeTexturePtr(leftHandle, &altPtr) != Il2CppRuntimeStatus::Ok ||
        altPtr != reinterpret_cast<void*>(0x00001000D3D12001ull)) return 65;
    if (altBridge.GetNativeTexturePtr(tex2dHandle, &altPtr) != Il2CppRuntimeStatus::NotUnityObject ||
        altPtr != nullptr) return 66;

    // --- 5. Partial stripping: fail-closed on stripped icalls while keeping resolved ones ---
    mock.resetState(kStripNativePtr | kStripFormat);
    Il2CppRenderTextureBridge partialBridge;
    if (partialBridge.Initialize(api) != Il2CppRuntimeStatus::Ok) return 70;
    if (partialBridge.SupportsNativeTextureExtraction() || partialBridge.SupportsFormat()) return 71;
    if (!partialBridge.SupportsDimensions() || !partialBridge.SupportsLifecycle()) return 72;
    void* strippedPtr = reinterpret_cast<void*>(0xDEAD);
    if (partialBridge.GetNativeTexturePtr(leftHandle, &strippedPtr) != Il2CppRuntimeStatus::MissingExport ||
        strippedPtr != nullptr) return 73;
    int32_t strippedFmt = 99;
    if (partialBridge.GetGraphicsFormat(leftHandle, &strippedFmt) != Il2CppRuntimeStatus::MissingExport ||
        strippedFmt != 0) return 74;
    if (partialBridge.Inspect(leftHandle, &info) != Il2CppRuntimeStatus::Ok) return 75;
    if (!info.hasWidth || !info.hasHeight || info.hasGraphicsFormat || info.hasNativeTexturePtr) return 76;

    // Stripping all getters while leaving Create/Release: Inspect must fail closed with MissingExport.
    mock.resetState(kStripAllGetters);
    Il2CppRenderTextureBridge writeOnlyBridge;
    if (writeOnlyBridge.Initialize(api) != Il2CppRuntimeStatus::Ok) return 77;
    if (writeOnlyBridge.Inspect(leftHandle, &info) != Il2CppRuntimeStatus::MissingExport) return 78;

    // --- 6. Complete stripping: Initialize fails closed with MissingExport and retains diagnostics ---
    mock.resetState(kStripAll);
    Il2CppRenderTextureBridge strippedBridge;
    if (strippedBridge.Initialize(api) != Il2CppRuntimeStatus::MissingExport) return 80;
    if (strippedBridge.IsInitialized() || strippedBridge.AbiMode() != Il2CppRenderTextureAbiMode::Unknown) return 81;
    if (!strippedBridge.Diagnostics().hasResolveIcallExport ||
        strippedBridge.Diagnostics().resolvedIcallCount != 0u ||
        strippedBridge.Diagnostics().missingIcallCount != Il2CppRenderTextureDiagnostics::kSlotCount) return 82;
    if (strippedBridge.GetWidth(leftHandle, &w) != Il2CppRuntimeStatus::NotInitialized) return 83;

    // --- 7. Missing RenderTexture class: fails closed on managed RenderTexture validation ---
    mock.resetState(kHideRenderTextureClass);
    Il2CppRenderTextureBridge noRtClassBridge;
    if (noRtClassBridge.Initialize(api) != Il2CppRuntimeStatus::Ok) return 85;
    if (noRtClassBridge.Diagnostics().hasRenderTextureClass) return 86;
    if (noRtClassBridge.ValidateRenderTexture(leftHandle) != Il2CppRuntimeStatus::NotUnityObject) return 87;
    // Texture class still resolved, so GetNativeTexturePtr on Texture still succeeds.
    if (noRtClassBridge.GetNativeTexturePtr(leftHandle, &tex2dPtr) != Il2CppRuntimeStatus::Ok) return 88;

    // Missing BOTH Texture and RenderTexture classes: fails closed even on GetNativeTexturePtr.
    mock.resetState(kHideRenderTextureClass | kHideTextureClass);
    Il2CppRenderTextureBridge noClassesBridge;
    if (noClassesBridge.Initialize(api) != Il2CppRuntimeStatus::Ok) return 89;
    if (noClassesBridge.GetNativeTexturePtr(leftHandle, &tex2dPtr) != Il2CppRuntimeStatus::NotUnityObject) return 90;

    FreeLibrary(mod);
    return 0;
}

int TestUninitializedBridge() {
    Il2CppRenderTextureBridge bridge;
    Il2CppRuntimeApi uninitApi;
    if (bridge.Initialize(uninitApi) != Il2CppRuntimeStatus::NotInitialized) return 100;
    Il2CppRenderTextureHandle dummy{};
    int32_t v = 1;
    if (bridge.GetWidth(dummy, &v) != Il2CppRuntimeStatus::NotInitialized || v != 0) return 101;
    if (bridge.GetWidth(dummy, nullptr) != Il2CppRuntimeStatus::InvalidArgument) return 102;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitializedBridge()) {
        std::fprintf(stderr, "TestUninitializedBridge failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppRenderTexture2021.dll", Il2CppRenderTextureAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppRenderTexture6000.dll", Il2CppRenderTextureAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppRenderTextureBridge contract tests passed (Direct 2018-2023 + Marshalled 6000)\n");
    return 0;
}
