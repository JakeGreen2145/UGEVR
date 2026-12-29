#include "OpenXRD3D11Session.h"

namespace ugevr::openxr {
namespace {
bool Matches(ID3D11Device* device, const XrGraphicsRequirementsD3D11KHR& required) {
    Microsoft::WRL::ComPtr<IDXGIDevice> dxgi;
    Microsoft::WRL::ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    return device->GetFeatureLevel() >= required.minFeatureLevel &&
        SUCCEEDED(device->GetDeviceRemovedReason()) &&
        SUCCEEDED(device->QueryInterface(IID_PPV_ARGS(&dxgi))) &&
        SUCCEEDED(dxgi->GetAdapter(&adapter)) && SUCCEEDED(adapter->GetDesc(&desc)) &&
        desc.AdapterLuid.HighPart == required.adapterLuid.HighPart &&
        desc.AdapterLuid.LowPart == required.adapterLuid.LowPart;
}
}

bool D3D11Session::Create(XrInstance owner, XrSystemId system, ID3D11Device* graphics,
                          uint32_t width, uint32_t height, DXGI_FORMAT format, SceneColor scene, bool depthEnabled,
                          XrExtent2Di warpExtent) {
    if (instance || status.stopped || status.reason != Stage::None) return false;
    if (!owner || !system || !graphics || !width || !height ||
        width > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION || height > D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION ||
        !detail::ValidSession(xr, format))
        return Retire(Stage::Configuration, XR_ERROR_VALIDATION_FAILURE);

    instance = owner;
    XrGraphicsRequirementsD3D11KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR};
    auto result = xr.requirements(instance, system, &requirements);
    if (result != XR_SUCCESS) return Retire(Stage::Requirements, result);
    if (!Matches(graphics, requirements))
        return Retire(Stage::Device, XR_ERROR_GRAPHICS_DEVICE_INVALID, Restart::Device);

    device = graphics;
    binding.device = graphics;
    XrGraphicsBindingD3D11KHR gpu{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR, nullptr, graphics};
    detail::Targets targets{width, height, format, 0, scene != SceneColor::Exact,
                            depthEnabled ? &binding.depth : nullptr,
                            warpExtent.width > 0 && warpExtent.height > 0 ? &binding.warpFormat : nullptr,
                            scene == SceneColor::Gamma};
    if (!detail::SessionCore::Create(*this, binding, system, &gpu, targets, binding.format)) return false;
    if (format != DXGI_FORMAT_UNKNOWN && format != binding.format) binding.fallback = scene;
    binding.width = width;
    binding.height = height;
    status.depthEnabled = binding.depth != XR_NULL_HANDLE;
    binding.warpExtent = warpExtent;
    return true;
}

void D3D11Session::DestroyWarpTargets() noexcept {
    if (binding.warpDepth) status.destroyWarpDepth = xr.destroyColor(binding.warpDepth);
    if (binding.motion) status.destroyMotion = xr.destroyColor(binding.motion);
    binding.warpDepth = binding.motion = XR_NULL_HANDLE;
}

bool D3D11Session::CreateWarpTargets() {
    XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
        XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT,
        DXGI_FORMAT_R16G16B16A16_FLOAT, 1, static_cast<uint32_t>(binding.warpExtent.width),
        static_cast<uint32_t>(binding.warpExtent.height), 1, 2, 1};
    auto create = [&](XrSwapchain& target) {
        XrSwapchain handle{};
        auto result = detail::CreateHandle(xr.createColor, binding.session, info, handle);
        if (handle && (handle == binding.color || handle == binding.depth || handle == binding.motion))
            return XR_ERROR_RUNTIME_FAILURE;
        target = handle;
        return result;
    };
    auto result = create(binding.motion);
    if (result == XR_SUCCESS) {
        info.usageFlags = XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT;
        info.format = binding.warpFormat;
        result = create(binding.warpDepth);
    }
    if (result != XR_SUCCESS) {
        DestroyWarpTargets();
        if (result == XR_ERROR_INSTANCE_LOST || result == XR_ERROR_SESSION_LOST ||
            result == XR_SESSION_LOSS_PENDING || status.destroyMotion.value_or(XR_SUCCESS) != XR_SUCCESS ||
            status.destroyWarpDepth.value_or(XR_SUCCESS) != XR_SUCCESS)
            return Retire(Stage::Depth, result);
    }
    return true;
}

bool D3D11Session::AttachInput(std::unique_ptr<SessionInput> requested) noexcept {
    return detail::SessionCore::AttachInput(*this, binding, input, std::move(requested));
}

void D3D11Session::Invalidate() noexcept {
    if (input) input->Cancel();
    status.generation = 0;
    if (frame) frame->Stop();
    frame.reset();
}

void D3D11Session::Close() noexcept {
    Invalidate();
    detail::SessionCore::CloseInput(input, status);
    DestroyWarpTargets();
    if (binding.depth) status.destroyDepth = xr.destroyColor(binding.depth);
    detail::SessionCore::DestroyTargets(xr, binding, status);
    binding = {};
    device.Reset();
}

bool D3D11Session::Retire(Stage reason, std::optional<XrResult> failure, Restart restart) noexcept {
    status.RecordFailure(reason, failure, restart);
    Close();
    return false;
}

void D3D11Session::Stop() noexcept {
    status.stopped = true;
    Close();
}

