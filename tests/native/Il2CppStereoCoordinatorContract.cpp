// Native contract tests for Il2CppStereoCoordinator composing Il2CppRuntimeApi,
// Il2CppCameraDiscovery, Il2CppTransformHierarchy, and Il2CppIcallBridge across
// Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs.
#include "../../src/Il2CppStereoCoordinator.h"

#include "AllocationProbe.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripCoreStereo = 1u << 0;
constexpr uint32_t kStripResetMatrices = 1u << 1;
constexpr uint32_t kStripRtLifecycle = 1u << 2;
constexpr uint32_t kDestroyCameraOnFirstRender = 1u << 3;
constexpr uint32_t kDestroyRightRtOnFirstRender = 1u << 4;
constexpr uint32_t kDestroyOriginalTargetOnFirstRender = 1u << 5;
constexpr uint32_t kDestroyCameraOnSecondRender = 1u << 6;
constexpr uint32_t kDestroyMainDuringLaterDiscovery = 1u << 7;

struct MockApi {
    HMODULE mod;
    void (*resetScene)(uint32_t) = Symbol<decltype(resetScene)>(mod, "MockResetScene");
    void* (*marshalNativeToManaged)(void*, void*) = Symbol<decltype(marshalNativeToManaged)>(mod, "MockMarshalNativeToManaged");
    void* (*getMainCamera)() = Symbol<decltype(getMainCamera)>(mod, "MockGetMainCamera");
    void* (*getLeftRt)() = Symbol<decltype(getLeftRt)>(mod, "MockGetLeftRt");
    void* (*getLeftRtAlias)() = Symbol<decltype(getLeftRtAlias)>(mod, "MockGetLeftRtAlias");
    void* (*getRightRt)() = Symbol<decltype(getRightRt)>(mod, "MockGetRightRt");
    void* (*getOrigRt)() = Symbol<decltype(getOrigRt)>(mod, "MockGetOrigRt");
    void* (*getFailCreateRt)() = Symbol<decltype(getFailCreateRt)>(mod, "MockGetFailCreateRt");
    void* (*getTexture2D)() = Symbol<decltype(getTexture2D)>(mod, "MockGetTexture2D");
    void* (*getPlainObject)() = Symbol<decltype(getPlainObject)>(mod, "MockGetPlainObject");
    void* (*getRigTransform)() = Symbol<decltype(getRigTransform)>(mod, "MockGetRigTransform");
    void (*setMainCameraOriginalTarget)(void*) = Symbol<decltype(setMainCameraOriginalTarget)>(mod, "MockSetMainCameraOriginalTarget");
    void (*setMainCameraExplicitMatrices)(const Il2CppMat4*, const Il2CppMat4*) = Symbol<decltype(setMainCameraExplicitMatrices)>(mod, "MockSetMainCameraExplicitMatrices");
    void (*moveMainCameraAndChangeFov)(float, float) = Symbol<decltype(moveMainCameraAndChangeFov)>(mod, "MockMoveMainCameraAndChangeFov");
    void (*moveRigRoot)(float, float, float) = Symbol<decltype(moveRigRoot)>(mod, "MockMoveRigRoot");
    uint8_t (*mainCameraIsExplicitView)() = Symbol<decltype(mainCameraIsExplicitView)>(mod, "MockMainCameraIsExplicitView");
    uint8_t (*mainCameraIsExplicitProj)() = Symbol<decltype(mainCameraIsExplicitProj)>(mod, "MockMainCameraIsExplicitProj");
    void* (*mainCameraCurrentTarget)() = Symbol<decltype(mainCameraCurrentTarget)>(mod, "MockMainCameraCurrentTarget");
    uint32_t (*mainCameraRenderCalls)() = Symbol<decltype(mainCameraRenderCalls)>(mod, "MockMainCameraRenderCalls");
    uint32_t (*mainCameraResetViewCalls)() = Symbol<decltype(mainCameraResetViewCalls)>(mod, "MockMainCameraResetViewCalls");
    uint32_t (*mainCameraResetProjCalls)() = Symbol<decltype(mainCameraResetProjCalls)>(mod, "MockMainCameraResetProjCalls");
    uint32_t (*rightRtCreateCalls)() = Symbol<decltype(rightRtCreateCalls)>(mod, "MockRightRtCreateCalls");
    uint32_t (*destroyedIcallCount)() = Symbol<decltype(destroyedIcallCount)>(mod, "MockDestroyedIcallCount");
    uint32_t (*totalIcallCount)() = Symbol<decltype(totalIcallCount)>(mod, "MockTotalIcallCount");
    void (*getMainCameraMatrices)(Il2CppMat4*, Il2CppMat4*) = Symbol<decltype(getMainCameraMatrices)>(mod, "MockGetMainCameraMatrices");
    void (*getRenderedEyeTarget)(uint32_t, void**, Il2CppMat4*, Il2CppMat4*) = Symbol<decltype(getRenderedEyeTarget)>(mod, "MockGetRenderedEyeTarget");
};

