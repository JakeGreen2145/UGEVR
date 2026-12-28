#include "../../src/NativeDepthMotionClassifier.h"
#include "../../src/D3DDepthMotionCapture.h"
#include "../../src/OpenXrDepthSpaceWarpHandoff.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>

using namespace ugevr::depth;

namespace {

void Check(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "FAIL: %s\n", message);
        std::exit(1);
    }
}

bool Near(float a, float b, float eps = 1e-4f) {
    return std::fabs(a - b) <= eps;
}

TargetMetrics MakeTarget(uint64_t id, uint32_t w, uint32_t h, DXGI_FORMAT fmt,
                         uint32_t bindFlags, uint32_t arraySize = 1, uint32_t samples = 1) {
    TargetMetrics t{};
    t.resourceId = id;
    t.width = w;
    t.height = h;
    t.arraySize = arraySize;
    t.mipLevels = 1;
    t.sampleCount = samples;
    t.dxgiFormat = static_cast<uint32_t>(fmt);
    t.bindFlags = bindFlags;
    return t;
}

void TestFormatClassification() {
    Check(ClassifyDepthFormat(DXGI_FORMAT_R32_TYPELESS) == DepthPrecision::D32Float, "R32_TYPELESS -> D32Float");
    Check(ClassifyDepthFormat(DXGI_FORMAT_D32_FLOAT) == DepthPrecision::D32Float, "D32_FLOAT -> D32Float");
    Check(ClassifyDepthFormat(DXGI_FORMAT_R32G8X24_TYPELESS) == DepthPrecision::D32FloatS8, "R32G8X24 -> D32FloatS8");
    Check(ClassifyDepthFormat(DXGI_FORMAT_D32_FLOAT_S8X24_UINT) == DepthPrecision::D32FloatS8, "D32_S8 -> D32FloatS8");
    Check(ClassifyDepthFormat(DXGI_FORMAT_R24G8_TYPELESS) == DepthPrecision::D24UnormS8, "R24G8 -> D24UnormS8");
    Check(ClassifyDepthFormat(DXGI_FORMAT_D24_UNORM_S8_UINT) == DepthPrecision::D24UnormS8, "D24_S8 -> D24UnormS8");
    Check(ClassifyDepthFormat(DXGI_FORMAT_D16_UNORM) == DepthPrecision::D16Unorm, "D16 -> D16Unorm");
    Check(!IsDepthFormat(DXGI_FORMAT_R8G8B8A8_UNORM), "RGBA8 is not depth");

    Check(IsTypelessDepthFormat(DXGI_FORMAT_R32_TYPELESS), "R32_TYPELESS is typeless");
    Check(!IsTypelessDepthFormat(DXGI_FORMAT_D32_FLOAT), "D32_FLOAT is typed");
    Check(DepthSrvFormat(DXGI_FORMAT_R32G8X24_TYPELESS) == DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS, "D32S8 SRV format");
    Check(DepthDsvFormat(DXGI_FORMAT_R24G8_TYPELESS) == DXGI_FORMAT_D24_UNORM_S8_UINT, "D24S8 DSV format");
    Check(DepthTypelessStorageFormat(DXGI_FORMAT_D32_FLOAT) == DXGI_FORMAT_R32_TYPELESS, "D32F typeless storage");

    Check(IsMotionVectorFormat(DXGI_FORMAT_R16G16_FLOAT), "RG16F is motion vector format");
    Check(IsMotionVectorFormat(DXGI_FORMAT_R32G32_FLOAT), "RG32F is motion vector format");
    Check(IsMotionVectorFormat(DXGI_FORMAT_R16G16_SNORM), "RG16_SNORM is motion vector format");
    Check(IsMotionVectorFormat(DXGI_FORMAT_R16G16B16A16_FLOAT), "RGBA16F is motion vector format");
    Check(!IsMotionVectorFormat(DXGI_FORMAT_R8G8B8A8_UNORM_SRGB), "RGBA8_SRGB is not motion vector format");
    Check(IsDedicatedTwoChannelMotionFormat(DXGI_FORMAT_R16G16_FLOAT), "RG16F is dedicated 2ch");
    Check(!IsDedicatedTwoChannelMotionFormat(DXGI_FORMAT_R16G16B16A16_FLOAT), "RGBA16F is not dedicated 2ch");
    Check(DefaultMotionVectorEncoding(DXGI_FORMAT_R16G16B16A16_FLOAT) == MotionVectorEncoding::Unknown,
          "Unverified RGBA16F defaults to Unknown, not SpaceWarpRgba16F");
}

