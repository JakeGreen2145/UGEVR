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
                          uint32_t width, uint32_t height, DXGI_FORMAT format, SceneColor scene, bool depthEnabled) {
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
                            depthEnabled ? &binding.depth : nullptr};
    if (!detail::SessionCore::Create(*this, binding, system, &gpu, targets, binding.format)) return false;
    if (format != DXGI_FORMAT_UNKNOWN && format != binding.format) binding.fallback = scene;
    binding.width = width;
    binding.height = height;
    status.depthEnabled = binding.depth != nullptr;
    return true;
}

bool D3D11Session::AttachInput(std::unique_ptr<SessionInput> requested) noexcept {
    if (!requested || input || !binding.session || status.state != XR_SESSION_STATE_UNKNOWN) return false;
    input = std::move(requested);
    const auto result = input->Attach(instance, binding.session, binding.space);
    if (result == XR_SUCCESS) return true;
    status.inputFailure = result;
    return Retire(Stage::Configuration, result);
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
    if (binding.depth) status.destroyDepth = xr.destroyColor(binding.depth);
    detail::SessionCore::DestroyTargets(xr, binding, status);
    binding = {};
    device.Reset();
}

bool D3D11Session::Retire(Stage reason, std::optional<XrResult> failure, Restart restart) noexcept {
    status.reason = reason;
    status.failure = failure;
    status.restart = failure == XR_ERROR_INSTANCE_LOST ? Restart::Instance : restart;
    Close();
    return false;
}

void D3D11Session::Stop() noexcept {
    status.stopped = true;
    Close();
}

bool D3D11Session::StartFrames() {
    frame.emplace(xr.frames, binding, counter + 1);
    frame->localChange = localChange;
    const auto result = frame->Initialize();
    return result == XR_SUCCESS || Retire(Stage::Images, result,
        result == XR_ERROR_GRAPHICS_DEVICE_INVALID ? Restart::Device : Restart::Session);
}

bool D3D11Session::EndFrames() noexcept {
    Invalidate();
    const auto result = xr.end(binding.session);
    return result == XR_SUCCESS || Retire(Stage::End, result);
}

bool D3D11Session::ReferenceChange(XrTime time) {
    // One outstanding boundary. Overlapping changes require a fresh session.
    if (time <= 0 || localChange || counter == UINT64_MAX) return Retire(Stage::ReferenceChange);
    localChange = time;
    if (frame) frame->localChange = localChange;
    return true;
}

bool D3D11Session::Poll() {
    return binding.session && detail::SessionCore::Poll(*this, binding.session, input.get(), frame.has_value());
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

StereoReport D3D11Session::Observe(StereoReport report) noexcept {
    const auto& p = report.protocol;
    if (p.teardownRequired) {
        const auto failure = p.Failure();
        if (!status.inputFailure) status.failedFrameCall = failure.call;
        Retire(Stage::Frame, status.inputFailure ? status.inputFailure : detail::ResultOf(failure),
               detail::FrameRestart(failure, report.transfer == TransferResult::DeviceLost));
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