void* UnmarshallViaRuntimeApi(void* managedObj, void* user) {
    auto* api = static_cast<Il2CppRuntimeApi*>(user);
    void* nativePtr = nullptr;
    if (!api || !managedObj) return nullptr;
    if (api->TryReadCachedNativePtr(static_cast<Il2CppObject*>(managedObj), &nativePtr) != Il2CppRuntimeStatus::Ok) {
        return nullptr;
    }
    return nativePtr;
}

Il2CppMat4 MakeMat(float diag, float tx) {
    Il2CppMat4 m{};
    m.m[0] = diag;
    m.m[5] = diag;
    m.m[10] = -diag;
    m.m[15] = 1.0f;
    m.m[12] = tx;
    return m;
}

bool MatNear(const Il2CppMat4& a, const Il2CppMat4& b, float eps = 1e-4f) {
    for (int i = 0; i < 16; ++i) {
        if (std::fabs(a.m[i] - b.m[i]) > eps) return false;
    }
    return true;
}

Il2CppStereoFrameRequest MakeBaseRequest(const MockApi& mock) {
    Il2CppStereoFrameRequest req{};
    req.leftEye.renderTexture = static_cast<Il2CppObject*>(mock.getLeftRt());
    req.leftEye.worldToCameraMatrix = MakeMat(1.0f, -0.032f);
    req.leftEye.projectionMatrix = MakeMat(1.25f, -0.05f);
    req.leftEye.ensureRenderTextureCreated = true;

    req.rightEye.renderTexture = static_cast<Il2CppObject*>(mock.getRightRt());
    req.rightEye.worldToCameraMatrix = MakeMat(1.0f, +0.032f);
    req.rightEye.projectionMatrix = MakeMat(1.25f, +0.05f);
    req.rightEye.ensureRenderTextureCreated = true;

    req.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;
    req.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;
    req.lookupRigRoot = true;
    req.rigRootName = "vrrig"; // case-insensitive match for "VRRig"
    req.rigRootCaseInsensitive = true;
    req.maxRigRootAscent = 8u;
    return req;
}