void TestCaptureRebinding() {
    struct ResourceRef {
        int* value = nullptr;
        int* Get() const { return value; }
        void operator=(int* p) { value = p; }
    };
    struct Entry : DepthEvidence {
        ResourceRef resource;
        int desc = 0;
        SubresourceSlice slice;
    };
    std::array<Entry, 2> entries{};
    size_t count = 0;
    int image = 0, other = 0;
    SubresourceSlice view{};
    Check(TrackTarget(entries, count, &image, 1, view) == 0, "Track first image");
    entries[0].RecordDraw(false, 1);
    Check(TrackTarget(entries, count, &image, 2, view) == 0 && entries[0].sceneDraws == 1 &&
          entries[0].desc == 2, "Rebinding preserves accumulated evidence and updates the descriptor");
    view.firstArraySlice = 1;
    Check(TrackTarget(entries, count, &image, 3, view) == 1 && !entries[1].sceneDraws,
          "Stereo array slices accumulate evidence independently");
    Check(TrackTarget(entries, count, &other, 4, view) == -1 && count == 2 &&
          TrackTarget(entries, count, &image, 5, view) == 1, "Full table rejects new targets and retains matches");
}

void TestCaptureSelectionPolicy() {
    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = 1601;
    cfg.expectedHeight = 1441;
    const SubresourceSlice eye{0, 0, 1, cfg.expectedWidth, cfg.expectedHeight};
    const SubresourceSlice half{1, 0, 1, 800, 721};
    Check(IsCaptureDepthFormat(DXGI_FORMAT_R24G8_TYPELESS) &&
          !IsCaptureDepthFormat(DXGI_FORMAT_R24_UNORM_X8_TYPELESS), "Exclude shader-only aliases from DSV capture");

    std::array<DepthEvidence, 2> sources{};
    const auto choose = [&](bool previous) {
        return BestCandidate(sources, sources.size(), [&](const DepthEvidence& e) {
            return ScoreDepth(cfg, eye, e, previous && &e == &sources[1]);
        });
    };
    Check(!choose(false), "Zero-score bindings do not win");
    for (auto& source : sources) {
        source.RecordDraw(false, 1);
        source.RecordDraw(false, 1);
    }
    Check(choose(false) == &sources[0] && choose(true) == &sources[1],
          "Keep the first equal binding unless the previous winner is known");
    Check(ShouldCopyBeforeClear(cfg, eye, sources[0], false) &&
          !ShouldCopyBeforeClear(cfg, eye, sources[0], true), "Copy scene depth once before an overlay clear");

    MotionEvidence mv{};
    mv.dedicatedTwoChannel = true;
    mv.RecordDraw(true, 1, 7);
    mv.RecordDraw(false, 1, 0);
    const auto captureMotion = ScoreMotion(cfg, half, mv, 7, false);
    Check(captureMotion > ScoreMotion(cfg, half, mv, 0, false),
          "Odd half-eye dimensions qualify and a later unbound draw preserves depth pairing");
    cfg.allowHalfResMotionVectors = false;
    Check(!ScoreMotion(cfg, half, mv, 7, false), "Disable half-resolution motion");
    mv.dedicatedTwoChannel = false;
    mv.RecordDraw(true, 2, 7);
    Check(!ScoreMotion(cfg, eye, mv, 7, true), "MRT disqualifies RGBA motion even after a fullscreen pass");

    // The classifier receives two scene draws and one moving object pass.
    ClassifierConfig metrics{};
    metrics.expectedWidth = eye.width;
    metrics.expectedHeight = eye.height;
    DepthMotionClassifier classifier(metrics);
    const auto depth = MakeTarget(7, eye.width, eye.height, DXGI_FORMAT_D32_FLOAT, BindDepthStencil);
    const auto motion = MakeTarget(8, half.width, half.height, DXGI_FORMAT_R16G16_FLOAT, BindRenderTarget);
    classifier.BeginFrame(1);
    classifier.OnBindTargets(&motion, 1, &depth, eye.width, eye.height);
    classifier.OnDraw(3);
    classifier.OnDraw(600);
    classifier.OnBindTargets(nullptr, 0, &depth, eye.width, eye.height);
    classifier.OnDraw(600);
    const auto result = classifier.EndFrame();
    Check(result.depth.score == ScoreDepth(cfg, eye, sources[0], false) + 120,
          "Classifier adds the D32 precision bonus to capture scoring");
    Check(result.motionVectors.score == captureMotion + 10,
          "Classifier adds one object pass to capture scoring");
}

