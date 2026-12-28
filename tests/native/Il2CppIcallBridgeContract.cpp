#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "../../src/Il2CppIcallBridge.h"

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <thread>

#define CHECK(expr)                                                                                 \
    do {                                                                                            \
        if (!(expr)) {                                                                              \
            std::fprintf(stderr, "CHECK failed at %s:%d: %s\n", __FILE__, __LINE__, #expr);        \
            std::exit(1);                                                                           \
        }                                                                                           \
    } while (0)

namespace {

using ConfigureFakeFn = void(__cdecl*)(const char*, uint32_t);
using GetPtrFn = void* (__cdecl*)();
using GetIntFn = int32_t(__cdecl*)();

struct FakeManagedWrapper {
    void* nativePtr;
};

struct MarshallContext {
    FakeManagedWrapper* camWrapper;
    FakeManagedWrapper* trWrapper;
    FakeManagedWrapper* rtWrapper;
    int unmarshallCalls;
    int marshalCalls;
};

void* __cdecl TestUnmarshall(void* managedObj, void* user) {
    auto* ctx = static_cast<MarshallContext*>(user);
    ++ctx->unmarshallCalls;
    return static_cast<FakeManagedWrapper*>(managedObj)->nativePtr;
}

void* __cdecl TestMarshal(void* nativeObj, void* user) {
    auto* ctx = static_cast<MarshallContext*>(user);
    ++ctx->marshalCalls;
    if (ctx->camWrapper && nativeObj == ctx->camWrapper->nativePtr) return ctx->camWrapper;
    if (ctx->trWrapper && nativeObj == ctx->trWrapper->nativePtr) return ctx->trWrapper;
    if (ctx->rtWrapper && nativeObj == ctx->rtWrapper->nativePtr) return ctx->rtWrapper;
    return nullptr;
}

struct FallbackState {
    int renderFallbackCalls;
    int fovFallbackCalls;
    float fallbackFov;
};

Il2CppStatus __cdecl FallbackCameraRender(void* user, void* camera) {
    if (!camera) return Il2CppInvalidArgument;
    ++static_cast<FallbackState*>(user)->renderFallbackCalls;
    return Il2CppOk;
}

Il2CppStatus __cdecl FallbackCameraGetFov(void* user, void* camera, float* outFov) {
    if (!camera || !outFov) return Il2CppInvalidArgument;
    auto* st = static_cast<FallbackState*>(user);
    ++st->fovFallbackCalls;
    *outFov = st->fallbackFov;
    return Il2CppOk;
}

void TestVersionParsingAndClassification() {
    Il2CppUnityVersion v{};
    CHECK(ugevr::ParseUnityVersion("2019.4.31f1", &v));
    CHECK(v.major == 2019 && v.minor == 4 && v.patch == 31 && v.releaseType == 'f' && v.build == 1);
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity2018To2023);

    CHECK(ugevr::ParseUnityVersion("2021.3.16f1c1", &v));
    CHECK(v.major == 2021 && v.build == 1);
    CHECK(!ugevr::ParseUnityVersion("2021.3.16f1c", &v));
    CHECK(ugevr::ParseUnityVersion("2018.2.0f2", &v));
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity2018To2023);

    CHECK(ugevr::ParseUnityVersion("2018.1.9f2", &v));
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnsupported);

    CHECK(ugevr::ParseUnityVersion("2017.4.40f1", &v));
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnsupported);

    CHECK(ugevr::ParseUnityVersion("2023.2.20p3", &v));
    CHECK(v.releaseType == 'p' && v.build == 3);
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity2018To2023);

    CHECK(ugevr::ParseUnityVersion("6000.0.23f1", &v));
    CHECK(v.major == 6000 && v.minor == 0 && v.patch == 23);
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity6000Marshalled);

    CHECK(ugevr::ParseUnityVersion("6000.1.0b4", &v));
    CHECK(v.releaseType == 'b' && v.build == 4);
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity6000Marshalled);

    CHECK(ugevr::ParseUnityVersion("2022.3.50.1234", &v));
    CHECK(v.major == 2022 && v.minor == 3 && v.patch == 50 && v.build == 1234 && v.releaseType == 0);
    CHECK(ugevr::ClassifyUnityIcallAbi(v) == Il2CppAbiUnity2018To2023);

    CHECK(!ugevr::ParseUnityVersion(nullptr, &v));
    CHECK(!ugevr::ParseUnityVersion("", &v));
    CHECK(!ugevr::ParseUnityVersion("2019.4", &v));
    CHECK(!ugevr::ParseUnityVersion("2019.4.31x1", &v));
    CHECK(!ugevr::ParseUnityVersion("2019.4.31f1 trailing", &v));
    CHECK(!ugevr::ParseUnityVersion(" 2019.4.31f1", &v));
    CHECK(!ugevr::ParseUnityVersion("9999999.0.0f1", &v));
    CHECK(!ugevr::ParseUnityVersion("2019.4.31f1234567890123456789012345", &v));
    std::puts("PASS version parsing and ABI classification");
}

