#pragma once
#include "OpenXRFrame.h"
#include "../vendor/openxr/openxr.h"
#include <array>
#include <cmath>
#include <vector>

namespace ugevr::openxr {

// Populated by the owning instance. Neither dispatch nor frame operations
// depend on the graphics API used to write the two image slices.
struct Dispatch {
    PFN_xrEnumerateSwapchainImages enumerate;
    PFN_xrWaitFrame wait;
    PFN_xrBeginFrame begin;
    PFN_xrLocateViews locate;
    PFN_xrAcquireSwapchainImage acquire;
    PFN_xrWaitSwapchainImage waitImage;
    PFN_xrReleaseSwapchainImage release;
    PFN_xrEndFrame end;

    bool Complete() const noexcept {
        return enumerate && wait && begin && locate && acquire && waitImage && release && end;
    }
};

namespace detail {
inline bool Consecutive(const Frame& previous, const Frame& frame) noexcept {
    return previous.generation == frame.generation && previous.number + 1 == frame.number &&
        previous.displayTime > 0 && frame.displayTime > previous.displayTime &&
        frame.displayTime - previous.displayTime <= 100'000'000;
}

inline bool ContinuousPose(const XrPosef& a, const XrPosef& b) noexcept {
    const auto& p = a.position;
    const auto& q = b.position;
    float x = p.x - q.x, y = p.y - q.y, z = p.z - q.z;
    const auto& r = a.orientation;
    const auto& s = b.orientation;
    auto dot = [](const XrQuaternionf& u, const XrQuaternionf& v) {
        return u.x*v.x + u.y*v.y + u.z*v.z + u.w*v.w;
    };
    // Treat jumps over one metre or 45 degrees as a cut.
    return x*x + y*y + z*z <= 1.f && std::abs(dot(r, r) - 1.f) < .001f &&
        std::abs(dot(s, s) - 1.f) < .001f && std::abs(dot(r, s)) >= .92388f;
}

template<class Transfer>
struct StereoReport {
    Report protocol;
    std::optional<uint32_t> index;
    std::optional<Transfer> transfer;
};

struct Swapchain final : ImageAdapter {
    const Dispatch& xr;
    XrSwapchain handle;
    std::optional<uint32_t> index;

    Swapchain(const Dispatch& frameDispatch, XrSwapchain chain) noexcept : xr(frameDispatch), handle(chain) {}