bool D3D11Session::StartFrames() {
    if (binding.warpFormat != DXGI_FORMAT_UNKNOWN && !CreateWarpTargets())
        return false;
    frame.emplace(xr.frames, binding, counter + 1);
    frame->localChange = localChange;
    const auto result = frame->Initialize();
    status.warpEnabled = frame->WarpEnabled();
    status.warpSubmitted = false;
    status.lastWarpOutcome = WarpOutcome::None;
    status.lastWarpGeneration = 0;
    status.lastWarpFrame = 0;
    if (result == XR_SUCCESS && !status.warpEnabled && binding.motion) {
        DestroyWarpTargets();
        if (status.destroyMotion != XR_SUCCESS || status.destroyWarpDepth != XR_SUCCESS)
            return Retire(Stage::Depth, XR_ERROR_RUNTIME_FAILURE);
    }
    return result == XR_SUCCESS || Retire(Stage::Images, result,
        result == XR_ERROR_GRAPHICS_DEVICE_INVALID ? Restart::Device : Restart::Session);
}

bool D3D11Session::EndFrames() noexcept {
    Invalidate();
    const auto result = xr.end(binding.session);
    if (result != XR_SUCCESS) return Retire(Stage::End, result);
    if (status.warpEnabled) {
        DestroyWarpTargets();
        status.warpEnabled = false;
        status.lastWarpOutcome = WarpOutcome::None;
        status.lastWarpGeneration = 0;
        status.lastWarpFrame = 0;
        if (status.destroyMotion != XR_SUCCESS || status.destroyWarpDepth != XR_SUCCESS)
            return Retire(Stage::Depth, XR_ERROR_RUNTIME_FAILURE);
    }
    return true;
}

bool D3D11Session::ReferenceChange(XrTime time) {
    // One outstanding boundary. Overlapping changes require a fresh session.
    if (time <= 0 || localChange || counter == UINT64_MAX) return Retire(Stage::ReferenceChange);
    localChange = time;
    if (frame) frame->localChange = localChange;
    return true;
}

bool D3D11Session::Poll() {
    const auto previous = status.state;
    bool polled = binding.session && detail::SessionCore::Poll(*this, binding.session, input.get(), frame.has_value());
    if (frame && status.state != previous) frame->ResetWarpHistory();
    return polled;
}

Report D3D11Session::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& views) noexcept {
    auto report = frame->Predict(generation, number, views);
    if (report.outcome == Outcome::Predicted)
        for (uint32_t eye = 0; eye < 2; ++eye)
            masks[eye].Update(getVisibilityMask, binding.session, generation, eye, views[eye].fov);
    if (!input || report.outcome == Outcome::Stale) return report;
    if (report.outcome != Outcome::Predicted || status.state != XR_SESSION_STATE_FOCUSED) {
        input->Cancel();
        return report;
    }
    const auto result = input->Sample(report.frame);
    if (result != XR_SUCCESS) {
        status.inputFailure = result;
        return frame->FailPrediction(report.frame, result);
    }
    return report;
}

StereoReport D3D11Session::Run(uint64_t generation, uint64_t number, StereoSource& source) noexcept {
    if (!frame) return {{{generation, number, 0}}, {}, {}};
    if (!input) return Observe(frame->Run(generation, number, source));
    std::array<XrView, 2> views{};
    auto report = Predict(generation, number, views);
    if (report.outcome != Outcome::Predicted) return Observe({report, {}, {}});
    return Observe(frame->Finish(report.frame, &source));
}

StereoReport D3D11Session::Observe(StereoReport report, uint32_t requestedWarpContinuity) noexcept {
    const auto& p = report.protocol;
    if (frame && p.outcome == Outcome::Submitted) {
        if (frame->WarpSubmitted()) status.warpSubmitted = true;
        status.lastWarpGeneration = p.frame.generation;
        status.lastWarpFrame = p.frame.number;
        if (!frame->WarpEnabled() || requestedWarpContinuity == 0) {
            status.lastWarpOutcome = WarpOutcome::None;
        } else if (requestedWarpContinuity == 1) {
            status.lastWarpOutcome = frame->seed ? WarpOutcome::Seeded : WarpOutcome::Rejected;
        } else if (requestedWarpContinuity == 2) {
            status.lastWarpOutcome = frame->converted ? WarpOutcome::Submitted : WarpOutcome::Rejected;
        } else {
            status.lastWarpOutcome = WarpOutcome::Rejected;
        }
    } else if (frame && requestedWarpContinuity != 0 &&
               p.outcome != Outcome::Predicted && p.outcome != Outcome::Stale) {
        status.lastWarpGeneration = p.frame.generation;
        status.lastWarpFrame = p.frame.number;
        status.lastWarpOutcome = WarpOutcome::Rejected;
    }
    if (p.teardownRequired) {
        detail::SessionCore::FailFrame(*this, p, report.transfer == TransferResult::DeviceLost);
    } else if (frame && localChange && p.outcome == Outcome::Skipped && p.frame.displayTime >= localChange) {
        // WaitFrame suppressed rendering and xrEndFrame succeeded without a layer.
        if (counter == UINT64_MAX || !frame->loop.AdvanceGeneration(counter + 1)) {
            Retire(Stage::ReferenceChange);
        } else {
            status.generation = ++counter;
            frame->localChange = localChange = 0;
        }
    }
    return report;
}

}
