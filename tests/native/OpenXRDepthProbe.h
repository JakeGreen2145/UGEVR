// Extra dispatch only in the dedicated packaged matched-depth observation.
// Reuse the ordinary probe's session, prediction, color oracle and lifecycle.
namespace {
const auto depthChain = reinterpret_cast<XrSwapchain>(uintptr_t{5});
ComPtr<ID3D11Texture2D> depthImage, depthStaging;
enum class DepthPhase { Idle, Acquired, Writable, Released, Destroyed };
DepthPhase depthPhase;
unsigned matchedPairs;
// Independent fixed calibrations. Only the CPU contract builds the second
// loader. Never infer the expected convention from a submitted layer.
#ifdef UGEVR_OFFLINE_FORWARD_DEPTH
constexpr double cameraZero = .1, cameraOne = 8.;
constexpr float layerZero = .125f, layerOne = 10.f;
constexpr unsigned clearDepth = 0xffffff;
#else
constexpr double cameraZero = 10., cameraOne = .05;
constexpr unsigned clearDepth = 0;
#ifdef UGEVR_SCALED_DEPTH_PROBE
constexpr float layerZero = 12.5f, layerOne = .0625f;
#else
constexpr float layerZero = 10.f, layerOne = .05f;
#endif
#endif
#ifdef UGEVR_SCALED_DEPTH_PROBE
unsigned emptyAfterScale, sampleCount, lastSample;
float observedZero, observedOne;
#endif

XrResult XRAPI_CALL DepthExtensions(const char* layer, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    if (n && n < 2) return XR_ERROR_SIZE_INSUFFICIENT;
    auto result = xrEnumerateInstanceExtensionProperties(layer, n, count, out);
    if (result != XR_SUCCESS) return result;
    *count = 2;
    if (n) {
        strcpy_s(out[1].extensionName, XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
        out[1].extensionVersion = XR_KHR_composition_layer_depth_SPEC_VERSION;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthInstance(const XrInstanceCreateInfo* info, XrInstance* out) {
    if (info->enabledExtensionCount != 2 ||
        strcmp(info->enabledExtensionNames[1], XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME)) return Fail(Configuration);
    auto base = *info;
    base.enabledExtensionCount = 1;
    return xrCreateInstance(&base, out);
}

XrResult XRAPI_CALL DepthFormats(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    if (n && n < 2) return XR_ERROR_SIZE_INSUFFICIENT;
    auto result = xrEnumerateSwapchainFormats(s, n, count, out);
    if (result != XR_SUCCESS) return result;
    *count = 2;
    if (n) out[1] = DXGI_FORMAT_D24_UNORM_S8_UINT;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthCreate(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    if (info->format == format) return xrCreateSwapchain(s, info, out);
    if (s != session || !image || depthImage || info->format != DXGI_FORMAT_D24_UNORM_S8_UINT ||
        info->width != width || info->height != height || info->arraySize != 2 || info->sampleCount != 1 ||
        info->faceCount != 1 || info->mipCount != 1 || info->createFlags ||
        info->usageFlags != (XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT))
        return Fail(Configuration);
    D3D11_TEXTURE2D_DESC desc{width, height, 1, 2, DXGI_FORMAT_R24G8_TYPELESS, {1,0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL};
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &depthImage))) return Fail(Graphics);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.BindFlags = 0;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &depthStaging))) return Fail(Graphics);
    *out = depthChain;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthImages(XrSwapchain c, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* out) {
    if (c != depthChain) return xrEnumerateSwapchainImages(c, n, count, out);
    if (!depthImage) return Fail(Order);
    *count = 1;
    if (n) reinterpret_cast<XrSwapchainImageD3D11KHR*>(out)->texture = depthImage.Get();
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthAcquire(XrSwapchain c, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    if (c != depthChain) return xrAcquireSwapchainImage(c, info, index);
    if (phase != Phase::Writable || depthPhase != DepthPhase::Idle ||
        info->type != XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO || info->next) return Fail(Order);
    depthPhase = DepthPhase::Acquired;
    *index = 0;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthWait(XrSwapchain c, const XrSwapchainImageWaitInfo* info) {
    if (c != depthChain) return xrWaitSwapchainImage(c, info);
    if (depthPhase != DepthPhase::Acquired || info->type != XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO ||
        info->next || info->timeout != 1'000'000) return Fail(Order);
    depthPhase = DepthPhase::Writable;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DepthRelease(XrSwapchain c, const XrSwapchainImageReleaseInfo* info) {
    if (c != depthChain)
        return depthPhase == DepthPhase::Released ? xrReleaseSwapchainImage(c, info) : Fail(Order);
    if (depthPhase != DepthPhase::Writable || phase != Phase::Writable ||
        info->type != XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO || info->next) return Fail(Order);
    context->CopyResource(depthStaging.Get(), depthImage.Get());
    depthPhase = DepthPhase::Released;
    return XR_SUCCESS;
}

bool DepthPixels(unsigned eye) {
    D3D11_MAPPED_SUBRESOURCE map{};
    if (FAILED(context->Map(depthStaging.Get(), eye, D3D11_MAP_READ, 0, &map))) return false;
    // Same independently known moving cube as the color oracle. Its front face
    // is 0.395 m away. Check interior and background outside the silhouette.
    const int center = (eye ? 117 : 138) + 4 * static_cast<int>(submitted % 8) - 14;
    bool valid = true;
    for (int y = 0; y < 256; ++y) {
        auto row = reinterpret_cast<const uint32_t*>(static_cast<const BYTE*>(map.pData) + y * map.RowPitch);
        for (int x = 0; x < width; ++x) {
            auto bits = row[x] & 0xffffff;
            if (abs(x - center) <= 10 && abs(y - 128) <= 10) {
                double z = bits / 16777215.0;
                double distance = 1 / ((1 - z) / cameraZero + z / cameraOne);
                if (distance < .3949 || distance > .3951) valid = false;
#ifdef UGEVR_SCALED_DEPTH_PROBE
                // Decode the actual layer. A synthetic 16 mm lateral
                // view change at f=128 px moves this plane by 4.148 pixels.
                double submittedZ = 1 / ((1 - z) / observedZero + z / observedOne);
                double shift = 128 * .016 / submittedZ;
                if (submittedZ < .493625 || submittedZ > .493875 ||
                    shift < 4.146 || shift > 4.150) valid = false;
                lastSample = bits;
                ++sampleCount;
#endif
            } else if ((abs(x - center) > 15 || abs(y - 128) > 15) && bits != clearDepth) valid = false;
        }
    }
    context->Unmap(depthStaging.Get(), eye);
    return valid;
}

XrResult XRAPI_CALL DepthEnd(XrSession s, const XrFrameEndInfo* info) {
    if (!info || s != session || info->type != XR_TYPE_FRAME_END_INFO || info->next ||
        info->displayTime != predicted || info->environmentBlendMode != opaque) return Fail(Order);
    if (!info->layerCount && depthPhase == DepthPhase::Idle) {
#ifdef UGEVR_SCALED_DEPTH_PROBE
        // First the rejected prediction, then abandonment of the next prediction.
        if (submitted != 8 || emptyAfterScale >= 2 ||
            predicted != (9 + emptyAfterScale) * 11111111LL) return Fail(Order);
        ++emptyAfterScale;
#endif
        return xrEndFrame(s, info);
    }
    if (phase != Phase::Released || depthPhase != DepthPhase::Released) return Fail(Order);
    // Both releases are complete. A refused write still owes an empty end.
    // Reject the observation but leave the session destroyable, including
    // when the pixel or projection oracle rejects a submitted layer.
    depthPhase = DepthPhase::Idle;
    phase = Phase::Idle;
    if (!info->layerCount && !info->layers) {
        if (!failure) failure = Graphics;
        return XR_SUCCESS;
    }
    if (info->layerCount != 1 ||
        !info->layers || !info->layers[0] || info->layers[0]->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION)
        return Fail(Order);
    auto projection = *reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
    if (projection.viewCount != 2 || !projection.views) return Fail(Projection);
    XrCompositionLayerProjectionView pair[2]{};
    for (unsigned eye = 0; eye < 2; ++eye) {
        pair[eye] = projection.views[eye];
        auto z = static_cast<const XrCompositionLayerDepthInfoKHR*>(pair[eye].next);
        if (!z || z->type != XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR || z->next ||
            z->subImage.swapchain != depthChain || z->subImage.imageArrayIndex != eye ||
            memcmp(&z->subImage.imageRect, &pair[eye].subImage.imageRect, sizeof(XrRect2Di)) ||
            z->minDepth != 0 || z->maxDepth != 1 || z->nearZ != layerZero || z->farZ != layerOne) return Fail(Projection);
#ifdef UGEVR_SCALED_DEPTH_PROBE
        if (pair[eye].pose.position.x != (eye ? .032f : -.032f)) return Fail(Projection);
        observedZero = z->nearZ;
        observedOne = z->farZ;
#endif
        if (!DepthPixels(eye)) return Fail(eye ? RightPixels : LeftPixels);
        pair[eye].next = nullptr;
    }
    projection.views = pair;
    auto layer = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&projection);
    auto base = *info;
    base.layers = &layer;
    phase = Phase::Released;
    auto result = xrEndFrame(s, &base);
    if (result == XR_SUCCESS && !failure) ++matchedPairs;
    return result;
}

XrResult XRAPI_CALL DepthDestroy(XrSwapchain c) {
    if (c != depthChain) return depthPhase == DepthPhase::Destroyed ? xrDestroySwapchain(c) : Fail(Order);
    if (depthPhase != DepthPhase::Idle || !depthImage || !image) return Fail(Order);
    depthStaging.Reset();
    depthImage.Reset();
    depthPhase = DepthPhase::Destroyed;
    return XR_SUCCESS;
}
}

EXPORT int __cdecl ProbeDepthVerified() {
    return destroyed && !failure && !device && !image && !depthImage && !depthStaging &&
        depthPhase == DepthPhase::Destroyed && matchedPairs == 8 && validPairs == 8 && submitted == 8;
}

#ifdef UGEVR_SCALED_DEPTH_PROBE
EXPORT int __cdecl ProbeScaledDepth(float* nearMeters, float* farMeters, unsigned* raw, unsigned* samplesRead) {
    if (!ProbeDepthVerified() || emptyAfterScale != 2 || sampleCount != 8 * 2 * 21 * 21 ||
        !nearMeters || !farMeters || !raw || !samplesRead) return 0;
    // Keep the existing observer ABI in physical near/far order.
    *nearMeters = observedZero < observedOne ? observedZero : observedOne;
    *farMeters = observedZero < observedOne ? observedOne : observedZero;
    *raw = lastSample;
    *samplesRead = sampleCount;
    return 1;
}
#endif