    int32_t Acquire(uint32_t& value) noexcept override {
        XrSwapchainImageAcquireInfo info{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
        auto result = xr.acquire(handle, &info, &value);
        if (XR_SUCCEEDED(result)) index = value;
        return result;
    }
    int32_t WaitImage(int64_t timeout) noexcept override {
        XrSwapchainImageWaitInfo info{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, nullptr, timeout};
        return xr.waitImage(handle, &info);
    }
    int32_t Release() noexcept override {
        XrSwapchainImageReleaseInfo info{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
        return xr.release(handle, &info);
    }
};

// All next pointers must remain alive until xrEndFrame returns.
struct Projection {
    XrCompositionLayerProjectionView pair[2];
    XrCompositionLayerDepthInfoKHR depth[2];
    XrCompositionLayerSpaceWarpInfoFB warp[2];

    // Publish only complete pairs. The order of the per-eye extension
    // chain is shared by locally copied and externally submitted depth.
    void Attach(bool hasDepth, bool hasWarp = false) noexcept {
        for (unsigned i = 0; i < 2; ++i) {
            pair[i].next = hasWarp ? &warp[i] : nullptr;
            if (hasDepth) {
                depth[i].next = pair[i].next;
                pair[i].next = &depth[i];
            }
        }
    }
};

template<class Binding, class Image, class Source, class Transfer>
class StereoFrame : protected Adapter {
public:
    [[nodiscard]] StereoReport<Transfer> Run(uint64_t generation, uint64_t number, Source& producer) noexcept {
        if (images.empty()) return {{{generation, number, 0}}, {}, {}};
        auto report = loop.Predict(generation, number);
        if (report.outcome != Outcome::Predicted) return {report, {}, {}};
        return Finish(report.frame, &producer);
    }

    [[nodiscard]] Report Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& predicted,
                                 bool* positionTracked = nullptr) noexcept {
        if (positionTracked) *positionTracked = false;
        if (images.empty()) return {{generation, number, 0}};
        auto report = loop.Predict(generation, number);
        if (report.outcome == Outcome::Predicted) {
            predicted = views;
            if (positionTracked) *positionTracked = trackedPosition;
        }
        return report;
    }

    [[nodiscard]] Report FailPrediction(const Frame& frame, XrResult reason) noexcept {
        return loop.FailPrediction(frame, reason);
    }

    [[nodiscard]] StereoReport<Transfer> Finish(const Frame& frame, Source* producer) noexcept {
        source = producer;
        color.index.reset();
        transfer.reset();
        auto report = loop.Finish(frame, producer != nullptr);
        source = nullptr;
        if ((color.index && *color.index >= images.size()) || transfer == Transfer::DeviceLost ||
            TransferFailed(report)) {
            report.teardownRequired = true;
            loop.Stop();
        }
        return {report, color.index, transfer};
    }

protected:
    StereoFrame(Dispatch frameDispatch, Binding binding, uint64_t generation) noexcept
        : xr(frameDispatch), owner(binding), loop(*this, generation), color(xr, owner.color) {}

    XrResult Enumerate(XrSwapchain chain, XrStructureType type, std::vector<Image>& table) const {
        uint32_t count = 0;
        auto result = xr.enumerate(chain, 0, &count, nullptr);
        if (result != XR_SUCCESS) return result;
        if (!count) return XR_ERROR_RUNTIME_FAILURE;
        table.assign(count, Image{type});
        uint32_t written = 0;
        result = xr.enumerate(chain, count, &written,
            reinterpret_cast<XrSwapchainImageBaseHeader*>(table.data()));
        if (result != XR_SUCCESS) return result;
        if (written != count) return XR_ERROR_RUNTIME_FAILURE;
        for (const auto& image : table) if (!image.texture) return XR_ERROR_RUNTIME_FAILURE;
        return XR_SUCCESS;
    }

    // Reject even an unselected runtime image before borrowing producer inputs.
    template<class Texture>
    static bool Aliases(const std::vector<Image>& table, Texture* left, Texture* right) noexcept {
        for (const auto& image : table)
            if (left == image.texture || right == image.texture) return true;
        return false;
    }

    const Dispatch xr;
    const Binding owner;
    FrameLoop loop;
    XrTime localChange = 0;
    std::vector<Image> images;
    std::array<XrView, 2> views{};
    XrExtent2Di extent{};
    bool trackingContinuous = false;
    bool ViewsContinuous() const noexcept {
        if (!trackingContinuous) return false;
        for (unsigned i = 0; i < 2; ++i) {
            if (!ContinuousPose(previousViews[i].pose, views[i].pose)) return false;
            const auto& a = previousViews[i].fov;
            const auto& b = views[i].fov;
            if (a.angleLeft != b.angleLeft || a.angleRight != b.angleRight ||
                a.angleUp != b.angleUp || a.angleDown != b.angleDown) return false;
        }
        return true;
    }
    std::array<XrView, 2> previousViews{};
    Source* source = nullptr;
    std::optional<Transfer> transfer;

private:
    Swapchain color;
    bool trackedPosition = false;
    virtual bool TransferFailed(const Report&) const noexcept = 0;
    virtual void ChainExtensions(const Frame&, Projection&) noexcept = 0;

    int32_t WaitFrame(int64_t& time, bool& render) noexcept override {
        XrFrameWaitInfo info{XR_TYPE_FRAME_WAIT_INFO};
        XrFrameState frameState{XR_TYPE_FRAME_STATE};
        auto result = xr.wait(owner.session, &info, &frameState);
        if (XR_SUCCEEDED(result)) {
            time = frameState.predictedDisplayTime;
            // Do not render across a pending LOCAL calibration boundary.
            render = frameState.shouldRender == XR_TRUE && (!localChange || time < localChange);
        }
        return result;
    }

    int32_t BeginFrame() noexcept override {
        XrFrameBeginInfo info{XR_TYPE_FRAME_BEGIN_INFO};
        const auto result = xr.begin(owner.session, &info);
        if (result == XR_FRAME_DISCARDED) previousViews = {};
        return result;
    }

    int32_t LocateStereo(const Frame& frame, bool& viewsValid) noexcept override {
        XrViewLocateInfo info{XR_TYPE_VIEW_LOCATE_INFO, nullptr,
            XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, frame.displayTime, owner.space};
        XrViewState viewState{XR_TYPE_VIEW_STATE};
        views.fill(XrView{XR_TYPE_VIEW});
        uint32_t count = 0;
        auto result = xr.locate(owner.session, &info, &viewState, 2, &count, views.data());
        constexpr auto required = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
        viewsValid = result == XR_SUCCESS && count == 2 && (viewState.viewStateFlags & required) == required;
        constexpr auto bothTracked = XR_VIEW_STATE_POSITION_TRACKED_BIT | XR_VIEW_STATE_ORIENTATION_TRACKED_BIT;
        trackingContinuous = viewsValid && (viewState.viewStateFlags & bothTracked) == bothTracked;
        trackedPosition = viewsValid && (viewState.viewStateFlags & XR_VIEW_STATE_POSITION_TRACKED_BIT) != 0;
        return result;
    }

    int32_t Acquire(uint32_t& index) noexcept override { return color.Acquire(index); }
    int32_t WaitImage(int64_t timeout) noexcept override { return color.WaitImage(timeout); }
    int32_t Release() noexcept override { return color.Release(); }

    int32_t EndFrame(const Frame& frame, bool project) noexcept override {
        XrFrameEndInfo info{XR_TYPE_FRAME_END_INFO, nullptr, frame.displayTime, owner.blend};
        if (!project) return xr.end(owner.session, &info);

        Projection projection;
        for (uint32_t i = 0; i < 2; ++i)
            projection.pair[i] = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW, nullptr, views[i].pose,
                views[i].fov, {owner.color, {{0, 0}, extent}, i}};
        ChainExtensions(frame, projection);
        previousViews = views;
        XrCompositionLayerProjection layer{XR_TYPE_COMPOSITION_LAYER_PROJECTION, nullptr,
            0, owner.space, 2, projection.pair};
        const auto* base = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&layer);
        info.layerCount = 1;
        info.layers = &base;
        return xr.end(owner.session, &info);
    }
};
}
}