void TestBuiltInForwardZAndUiPreClear() {
    ClassifierConfig cfg{};
    cfg.expectedWidth = 1920;
    cfg.expectedHeight = 1080;
    DepthMotionClassifier classifier(cfg);

    const auto shadowDepth = MakeTarget(100, 2048, 2048, DXGI_FORMAT_R32_TYPELESS, BindDepthStencil | BindShaderResource);
    const auto sceneColor = MakeTarget(200, 1920, 1080, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, BindRenderTarget | BindShaderResource);
    const auto sceneDepth = MakeTarget(201, 1920, 1080, DXGI_FORMAT_R24G8_TYPELESS, BindDepthStencil | BindShaderResource);

    classifier.BeginFrame(1, 0);

    // 1. Shadow pass (depth-only 2048x2048 square)
    classifier.OnClearDepth(shadowDepth, 1.0f);
    classifier.OnBindTargets(nullptr, 0, &shadowDepth, 2048, 2048);
    classifier.OnDepthFunc(DepthCompareOp::LessEqual);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::ShadowMap, "Built-in shadow pass classified");
    for (int i = 0; i < 40; ++i) classifier.OnDraw(360, 1);

    // 2. Opaque 3D scene pass (forward-Z)
    classifier.OnClearDepth(sceneDepth, 1.0f);
    Check(!classifier.ShouldSnapshotDepthBeforeClear(sceneDepth.resourceId), "No snapshot before first opaque draws");
    classifier.OnBindTargets(&sceneColor, 1, &sceneDepth, 1920, 1080);
    classifier.OnDepthFunc(DepthCompareOp::LessEqual);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::SceneOpaque, "Built-in opaque scene classified");
    for (int i = 0; i < 12; ++i) classifier.OnDraw(1200, 1);

    // 3. UI overlay clears scene depth mid-frame -> classifier must request snapshot before clear!
    Check(classifier.ShouldSnapshotDepthBeforeClear(sceneDepth.resourceId), "Snapshot required before UI depth clear");
    classifier.OnClearDepth(sceneDepth, 1.0f);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::UiOverlay, "Post-clear UI overlay classified");
    classifier.OnDraw(6, 1);

    const auto res = classifier.EndFrame();
    Check(res.depth.valid == 1, "Built-in depth valid");
    Check(res.depth.target.resourceId == sceneDepth.resourceId, "Built-in picked scene depth over shadow map");
    Check(res.depth.precision == DepthPrecision::D24UnormS8, "Built-in depth precision D24S8");
    Check(res.depth.calibration.convention == DepthConvention::ForwardZeroToOne, "Built-in forward-Z detected");
    Check(res.motionVectors.valid == 0, "Built-in had no motion vector target");
}