void TestUnity2019DirectAndAlternate(HMODULE fakeMod) {
    auto configure = reinterpret_cast<ConfigureFakeFn>(GetProcAddress(fakeMod, "FakeGameAssemblyConfigure"));
    auto getCam = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetCamera"));
    auto getTr = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetTransform"));
    auto getRt = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetRenderTexture"));
    auto getRenderCount = reinterpret_cast<GetIntFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetRenderCount"));
    CHECK(configure && getCam && getTr && getRt && getRenderCount);

    // 1. Unsupported Unity 2017.4 must fail closed.
    configure("2017.4.40f1", 0);
    ugevr::Il2CppIcallBridge refused;
    CHECK(refused.BindFromModule(fakeMod) == Il2CppUnsupportedUnityVersion);
    void* dummy = nullptr;
    CHECK(refused.CameraGetMain(&dummy) == Il2CppNotBound);

    // 2. Unity 2019.4.31f1 full icall resolution via GameAssembly module.
    configure("2019.4.31f1", 0);
    ugevr::Il2CppIcallBridge bridge;
    CHECK(bridge.BindFromModule(fakeMod) == Il2CppOk);
    CHECK(bridge.BindFromModule(fakeMod) == Il2CppAlreadyBound);

    Il2CppBridgeDiagnostics diag{};
    CHECK(bridge.ReadDiagnostics(&diag) == Il2CppOk);
    CHECK(diag.bound == 1 && diag.drained == 0);
    CHECK(diag.abiTier == Il2CppAbiUnity2018To2023);
    CHECK(std::strcmp(diag.unityVersion.raw, "2019.4.31f1") == 0);
    CHECK(diag.missingCount == 0 && diag.directIcallCount == Il2CppSymCount);
    CHECK((diag.capabilities & Il2CppCapCoreStereo) == Il2CppCapCoreStereo);
    CHECK((diag.capabilities & Il2CppCapCameraLocalPose) == Il2CppCapCameraLocalPose);
    CHECK((diag.capabilities & Il2CppCapCameraDiscovery) == Il2CppCapCameraDiscovery);

    void* mainCam = nullptr;
    CHECK(bridge.CameraGetMain(&mainCam) == Il2CppOk && mainCam == getCam());
    void* tr = nullptr;
    CHECK(bridge.ComponentGetTransform(mainCam, &tr) == Il2CppOk && tr == getTr());

    Il2CppVec3 pos{};
    CHECK(bridge.TransformGetPosition(tr, &pos) == Il2CppOk);
    CHECK(pos.x == 1.0f && pos.y == 2.0f && pos.z == 3.0f);
    Il2CppVec3 nextPos{4.5f, -1.25f, 9.0f};
    CHECK(bridge.TransformSetPosition(tr, &nextPos) == Il2CppOk);
    CHECK(bridge.TransformGetPosition(tr, &pos) == Il2CppOk && pos.x == 4.5f && pos.y == -1.25f && pos.z == 9.0f);

    // Finite / unit quaternion / FOV validation guards
    Il2CppVec3 nanPos{std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f};
    CHECK(bridge.TransformSetPosition(tr, &nanPos) == Il2CppInvalidValue);
    Il2CppQuat badQuat{0.0f, 0.0f, 0.0f, 0.0f};
    CHECK(bridge.TransformSetRotation(tr, &badQuat) == Il2CppInvalidValue);
    Il2CppQuat validQuat{0.0f, 0.70710678f, 0.0f, 0.70710678f};
    CHECK(bridge.TransformSetRotation(tr, &validQuat) == Il2CppOk);
    Il2CppQuat readQuat{};
    CHECK(bridge.TransformGetRotation(tr, &readQuat) == Il2CppOk && std::abs(readQuat.y - validQuat.y) < 1e-6f);

    CHECK(bridge.CameraSetFieldOfView(mainCam, 0.0f) == Il2CppInvalidValue);
    CHECK(bridge.CameraSetFieldOfView(mainCam, 180.0f) == Il2CppInvalidValue);
    CHECK(bridge.CameraSetFieldOfView(mainCam, 95.0f) == Il2CppOk);
    float fov = 0.0f;
    CHECK(bridge.CameraGetFieldOfView(mainCam, &fov) == Il2CppOk && fov == 95.0f);

    Il2CppRect badRect{0.0f, 0.0f, -1.0f, 1.0f};
    CHECK(bridge.CameraSetRect(mainCam, &badRect) == Il2CppInvalidValue);

    Il2CppMat4 proj{};
    for (int i = 0; i < 16; ++i) proj.m[i] = static_cast<float>(i + 1);
    CHECK(bridge.CameraSetProjectionMatrix(mainCam, &proj) == Il2CppOk);
    Il2CppMat4 readProj{};
    readProj.m[15] = std::numeric_limits<float>::quiet_NaN();
    CHECK(bridge.CameraSetProjectionMatrix(mainCam, &readProj) == Il2CppInvalidValue);
    CHECK(bridge.CameraGetProjectionMatrix(mainCam, &readProj) == Il2CppOk && readProj.m[15] == 16.0f);
    CHECK(bridge.CameraResetProjectionMatrix(mainCam) == Il2CppOk);
    CHECK(bridge.CameraGetProjectionMatrix(mainCam, &readProj) == Il2CppOk && readProj.m[0] == 1.0f && readProj.m[15] == 1.0f && readProj.m[1] == 0.0f);

    uint8_t enabled = 0;
    CHECK(bridge.BehaviourSetEnabled(mainCam, 42) == Il2CppOk);
    CHECK(bridge.BehaviourGetEnabled(mainCam, &enabled) == Il2CppOk && enabled == 1);
    CHECK(bridge.BehaviourSetEnabled(mainCam, 0) == Il2CppOk);
    CHECK(bridge.BehaviourGetEnabled(mainCam, &enabled) == Il2CppOk && enabled == 0);
    CHECK(bridge.BehaviourSetEnabled(mainCam, 1) == Il2CppOk);
    int32_t mask = 0;
    CHECK(bridge.CameraSetCullingMask(mainCam, -17) == Il2CppOk);
    CHECK(bridge.CameraGetCullingMask(mainCam, &mask) == Il2CppOk && mask == -17);

    // RenderTexture operations
    void* rt = getRt();
    CHECK(bridge.CameraSetTargetTexture(mainCam, rt) == Il2CppOk);
    void* boundRt = nullptr;
    CHECK(bridge.CameraGetTargetTexture(mainCam, &boundRt) == Il2CppOk && boundRt == rt);
    CHECK(bridge.CameraRender(mainCam) == Il2CppOk && getRenderCount() == 1);
    CHECK(bridge.CameraSetTargetTexture(mainCam, nullptr) == Il2CppOk);
    CHECK(bridge.CameraGetTargetTexture(mainCam, &boundRt) == Il2CppOk && boundRt == nullptr);

    void* nativeTex = nullptr;
    int32_t w = 0, h = 0;
    uint8_t created = 0;
    CHECK(bridge.RenderTextureIsCreated(rt, &created) == Il2CppOk && created == 1);
    CHECK(bridge.TextureGetNativeTexturePtr(rt, &nativeTex) == Il2CppOk && nativeTex == reinterpret_cast<void*>(0x12345678ULL));
    CHECK(bridge.TextureGetWidth(rt, &w) == Il2CppOk && w == 1920);
    CHECK(bridge.TextureGetHeight(rt, &h) == Il2CppOk && h == 1080);
    CHECK(bridge.RenderTextureRelease(rt) == Il2CppOk);
    CHECK(bridge.RenderTextureIsCreated(rt, &created) == Il2CppOk && created == 0);
    CHECK(bridge.RenderTextureCreate(rt, &created) == Il2CppOk && created == 1);

    // Off-thread refusal
    std::thread worker([&] {
        void* c = nullptr;
        CHECK(bridge.CameraGetMain(&c) == Il2CppWrongThread);
        // A wrong-thread call must fail before validating pointers or changing outputs.
        c = mainCam;
        CHECK(bridge.ComponentGetTransform(mainCam, &c) == Il2CppWrongThread && c == mainCam);
        CHECK(bridge.BehaviourGetEnabled(nullptr, nullptr) == Il2CppWrongThread);
        CHECK(bridge.CameraSetProjectionMatrix(nullptr, nullptr) == Il2CppWrongThread);
        CHECK(bridge.Drain() == Il2CppWrongThread);
    });
    worker.join();

    // Irreversible drain
    CHECK(bridge.Drain() == Il2CppOk);
    CHECK(bridge.CameraGetMain(&mainCam) == Il2CppDrained);
    CHECK(bridge.BindFromModule(fakeMod) == Il2CppDrained);
    CHECK(bridge.ReadDiagnostics(&diag) == Il2CppOk && diag.drained == 1 && diag.bound == 0 && diag.capabilities == 0);

    // 3. Alternate icall names + stripped Camera::Render with fallback
    configure("2022.3.50f1", 1u | 2u);
    FallbackState fbState{0, 0, 77.5f};
    Il2CppFallbackTable fb{};
    fb.size = sizeof(Il2CppFallbackTable);
    fb.user = &fbState;
    fb.cameraRender = FallbackCameraRender;

    ugevr::Il2CppIcallBridge altBridge;
    CHECK(altBridge.BindFromModule(fakeMod, nullptr, &fb) == Il2CppOk);
    CHECK(altBridge.ReadDiagnostics(&diag) == Il2CppOk);
    CHECK(diag.alternateIcallCount == 3);
    CHECK(diag.fallbackCount == 1);
    CHECK(diag.missingCount == 0);
    CHECK(diag.sources[Il2CppSymTextureGetWidth] == Il2CppSourceAlternateIcall);
    CHECK(diag.sources[Il2CppSymTextureGetHeight] == Il2CppSourceAlternateIcall);
    CHECK(diag.sources[Il2CppSymTextureGetNativeTexturePtr] == Il2CppSourceAlternateIcall);
    CHECK(diag.sources[Il2CppSymCameraRender] == Il2CppSourceFallback);
    CHECK((diag.capabilities & Il2CppCapCoreStereo) == Il2CppCapCoreStereo);
    CHECK(altBridge.CameraRender(getCam()) == Il2CppOk && fbState.renderFallbackCalls == 1 && getRenderCount() == 0);
    CHECK(altBridge.TextureGetWidth(getRt(), &w) == Il2CppOk && w == 1920);
    CHECK(altBridge.Drain() == Il2CppOk);
    std::puts("PASS Unity 2019.4 / 2022.3 direct, alternate, fallback, validation, thread, and drain contracts");
}