bool BindBridge(
    HMODULE mod,
    bool isUnity6000,
    Il2CppRuntimeApi& api,
    const MockApi& mock,
    ugevr::Il2CppIcallBridge& bridge) {
    const Il2CppStatus st = isUnity6000
        ? bridge.BindFromModule(mod, "6000.0.23f1", nullptr,
                                &UnmarshallViaRuntimeApi,
                                mock.marshalNativeToManaged,
                                &api)
        : bridge.BindFromModule(mod, nullptr, nullptr);
    return st == Il2CppOk;
}

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    MockApi mock{mod};

    // --- 1. Full stereo pair execution, camera discovery, rig root lookup, and ResetToAutomatic ---
    mock.resetScene(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    ugevr::Il2CppIcallBridge bridge;
    if (!BindBridge(mod, isUnity6000, api, mock, bridge)) { return 4; }

    Il2CppStereoCoordinator coord;
    if (coord.Initialize(api, bridge) != Il2CppStereoCoordinatorStatus::Ok) return 5;
    if (!coord.IsInitialized() || !coord.Diagnostics().hasDiscovery ||
        !coord.Diagnostics().hasHierarchy || !coord.Diagnostics().hasRequiredStereoIcalls) return 6;

    // 1a. Unspecified restore mode MUST fail closed before ANY mutation.
    {
        Il2CppStereoFrameRequest badReq = MakeBaseRequest(mock);
        badReq.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
        Il2CppStereoFrameReport rep{};
        const uint32_t beforeIcalls = mock.totalIcallCount();
        if (coord.ExecuteFrame(badReq, &rep) != Il2CppStereoCoordinatorStatus::InvalidArgument) return 7;
        if (mock.totalIcallCount() != beforeIcalls || mock.mainCameraRenderCalls() != 0u) return 8;

        badReq = MakeBaseRequest(mock);
        badReq.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
        if (coord.ExecuteFrame(badReq, &rep) != Il2CppStereoCoordinatorStatus::InvalidArgument) return 9;
        if (mock.totalIcallCount() != beforeIcalls || mock.mainCameraRenderCalls() != 0u) return 10;

        // Aliased left/right eye RenderTextures (same managed wrapper AND distinct wrappers sharing m_CachedPtr)
        // MUST fail closed before ANY camera icall or mutation.
        Il2CppStereoFrameRequest sameManagedAlias = MakeBaseRequest(mock);
        sameManagedAlias.rightEye.renderTexture = sameManagedAlias.leftEye.renderTexture;
        if (coord.ExecuteFrame(sameManagedAlias, &rep) != Il2CppStereoCoordinatorStatus::InvalidArgument) return 10;
        if (mock.totalIcallCount() != beforeIcalls || mock.mainCameraRenderCalls() != 0u) return 10;

        Il2CppStereoFrameRequest sameNativeAlias = MakeBaseRequest(mock);
        sameNativeAlias.rightEye.renderTexture = static_cast<Il2CppObject*>(mock.getLeftRtAlias());
        if (coord.ExecuteFrame(sameNativeAlias, &rep) != Il2CppStereoCoordinatorStatus::InvalidArgument) return 10;
        if (mock.totalIcallCount() != beforeIcalls || mock.mainCameraRenderCalls() != 0u) return 10;
    }

    // 1b. Non-finite matrix and invalid/unreadable RT/Camera MUST fail closed before mutation.
    {
        Il2CppStereoFrameRequest nanReq = MakeBaseRequest(mock);
        nanReq.rightEye.projectionMatrix.m[5] = std::numeric_limits<float>::quiet_NaN();
        Il2CppStereoFrameReport rep{};
        if (coord.ExecuteFrame(nanReq, &rep) != Il2CppStereoCoordinatorStatus::InvalidValue) return 11;

        Il2CppStereoFrameRequest wrongRtReq = MakeBaseRequest(mock);
        wrongRtReq.leftEye.renderTexture = static_cast<Il2CppObject*>(mock.getTexture2D());
        if (coord.ExecuteFrame(wrongRtReq, &rep) != Il2CppStereoCoordinatorStatus::InvalidTargetObject) return 12;

        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) return 13;
        Il2CppStereoFrameRequest faultReq = MakeBaseRequest(mock);
        faultReq.overrideCamera = static_cast<Il2CppObject*>(noAccessPage);
        const auto faultSt = coord.ExecuteFrame(faultReq, &rep);
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);
        if (faultSt != Il2CppStereoCoordinatorStatus::ReadFault ||
            rep.runtimeStatus != Il2CppRuntimeStatus::ReadFault) return 14;
    }

    // 1c. Full stereo frame: discovers MainCamera (ignoring UI/offscreen/inactive), resolves VRRig,
    // creates uncreated right RT once, renders L+R, resets camera to automatic mode.
    {
        const Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};
        if (coord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::Ok) return 15;
        if (!rep.BothEyesRendered() || !rep.restoredCleanly || !rep.rollbackAttempted) return 16;
        if (rep.cameraObject != mock.getMainCamera() || std::strcmp(rep.cameraName, "MainCamera") != 0) return 17;
        if (rep.discoveredCameraCount != 4u) return 18;
        if (!rep.hasRigRoot || !rep.hasRigRootPose || std::strcmp(rep.rigRootPose.name, "VRRig") != 0) return 19;
        if (std::fabs(rep.rigRootPose.position.x - 10.5f) > 1e-4f) return 20;
        if (rep.leftEye.createdRenderTexture || !rep.rightEye.createdRenderTexture) return 21;
        if (mock.rightRtCreateCalls() != 1u) return 22;
        if (rep.leftEye.nativeTexturePtr != reinterpret_cast<void*>(0x0000A000D3D12001ull) ||
            rep.rightEye.nativeTexturePtr != reinterpret_cast<void*>(0x0000A000D3D12002ull)) return 23;
        if (rep.leftEye.width != 2048 || rep.leftEye.height != 2048 ||
            rep.rightEye.width != 2048 || rep.rightEye.height != 2048) return 24;

        // Verify both eyes rendered with exact eye matrices and RenderTextures.
        void* leftRenderedRt = nullptr;
        void* rightRenderedRt = nullptr;
        Il2CppMat4 leftView{}, leftProj{}, rightView{}, rightProj{};
        mock.getRenderedEyeTarget(0u, &leftRenderedRt, &leftView, &leftProj);
        mock.getRenderedEyeTarget(1u, &rightRenderedRt, &rightView, &rightProj);
        if (leftRenderedRt != mock.getLeftRt() || rightRenderedRt != mock.getRightRt()) return 25;
        if (!MatNear(leftView, req.leftEye.worldToCameraMatrix) ||
            !MatNear(leftProj, req.leftEye.projectionMatrix) ||
            !MatNear(rightView, req.rightEye.worldToCameraMatrix) ||
            !MatNear(rightProj, req.rightEye.projectionMatrix)) return 26;

        // Verify ResetToAutomatic actually restored automatic mode: moving camera & FOV MUST update matrices!
        if (mock.mainCameraIsExplicitView() != 0u || mock.mainCameraIsExplicitProj() != 0u) return 27;
        if (mock.mainCameraCurrentTarget() != nullptr) return 28;
        mock.moveMainCameraAndChangeFov(42.0f, 90.0f);
        Il2CppMat4 autoView{}, autoProj{};
        mock.getMainCameraMatrices(&autoView, &autoProj);
        if (std::fabs(autoView.m[12] - (-42.0f)) > 1e-3f || std::fabs(autoProj.m[0] - 1.0f) > 1e-3f) return 29;
    }

    // --- 2. RestoreCapturedMatrix preserves pre-existing explicit camera matrix overrides ---
    {
        mock.resetScene(0u);
        const Il2CppMat4 customView = MakeMat(2.0f, -7.5f);
        const Il2CppMat4 customProj = MakeMat(3.0f, +1.25f);
        mock.setMainCameraExplicitMatrices(&customView, &customProj);

        Il2CppStereoFrameRequest expReq = MakeBaseRequest(mock);
        expReq.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        expReq.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        // Also verify overrideCamera with pre-existing targetTexture restores original targetTexture!
        mock.setMainCameraOriginalTarget(mock.getOrigRt());
        expReq.overrideCamera = static_cast<Il2CppObject*>(mock.getMainCamera());

        Il2CppStereoFrameReport rep{};
        if (coord.ExecuteFrame(expReq, &rep) != Il2CppStereoCoordinatorStatus::Ok) return 30;
        if (!rep.BothEyesRendered() || !rep.restoredCleanly) return 31;
        if (mock.mainCameraIsExplicitView() == 0u || mock.mainCameraIsExplicitProj() == 0u) return 32;
        if (mock.mainCameraResetViewCalls() != 0u || mock.mainCameraResetProjCalls() != 0u) return 33;
        if (mock.mainCameraCurrentTarget() != mock.getOrigRt()) return 34;

        // Moving Transform/FOV must NOT clobber the restored explicit matrices!
        mock.moveMainCameraAndChangeFov(99.0f, 110.0f);
        Il2CppMat4 curView{}, curProj{};
        mock.getMainCameraMatrices(&curView, &curProj);
        if (!MatNear(curView, customView) || !MatNear(curProj, customProj)) return 35;
    }

    // --- 3. Mid-frame camera destruction during Left Eye Render() ---
    {
        mock.resetScene(kDestroyCameraOnFirstRender);
        coord.InvalidateRigCache();
        const Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};
        const auto st = coord.ExecuteFrame(req, &rep);
        if (st != Il2CppStereoCoordinatorStatus::DestroyedObject) return 40;
        if (!rep.leftEye.rendered || rep.rightEye.rendered) return 41;
        if (!rep.cameraDestroyedMidFrame || !rep.rollbackAttempted || rep.restoredCleanly) return 42;
        if (rep.restoreStatus != Il2CppDestroyedObject) return 43;
        // Zero icalls may touch the destroyed camera after m_CachedPtr became null!
        if (mock.mainCameraRenderCalls() != 1u || mock.destroyedIcallCount() != 0u) return 44;
    }

    // --- 4. Mid-frame Right Eye RT destruction while camera stays alive -> full camera rollback! ---
    {
        mock.resetScene(kDestroyRightRtOnFirstRender);
        const Il2CppMat4 customView = MakeMat(1.5f, -3.0f);
        mock.setMainCameraExplicitMatrices(&customView, nullptr);
        mock.setMainCameraOriginalTarget(mock.getOrigRt());

        Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        req.overrideCamera = static_cast<Il2CppObject*>(mock.getMainCamera());
        req.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        req.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::ResetToAutomatic;

        Il2CppStereoFrameReport rep{};
        const auto st = coord.ExecuteFrame(req, &rep);
        if (st != Il2CppStereoCoordinatorStatus::DestroyedObject) return 45;
        if (!rep.leftEye.rendered || rep.rightEye.rendered) return 46;
        if (rep.cameraDestroyedMidFrame || !rep.rollbackAttempted || !rep.restoredCleanly) return 47;
        // Camera must have rolled back mixed restore modes AND original targetTexture cleanly!
        Il2CppMat4 afterView{}, afterProj{};
        mock.getMainCameraMatrices(&afterView, &afterProj);
        if (!MatNear(afterView, customView)) return 48;
        if (mock.mainCameraIsExplicitView() == 0u || mock.mainCameraIsExplicitProj() != 0u) return 49;
        if (mock.mainCameraCurrentTarget() != mock.getOrigRt()) return 50;
    }

    // --- 5. Mid-frame destruction of original targetTexture clears camera targetTexture to null ---
    {
        mock.resetScene(kDestroyOriginalTargetOnFirstRender);
        mock.setMainCameraOriginalTarget(mock.getOrigRt());
        Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        req.overrideCamera = static_cast<Il2CppObject*>(mock.getMainCamera());
        Il2CppStereoFrameReport rep{};
        const auto st = coord.ExecuteFrame(req, &rep);
        if (st != Il2CppStereoCoordinatorStatus::RollbackFailed) return 51;
        if (!rep.BothEyesRendered() || rep.restoredCleanly || rep.restoreStatus != Il2CppDestroyedObject) return 52;
        if (mock.mainCameraCurrentTarget() != nullptr) return 53;
    }

    // --- 6. Mid-frame camera destruction on Second (Right) Eye Render() ---
    {
        mock.resetScene(kDestroyCameraOnSecondRender);
        Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};
        const auto st = coord.ExecuteFrame(req, &rep);
        if (st != Il2CppStereoCoordinatorStatus::DestroyedObject) return 54;
        if (!rep.BothEyesRendered() || !rep.cameraDestroyedMidFrame || rep.restoredCleanly) return 55;
        if (mock.destroyedIcallCount() != 0u) return 56;
    }

    // --- 7. RenderTexture::Create() failure rolls back cleanly without rendering failed eye ---
    {
        mock.resetScene(0u);
        Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        req.rightEye.renderTexture = static_cast<Il2CppObject*>(mock.getFailCreateRt());
        Il2CppStereoFrameReport rep{};
        const auto st = coord.ExecuteFrame(req, &rep);
        if (st != Il2CppStereoCoordinatorStatus::RenderTextureCreateFailed) return 57;
        if (!rep.leftEye.rendered || rep.rightEye.rendered || !rep.restoredCleanly) return 58;
        if (mock.mainCameraIsExplicitView() != 0u || mock.mainCameraIsExplicitProj() != 0u) return 59;
    }

    // --- 8. Stripped icalls fail-closed ---
    {
        // 8a. Core stereo icalls stripped -> Initialize() fails closed with MissingCapabilities.
        mock.resetScene(kStripCoreStereo);
        ugevr::Il2CppIcallBridge strippedBridge;
        if (!BindBridge(mod, isUnity6000, api, mock, strippedBridge)) return 60;
        Il2CppStereoCoordinator strippedCoord;
        if (strippedCoord.Initialize(api, strippedBridge) != Il2CppStereoCoordinatorStatus::MissingCapabilities) return 61;
        if (strippedCoord.IsInitialized() || strippedCoord.Diagnostics().hasRequiredStereoIcalls) return 62;

        // 8b. Reset* icalls stripped -> ResetToAutomatic fails closed before mutation, RestoreCapturedMatrix works!
        mock.resetScene(kStripResetMatrices);
        ugevr::Il2CppIcallBridge noResetBridge;
        if (!BindBridge(mod, isUnity6000, api, mock, noResetBridge)) return 63;
        Il2CppStereoCoordinator noResetCoord;
        if (noResetCoord.Initialize(api, noResetBridge) != Il2CppStereoCoordinatorStatus::Ok) return 64;
        if (noResetCoord.Diagnostics().hasResetViewIcall || noResetCoord.Diagnostics().hasResetProjectionIcall) return 65;

        Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};
        if (noResetCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::MissingCapabilities) return 66;
        if (mock.mainCameraRenderCalls() != 0u) return 67;

        req.viewMatrixRestoreMode = Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        req.projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        if (noResetCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::Ok || !rep.BothEyesRendered()) return 68;

        // 8c. Drained bridge fails closed on ExecuteFrame.
        if (noResetBridge.Drain() != Il2CppOk) return 69;
        if (noResetCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::NotInitialized ||
            rep.bridgeStatus != Il2CppDrained) return 70;
    }

    // --- 9. 1,000-frame steady-state zero-heap-allocation verification + rig cache reuse ---
    {
        mock.resetScene(0u);
        Il2CppStereoCoordinator steadyCoord;
        if (steadyCoord.Initialize(api, bridge) != Il2CppStereoCoordinatorStatus::Ok) return 75;

        const Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};

        // Warmup frame 0 populates discovery scratch GC handle + rig cache.
        if (steadyCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::Ok) return 76;
        if (!rep.BothEyesRendered() || !rep.hasRigRoot) return 77;

        // Prove our global operator new hook is active under /MD /O2.
        CheckAllocationProbe();

        const uint64_t hitsBefore = steadyCoord.Diagnostics().rigCacheHits;
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            mock.moveRigRoot(10.0f + static_cast<float>(frame) * 0.001f, 1.6f, 5.0f);
            if (steadyCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::Ok ||
                !rep.BothEyesRendered() || !rep.restoredCleanly || !rep.hasRigRootPose) {
                g_countAllocs.store(false, std::memory_order_release);
                return 79;
            }
        }
        g_countAllocs.store(false, std::memory_order_release);

        if (g_allocCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s steady-state 1000-frame loop allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocCount.load()));
            return 80;
        }
        if (steadyCoord.Diagnostics().totalFramesSucceeded != 1001u) return 81;
        // On Direct 2018-2023 all 1000 frames must hit the cached managed rig handles.
        if (!isUnity6000 && (steadyCoord.Diagnostics().rigCacheHits - hitsBefore) != 1000u) return 82;
        // Latest rig pose must reflect live frame 999 position!
        if (std::fabs(rep.rigRootPose.position.x - 10.999f) > 1e-3f) return 83;
    }

    // --- 10. Primary camera destroyed during later candidate inspection in Discover() ---
    {
        mock.resetScene(kDestroyMainDuringLaterDiscovery);
        Il2CppStereoCoordinator lateDestroyCoord;
        if (lateDestroyCoord.Initialize(api, bridge) != Il2CppStereoCoordinatorStatus::Ok) return 84;

        const Il2CppStereoFrameRequest req = MakeBaseRequest(mock);
        Il2CppStereoFrameReport rep{};
        if (lateDestroyCoord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::DestroyedObject) return 85;
        if (mock.destroyedIcallCount() != 0u || mock.mainCameraRenderCalls() != 0u) return 86;
    }

    coord.Reset();
    return 0;
}

int TestUninitializedCoordinator() {
    Il2CppStereoCoordinator coord;
    Il2CppRuntimeApi uninitApi;
    ugevr::Il2CppIcallBridge uninitBridge;
    if (coord.Initialize(uninitApi, uninitBridge) != Il2CppStereoCoordinatorStatus::NotInitialized) return 100;

    Il2CppStereoFrameRequest req{};
    Il2CppStereoFrameReport rep{};
    if (coord.ExecuteFrame(req, nullptr) != Il2CppStereoCoordinatorStatus::InvalidArgument) return 101;
    if (coord.ExecuteFrame(req, &rep) != Il2CppStereoCoordinatorStatus::NotInitialized ||
        rep.status != Il2CppStereoCoordinatorStatus::NotInitialized) return 102;
    return 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitializedCoordinator);
}