void TestUrpHdrpReverseZAndMotionVectors() {
    ClassifierConfig cfg{};
    cfg.expectedWidth = 2048;
    cfg.expectedHeight = 2048; // Square eye target (like Quest/Index stereo eye)
    DepthMotionClassifier classifier(cfg);

    const auto shadowCascade = MakeTarget(10, 2048, 2048, DXGI_FORMAT_R32_TYPELESS, BindDepthStencil, 4);
    const auto gbuffer0 = MakeTarget(20, 2048, 2048, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, BindRenderTarget);
    const auto gbuffer1 = MakeTarget(21, 2048, 2048, DXGI_FORMAT_R16G16B16A16_FLOAT, BindRenderTarget); // Normals (MRT)
    const auto gbuffer2 = MakeTarget(22, 2048, 2048, DXGI_FORMAT_R16G16B16A16_FLOAT, BindRenderTarget); // Specular (MRT)
    const auto sceneDepth = MakeTarget(30, 2048, 2048, DXGI_FORMAT_R32G8X24_TYPELESS, BindDepthStencil | BindShaderResource);
    const auto motionTex = MakeTarget(40, 2048, 2048, DXGI_FORMAT_R16G16_FLOAT, BindRenderTarget | BindShaderResource);
    const auto bloomTex = MakeTarget(50, 1024, 1024, DXGI_FORMAT_R16G16B16A16_FLOAT, BindRenderTarget);

    classifier.BeginFrame(7, 1);

    // 1. Cascaded shadow map array (arraySize == 4 -> rejected)
    classifier.OnClearDepth(shadowCascade, 0.0f);
    classifier.OnBindTargets(nullptr, 0, &shadowCascade, 2048, 2048);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::ShadowMap, "Shadow cascade array classified");
    for (int i = 0; i < 60; ++i) classifier.OnDraw(500, 1);

    // 2. Depth pre-pass at exact eye resolution (reversed-Z)
    classifier.OnClearDepth(sceneDepth, 0.0f);
    classifier.OnBindTargets(nullptr, 0, &sceneDepth, 2048, 2048);
    classifier.OnDepthFunc(DepthCompareOp::GreaterEqual);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::SceneOpaque, "Eye-res depth pre-pass classified as SceneOpaque");
    for (int i = 0; i < 15; ++i) classifier.OnDraw(900, 1);

    // 3. Deferred G-Buffer MRT pass (contains RGBA16F targets that must NOT be mistaken for motion vectors)
    const TargetMetrics gbuffer[] = {gbuffer0, gbuffer1, gbuffer2};
    classifier.OnBindTargets(gbuffer, 3, &sceneDepth, 2048, 2048);
    classifier.OnDepthFunc(DepthCompareOp::Equal);
    for (int i = 0; i < 20; ++i) classifier.OnDraw(900, 1);

    // 4. Motion vector pass (fullscreen camera motion + dynamic object motion bound with sceneDepth)
    classifier.OnBindTargets(&motionTex, 1, &sceneDepth, 2048, 2048);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::MotionVector, "Motion vector pass classified");
    classifier.OnDraw(3, 1);   // Fullscreen camera motion triangle
    classifier.OnDraw(420, 1); // Moving skinned mesh
    classifier.OnDraw(280, 1); // Moving prop

    // 5. Post-process bloom (no DSV)
    classifier.OnBindTargets(&bloomTex, 1, nullptr, 1024, 1024);
    Check(classifier.ClassifyCurrentPass() == CapturePassKind::PostProcess, "Bloom pass classified as PostProcess");
    classifier.OnDraw(3, 1);

    const auto res = classifier.EndFrame();
    Check(res.depth.valid == 1, "HDRP depth valid");
    Check(res.depth.target.resourceId == sceneDepth.resourceId, "HDRP picked scene depth");
    Check(res.depth.precision == DepthPrecision::D32FloatS8, "HDRP depth precision D32F_S8");
    Check(res.depth.calibration.convention == DepthConvention::ReversedOneToZero, "HDRP reversed-Z detected");

    Check(res.motionVectors.valid == 1, "HDRP motion vectors valid");
    Check(res.motionVectors.target.resourceId == motionTex.resourceId, "HDRP picked RG16F motion vectors over G-buffer");
    Check(res.motionVectors.pairedDepthResourceId == sceneDepth.resourceId, "Motion vectors paired to scene depth");
    Check(res.motionVectors.encoding == MotionVectorEncoding::ScreenUvDelta, "RG16F encoding");
}