void TestUnity6000MarshalledAbi(HMODULE fakeMod) {
    auto configure = reinterpret_cast<ConfigureFakeFn>(GetProcAddress(fakeMod, "FakeGameAssemblyConfigure"));
    auto getCam = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetCamera"));
    auto getTr = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetTransform"));
    auto getRt = reinterpret_cast<GetPtrFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetRenderTexture"));
    auto getRenderCount = reinterpret_cast<GetIntFn>(GetProcAddress(fakeMod, "FakeGameAssemblyGetRenderCount"));

    configure("6000.0.23f1", 4u);

    // Without marshalling callbacks: direct object icalls must NOT be bound; fallbacks still work safely.
    FallbackState fbState{0, 0, 82.0f};
    Il2CppFallbackTable fb{};
    fb.size = sizeof(Il2CppFallbackTable);
    fb.user = &fbState;
    fb.cameraGetFieldOfView = FallbackCameraGetFov;
    fb.componentGetTransform = [](void* user, void* managed, void** result) -> Il2CppStatus {
        CHECK(user && managed && !*result);
        *result = managed;
        return Il2CppOk;
    };

    ugevr::Il2CppIcallBridge noMarshall;
    CHECK(noMarshall.BindFromModule(fakeMod, "6000.0.23f1", &fb) == Il2CppOk);
    Il2CppBridgeDiagnostics diag{};
    CHECK(noMarshall.ReadDiagnostics(&diag) == Il2CppOk);
    CHECK(diag.abiTier == Il2CppAbiUnity6000Marshalled);
    CHECK(diag.marshalledIcallCount == 0);
    CHECK(diag.fallbackCount == 2);
    void* fallbackResult = getRt();
    CHECK(noMarshall.ComponentGetTransform(getCam(), &fallbackResult) == Il2CppOk && fallbackResult == getCam());
    CHECK(noMarshall.ComponentGetGameObject(getCam(), &fallbackResult) == Il2CppSymbolUnavailable && !fallbackResult);
    float fov = 0.0f;
    CHECK(noMarshall.CameraGetFieldOfView(getCam(), &fov) == Il2CppOk && fov == 82.0f && fbState.fovFallbackCalls == 1);
    void* mainCam = nullptr;
    CHECK(noMarshall.CameraGetMain(&mainCam) == Il2CppSymbolUnavailable);
    CHECK(noMarshall.Drain() == Il2CppOk);

    // With verified marshalling callbacks: full Unity 6000.x marshalled icall pipeline works.
    FakeManagedWrapper camWrap{getCam()};
    FakeManagedWrapper trWrap{getTr()};
    FakeManagedWrapper rtWrap{getRt()};
    FakeManagedWrapper destroyedWrap{nullptr};
    MarshallContext mctx{&camWrap, &trWrap, &rtWrap, 0, 0};

    ugevr::Il2CppIcallBridge unity6;
    CHECK(unity6.BindFromModule(fakeMod, "6000.0.23f1", nullptr, TestUnmarshall, TestMarshal, &mctx) == Il2CppOk);
    CHECK(unity6.ReadDiagnostics(&diag) == Il2CppOk);
    CHECK(diag.abiTier == Il2CppAbiUnity6000Marshalled);
    CHECK(diag.marshalledIcallCount == Il2CppSymCount - 1); // Application.get_unityVersion supplied via override
    CHECK((diag.capabilities & Il2CppCapCoreStereo) == Il2CppCapCoreStereo);

    CHECK(unity6.CameraGetMain(&mainCam) == Il2CppOk && mainCam == &camWrap);
    void* tr = nullptr;
    CHECK(unity6.ComponentGetTransform(mainCam, &tr) == Il2CppOk && tr == &trWrap);
    CHECK(unity6.CameraSetTargetTexture(mainCam, &rtWrap) == Il2CppOk);
    void* boundRt = nullptr;
    CHECK(unity6.CameraGetTargetTexture(mainCam, &boundRt) == Il2CppOk && boundRt == &rtWrap);
    // Only the Unity object above needs wrapping. A hardware handle stays opaque.
    const auto wraps = mctx.marshalCalls;
    void* gpu = nullptr;
    CHECK(unity6.TextureGetNativeTexturePtr(&rtWrap, &gpu) == Il2CppOk);
    CHECK(gpu == reinterpret_cast<void*>(0x12345678ULL) && mctx.marshalCalls == wraps);
    CHECK(unity6.TextureGetNativeTexturePtr(&destroyedWrap, &gpu) == Il2CppDestroyedObject && !gpu);
    CHECK(unity6.CameraSetTargetTexture(mainCam, nullptr) == Il2CppOk);
    CHECK(unity6.CameraGetTargetTexture(mainCam, &boundRt) == Il2CppOk && boundRt == nullptr);
    CHECK(unity6.CameraRender(mainCam) == Il2CppOk && getRenderCount() == 1);

    // Destroyed Unity object (m_CachedPtr == nullptr) must fail closed before invoking icall.
    Il2CppVec3 pos{};
    CHECK(unity6.TransformGetPosition(&destroyedWrap, &pos) == Il2CppDestroyedObject);
    tr = mainCam;
    CHECK(unity6.ComponentGetTransform(&destroyedWrap, &tr) == Il2CppDestroyedObject && !tr);
    fov = 71.0f;
    CHECK(unity6.CameraGetFieldOfView(&destroyedWrap, &fov) == Il2CppDestroyedObject && fov == 71.0f);
    CHECK(unity6.CameraSetFieldOfView(&destroyedWrap, 180.0f) == Il2CppInvalidValue);
    CHECK(unity6.CameraSetTargetTexture(mainCam, &destroyedWrap) == Il2CppDestroyedObject);
    CHECK(mctx.unmarshallCalls > 0 && mctx.marshalCalls > 0);
    CHECK(unity6.Drain() == Il2CppOk);
    std::puts("PASS Unity 6000.x marshalled ABI and destroyed-object refusal");
}