void TestCustomSrpHalfResMotionAndSinglePassStereo() {
    ClassifierConfig cfg{};
    cfg.expectedWidth = 1600;
    cfg.expectedHeight = 1440;
    cfg.allowSinglePassStereoArray = true;
    cfg.allowHalfResMotionVectors = true;
    DepthMotionClassifier classifier(cfg);

    const auto stereoColor = MakeTarget(500, 1600, 1440, DXGI_FORMAT_R16G16B16A16_FLOAT, BindRenderTarget, 2, 4);
    const auto stereoDepth = MakeTarget(501, 1600, 1440, DXGI_FORMAT_R32_TYPELESS, BindDepthStencil, 2, 4);
    const auto halfResMv = MakeTarget(502, 800, 720, DXGI_FORMAT_R16G16_FLOAT, BindRenderTarget, 2, 1);

    classifier.BeginFrame(2, 0);
    classifier.OnClearDepth(stereoDepth, 0.0f);
    classifier.OnBindTargets(&stereoColor, 1, &stereoDepth, 1600, 1440);
    classifier.OnDepthFunc(DepthCompareOp::Greater);
    for (int i = 0; i < 8; ++i) classifier.OnDraw(750, 2);

    classifier.OnBindTargets(&halfResMv, 1, nullptr, 800, 720);
    classifier.OnDraw(3, 1);

    const auto res = classifier.EndFrame();
    Check(res.depth.valid == 1 && res.depth.target.resourceId == stereoDepth.resourceId, "Single-pass MSAA stereo depth captured");
    Check(res.depth.target.arraySize == 2 && res.depth.target.sampleCount == 4, "Stereo array & MSAA metadata preserved");
    Check(res.motionVectors.valid == 1 && res.motionVectors.target.resourceId == halfResMv.resourceId, "Half-res stereo motion vectors captured");
}

void TestOpenXrDepthAndSpaceWarpHandoff() {
    const auto depthChain = reinterpret_cast<XrSwapchain>(uintptr_t{11});
    const auto mvChain = reinterpret_cast<XrSwapchain>(uintptr_t{12});
    const XrRect2Di rect{{0, 0}, {1920, 1080}};
    const XrRect2Di mvRect{{0, 0}, {960, 540}};

    DepthCaptureDescriptor depth{};
    depth.valid = 1;
    depth.calibration.nearMeters = 0.25f;
    depth.calibration.farMeters = 12.0f;
    depth.calibration.worldScale = 1.25f;
    depth.calibration.convention = DepthConvention::ReversedOneToZero;

    depth.target.width = 1920;
    depth.target.height = 1080;
    auto sibling = depth;
    Check(MatchedDepthPair(depth, sibling, rect), "Matched depth pair");
    sibling.calibration.nearMeters *= 2;
    Check(!MatchedDepthPair(depth, sibling, rect), "Reject mismatched near plane");
    sibling = depth;
    sibling.calibration.convention = DepthConvention::ForwardZeroToOne;
    Check(!MatchedDepthPair(depth, sibling, rect), "Reject mixed Z conventions");
    sibling = depth;
    sibling.target.width--;
    Check(!MatchedDepthPair(depth, sibling, rect), "Reject one resized eye");
    Check(!MatchedDepthPair(depth, depth, mvRect), "Reject stale depth extent");
    ugevr::openxr::OpenXrProjectionExtensions layers;
    ugevr::openxr::OpenXrProjectionExtensions::AttachInput input{};
    input.depth[0] = input.depth[1] = depth;
    input.depthSwapchain = depthChain;
    input.depthRect = rect;
    input.enableDepthLayer = true;
    std::array<XrCompositionLayerProjectionView, 2> views{};
    XrBaseInStructure tail{};
    for (auto& view : views) {
        view.subImage.swapchain = reinterpret_cast<XrSwapchain>(uintptr_t{10});
        view.subImage.imageRect = rect;
        view.next = &tail;
    }
    Check(layers.AttachToViews(views, input).depthAttached && views[0].next != views[1].next,
          "Matched depth attaches distinct eye metadata");
    views[1].subImage.imageRect.extent.width--;
    Check(!layers.AttachToViews(views, input).depthAttached &&
          views[0].next == &tail && views[1].next == &tail, "Resize detaches both nodes and preserves foreign tails");
    views[1].subImage.imageRect = rect;
    input.depth[1].calibration.farMeters += 1;
    Check(!layers.AttachToViews(views, input).depthAttached, "Reject different depth ranges at layer assembly");

    XrCompositionLayerDepthInfoKHR depthInfo{};
    Check(BuildDepthLayerInfo(depth, depthChain, 1, rect, depthInfo), "Reversed-Z depth layer build");
    Check(depthInfo.type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR, "Depth struct type");
    Check(depthInfo.subImage.swapchain == depthChain && depthInfo.subImage.imageArrayIndex == 1, "Depth subimage");
    Check(Near(depthInfo.minDepth, 0.0f) && Near(depthInfo.maxDepth, 1.0f), "Depth min/max");
    Check(Near(depthInfo.nearZ, 15.0f) && Near(depthInfo.farZ, 0.3125f), "Reversed-Z scaled nearZ/farZ swap");

    // Forward-Z + infinite far plane
    depth.calibration.convention = DepthConvention::ForwardZeroToOne;
    depth.calibration.infiniteFar = 1;
    Check(BuildDepthLayerInfo(depth, depthChain, 0, rect, depthInfo), "Forward-Z infinite far build");
    Check(Near(depthInfo.nearZ, 0.3125f) && std::isinf(depthInfo.farZ), "Forward-Z infinite farZ");

    // Invalid calibration rejections
    DepthCaptureDescriptor bad = depth;
    bad.calibration.nearMeters = 0.0f;
    Check(!BuildDepthLayerInfo(bad, depthChain, 0, rect, depthInfo), "Reject nearMeters <= 0");
    bad = depth;
    bad.calibration.worldScale = std::numeric_limits<float>::quiet_NaN();
    Check(!BuildDepthLayerInfo(bad, depthChain, 0, rect, depthInfo), "Reject NaN worldScale");
    Check(!BuildDepthLayerInfo(depth, XR_NULL_HANDLE, 0, rect, depthInfo), "Reject null depth swapchain");

    // SpaceWarp handoff (normal + frame-skip + quaternion normalization)
    depth.calibration.infiniteFar = 0;
    depth.calibration.convention = DepthConvention::ReversedOneToZero;

    // Negative check: raw 2-channel ScreenUvDelta motion target must be rejected
    // because XR_FB_space_warp requires RGBA16F RGB NDC deltas (dx, dy, dz).
    MotionVectorCaptureDescriptor rawScreenUvMv{};
    rawScreenUvMv.valid = 1;
    rawScreenUvMv.encoding = MotionVectorEncoding::ScreenUvDelta;
    rawScreenUvMv.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16_FLOAT);
    SpaceWarpPoseDelta delta{};
    delta.qx = 0.0f;
    delta.qy = 0.0f;
    delta.qz = 0.0f;
    delta.qw = 2.0f; // unnormalized -> should normalize to 1.0f
    delta.px = 0.05f;
    delta.py = -0.02f;
    delta.pz = 0.10f;
    delta.frameSkip = 1;

    XrCompositionLayerSpaceWarpInfoFB sw{};
    Check(!BuildSpaceWarpLayerInfo(depth, rawScreenUvMv, delta, depthChain, mvChain, 0, rect, mvRect, sw),
          "Reject raw 2-channel ScreenUvDelta motion for XR_FB_space_warp");

    // Also reject mismatched format even if encoding claims SpaceWarpRgba16F.
    MotionVectorCaptureDescriptor badFormatMv = rawScreenUvMv;
    badFormatMv.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
    Check(!BuildSpaceWarpLayerInfo(depth, badFormatMv, delta, depthChain, mvChain, 0, rect, mvRect, sw),
          "Reject non-RGBA16F motion swapchain for XR_FB_space_warp");

    // Also reject unverified RGBA16F motion target produced by DefaultMotionVectorEncoding (Unknown).
    MotionVectorCaptureDescriptor unverifiedRgba16f{};
    unverifiedRgba16f.valid = 1;
    unverifiedRgba16f.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
    unverifiedRgba16f.encoding = DefaultMotionVectorEncoding(DXGI_FORMAT_R16G16B16A16_FLOAT);
    Check(!BuildSpaceWarpLayerInfo(depth, unverifiedRgba16f, delta, depthChain, mvChain, 0, rect, mvRect, sw),
          "Reject unverified RGBA16F target whose encoding is Unknown");

    MotionVectorCaptureDescriptor mv{};
    mv.valid = 1;
    mv.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
    mv.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);

    Check(BuildSpaceWarpLayerInfo(depth, mv, delta, depthChain, mvChain, 0, rect, mvRect, sw), "SpaceWarp layer build");
    Check(sw.type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB, "SpaceWarp struct type");
    Check(sw.layerFlags == XR_COMPOSITION_LAYER_SPACE_WARP_INFO_FRAME_SKIP_BIT_FB, "SpaceWarp frameSkip flag");
    Check(sw.motionVectorSubImage.swapchain == mvChain && sw.motionVectorSubImage.imageRect.extent.width == 960, "SpaceWarp MV subimage");
    Check(sw.depthSubImage.swapchain == depthChain && sw.depthSubImage.imageRect.extent.width == 1920, "SpaceWarp depth subimage");
    Check(Near(sw.appSpaceDeltaPose.orientation.w, 1.0f), "SpaceWarp quaternion normalized");
    Check(Near(sw.appSpaceDeltaPose.position.x, 0.05f) && Near(sw.appSpaceDeltaPose.position.z, 0.10f), "SpaceWarp position");
    Check(Near(sw.nearZ, 15.0f) && Near(sw.farZ, 0.3125f), "SpaceWarp depth endpoints");

    // Reject zero quaternion or NaN position
    SpaceWarpPoseDelta badDelta{};
    badDelta.qw = 0.0f;
    Check(!BuildSpaceWarpLayerInfo(depth, mv, badDelta, depthChain, mvChain, 0, rect, mvRect, sw), "Reject degenerate quaternion");
    badDelta.qw = 1.0f;
    badDelta.px = std::numeric_limits<float>::quiet_NaN();
    Check(!BuildSpaceWarpLayerInfo(depth, mv, badDelta, depthChain, mvChain, 0, rect, mvRect, sw), "Reject NaN delta position");
}