void TestDynamicBridgeDllExports(HMODULE fakeMod) {
    HMODULE bridgeDll = LoadLibraryW(L"UgevrIl2CppIcall.dll");
    CHECK(bridgeDll != nullptr);

    using BindModFn = Il2CppStatus(__cdecl*)(void*, const char*, const Il2CppFallbackTable*, Il2CppUnmarshallObjectFn, Il2CppMarshalObjectFn, void*);
    using DrainFn = Il2CppStatus(__cdecl*)();
    using DiagFn = Il2CppStatus(__cdecl*)(Il2CppBridgeDiagnostics*, uint32_t);
    using CamMainFn = Il2CppStatus(__cdecl*)(void**);
    using CamRenderFn = Il2CppStatus(__cdecl*)(void*);
    using CamGetCullFn = Il2CppStatus(__cdecl*)(void*, Il2CppMat4*);

    auto bindMod = reinterpret_cast<BindModFn>(GetProcAddress(bridgeDll, "UgevrIl2CppBindModule"));
    auto drain = reinterpret_cast<DrainFn>(GetProcAddress(bridgeDll, "UgevrIl2CppDrain"));
    auto readDiag = reinterpret_cast<DiagFn>(GetProcAddress(bridgeDll, "UgevrIl2CppReadDiagnostics"));
    auto camMain = reinterpret_cast<CamMainFn>(GetProcAddress(bridgeDll, "UgevrIl2CppCameraGetMain"));
    auto camRender = reinterpret_cast<CamRenderFn>(GetProcAddress(bridgeDll, "UgevrIl2CppCameraRender"));
    auto camGetCull = reinterpret_cast<CamGetCullFn>(GetProcAddress(bridgeDll, "UgevrIl2CppCameraGetCullingMatrix"));
    CHECK(bindMod && drain && readDiag && camMain && camRender && camGetCull);

    auto configure = reinterpret_cast<ConfigureFakeFn>(GetProcAddress(fakeMod, "FakeGameAssemblyConfigure"));
    configure("2020.3.48f1", 2u); // Strip Camera::Render to test re-entrant callback via fallback

    struct ReentrantCtx {
        DrainFn drainFn;
        CamGetCullFn getCullFn;
        DiagFn diagFn;
        bool verified;
    } rctx{drain, camGetCull, readDiag, false};

    auto reentrantRender = [](void* user, void* camera) -> Il2CppStatus {
        auto* ctx = static_cast<ReentrantCtx*>(user);
        Il2CppMat4 cull{};
        if (ctx->getCullFn(camera, &cull) != Il2CppOk) return Il2CppInvalidValue;
        Il2CppBridgeDiagnostics d{};
        if (ctx->diagFn(&d, sizeof(d)) != Il2CppOk || d.bound != 1) return Il2CppInvalidValue;
        // Drain mid-render must refuse with Il2CppBusy instead of deadlocking or tearing down state.
        if (ctx->drainFn() != Il2CppBusy) return Il2CppInvalidValue;
        ctx->verified = true;
        return Il2CppOk;
    };

    Il2CppFallbackTable fb{};
    fb.size = sizeof(Il2CppFallbackTable);
    fb.user = &rctx;
    fb.cameraRender = reentrantRender;

    CHECK(bindMod(fakeMod, nullptr, &fb, nullptr, nullptr, nullptr) == Il2CppOk);
    void* cam = nullptr;
    CHECK(camMain(&cam) == Il2CppOk && cam != nullptr);
    CHECK(camRender(cam) == Il2CppOk && rctx.verified);

    Il2CppBridgeDiagnostics diag{};
    CHECK(readDiag(&diag, sizeof(diag) - 1) == Il2CppAbiMismatch);
    CHECK(readDiag(&diag, sizeof(diag)) == Il2CppOk && diag.bound == 1 && diag.fallbackCount == 1);
    CHECK(drain() == Il2CppOk);
    FreeLibrary(bridgeDll);
    std::puts("PASS UgevrIl2CppIcall.dll C ABI exports and re-entrant render guard");
}

} // namespace

int main() {
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    std::setvbuf(stderr, nullptr, _IONBF, 0);

    TestVersionParsingAndClassification();

    HMODULE fakeMod = LoadLibraryW(L"FakeGameAssembly.dll");
    CHECK(fakeMod != nullptr);
    TestUnity2019DirectAndAlternate(fakeMod);
    TestUnity6000MarshalledAbi(fakeMod);
    TestDynamicBridgeDllExports(fakeMod);
    FreeLibrary(fakeMod);

    std::puts("ALL Il2CppIcallBridge native contract tests PASSED");
    return 0;
}