void TestCopySafetyMidFrame() {
    ClassifierConfig cfg{};
    cfg.expectedWidth = 1920;
    cfg.expectedHeight = 1080;
    cfg.minSceneDrawCalls = 2;

    DepthMotionClassifier original(cfg);
    original.BeginFrame(10, 0);

    TargetMetrics dsv{};
    dsv.resourceId = 0xD001;
    dsv.width = 1920;
    dsv.height = 1080;
    dsv.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_D32_FLOAT);
    dsv.arraySize = 1;

    TargetMetrics mv{};
    mv.resourceId = 0xA001;
    mv.width = 1920;
    mv.height = 1080;
    mv.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16_FLOAT);
    mv.arraySize = 1;

    original.OnClearDepth(dsv, 0.0f);
    original.OnBindTargets(&mv, 1, &dsv, 1920, 1080);
    original.OnDepthFunc(DepthCompareOp::GreaterEqual);
    original.OnDraw(3, 1);

    // Copy mid-frame after targets are bound and first motion candidate is resolved.
    DepthMotionClassifier copy = original;
    copy.OnDraw(120, 1);
    copy.OnDraw(240, 1);

    const auto origResult = original.EndFrame();
    const auto copyResult = copy.EndFrame();
    Check(origResult.depth.valid == 0 && origResult.motionVectors.drawCalls == 1,
          "Draws on a copied classifier never mutate the original instance");
    Check(copyResult.depth.valid == 1 && copyResult.depth.sceneDrawCalls == 2 && copyResult.motionVectors.drawCalls == 3,
          "Copied classifier updates its own depth and motion candidate storage");
}

} // namespace

int main() {
    TestFormatClassification();
    TestCaptureRebinding();
    TestCaptureSelectionPolicy();
    TestBuiltInForwardZAndUiPreClear();
    TestUrpHdrpReverseZAndMotionVectors();
    TestCustomSrpHalfResMotionAndSinglePassStereo();
    TestOpenXrDepthAndSpaceWarpHandoff();
    TestCopySafetyMidFrame();
    std::printf("NativeDepthMotionClassifierContract: ALL PASSED\n");
    return 0;
}
