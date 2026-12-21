#include "OpenVRD3D12Mirror.h"
#include <utility>
#include <cstring>
#include <emmintrin.h>

namespace ugevr::d3d12 {
using Microsoft::WRL::ComPtr;

void CopyMirrorRgbaRow(const uint8_t* input, uint8_t* output, unsigned width, bool bgra) noexcept {
    if (!bgra) {
        std::memcpy(output, input, static_cast<size_t>(width) * 4);
        return;
    }

    const auto redBlue = _mm_set1_epi32(0x00ff00ff);
    const auto low = _mm_set1_epi32(0x000000ff);
    const auto high = _mm_set1_epi32(0x00ff0000);
    for (; width >= 4; width -= 4, input += 16, output += 16) {
        const auto pixels = _mm_loadu_si128(reinterpret_cast<const __m128i*>(input));
        const auto red = _mm_slli_epi32(_mm_and_si128(pixels, low), 16);
        const auto blue = _mm_srli_epi32(_mm_and_si128(pixels, high), 16);
        const auto greenAlpha = _mm_andnot_si128(redBlue, pixels);
        _mm_storeu_si128(reinterpret_cast<__m128i*>(output), _mm_or_si128(greenAlpha, _mm_or_si128(red, blue)));
    }
    for (; width; --width, input += 4, output += 4) {
        output[0] = input[2];
        output[1] = input[1];
        output[2] = input[0];
        output[3] = input[3];
    }
}

OpenVRD3D12Mirror::~OpenVRD3D12Mirror() {
    if (!runtime) return;
    // Implicit destruction cannot attest that a retained compositor is live,
    // even if no GPU copy was queued. Preserve unresolved custody. The admitted
    // host must keep the observer and runtime alive through explicit Finish.
    (void)device.Detach();
    (void)context.Detach();
    (void)fence.Detach();
    for (unsigned eye = 0; eye < 2; ++eye) {
        (void)sources[eye].Detach();
        (void)staging[eye].Detach();
    }
}

bool OpenVRD3D12Mirror::Snapshot(uint32_t& index) const noexcept {
    vr::Compositor_FrameTiming timing{};
    timing.m_nSize = sizeof(timing);
    if (!runtime || runtime->GetCurrentSceneFocusProcess() != pid ||
        runtime->GetLastFrameRenderer() != pid || !runtime->GetFrameTiming(&timing) ||
        !timing.m_nNumFramePresents || runtime->GetLastFrameRenderer() != pid ||
        runtime->GetCurrentSceneFocusProcess() != pid) return false;
    index = timing.m_nFrameIndex;
    return true;
}

bool OpenVRD3D12Mirror::Prepare(vr::IVRCompositor& compositor, LUID adapter,
    uint32_t sceneProcess, uint64_t created, OpenVRFrame source) noexcept {
    return Prepare(compositor, adapter, sceneProcess, created, source, false);
}

bool OpenVRD3D12Mirror::PrepareSceneDiagnostic(vr::IVRCompositor& compositor, LUID adapter,
    uint32_t sceneProcess, uint64_t created, OpenVRFrame source) noexcept {
    return Prepare(compositor, adapter, sceneProcess, created, source, false, true);
}

bool OpenVRD3D12Mirror::Prepare(vr::IVRCompositor& compositor, LUID adapter,
    uint32_t sceneProcess, uint64_t created, OpenVRFrame source, bool sample,
    bool allowCompatibleStorage) noexcept {
    using Stage = PrepareStage;
    prepare = {};
    prepare.stage = Stage::Preconditions;
    if (runtime || !sceneProcess || !created || !ValidOpenVRPattern(source)) return false;
    const auto refuse = [&](Stage stage, HRESULT error = S_OK) {
        prepare.stage = stage;
        prepare.hresult = error;
        Release();
        return false;
    };
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> matched;
    auto hr = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    if (FAILED(hr)) return refuse(Stage::Factory, hr);
    hr = factory->EnumAdapterByLuid(adapter, IID_PPV_ARGS(&matched));
    if (FAILED(hr)) return refuse(Stage::Adapter, hr);
    hr = D3D11CreateDevice(matched.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, nullptr, 0,
                          D3D11_SDK_VERSION, &device, nullptr, &context);
    if (FAILED(hr)) return refuse(Stage::Device, hr);
    runtime = &compositor;
    pid = sceneProcess;
    processCreated = created;
    sourceFrame = source;
    uncertain = false;
    LARGE_INTEGER frequency{};
    if (!QueryPerformanceFrequency(&frequency) || frequency.QuadPart <= 0) return refuse(Stage::Clock);
    qpcFrequency = static_cast<uint64_t>(frequency.QuadPart);
    tagsOnly = sample;
    D3D11_QUERY_DESC captureFence{D3D11_QUERY_EVENT, 0};
    hr = device->CreateQuery(&captureFence, &fence);
    if (FAILED(hr)) return refuse(Stage::Query, hr);

    for (unsigned eye = 0; eye < 2; ++eye) {
        prepare = {};
        prepare.eye = static_cast<int32_t>(eye);
        const auto result = runtime->GetMirrorTextureD3D11(eye ? vr::Eye_Right : vr::Eye_Left, device.Get(),
            reinterpret_cast<void**>(&views[eye]));
        prepare.compositor = result;
        if (result != vr::VRCompositorError_None || !views[eye]) return refuse(Stage::CompositorView);
        ComPtr<ID3D11Resource> resource;
        views[eye]->GetResource(&resource);
        if (!resource) return refuse(Stage::MissingResource);
        hr = resource.As(&sources[eye]);
        if (FAILED(hr)) return refuse(Stage::TextureInterface, hr);
        ComPtr<ID3D11Device> owner;
        sources[eye]->GetDevice(&owner);
        D3D11_TEXTURE2D_DESC desc{};
        sources[eye]->GetDesc(&desc);
        D3D11_SHADER_RESOURCE_VIEW_DESC view{};
        views[eye]->GetDesc(&view);
        prepare.width = desc.Width;
        prepare.height = desc.Height;
        prepare.textureFormat = desc.Format;
        prepare.viewFormat = view.Format;
        prepare.dimension = view.ViewDimension;
        if (view.ViewDimension == D3D11_SRV_DIMENSION_TEXTURE2D) {
            prepare.mostDetailedMip = view.Texture2D.MostDetailedMip;
            prepare.viewMips = view.Texture2D.MipLevels;
        }
        prepare.textureMips = desc.MipLevels;
        prepare.arraySize = desc.ArraySize;
        prepare.samples = desc.SampleDesc.Count;
        prepare.quality = desc.SampleDesc.Quality;
        prepare.usage = desc.Usage;
        prepare.bind = desc.BindFlags;
        prepare.cpu = desc.CPUAccessFlags;
        prepare.misc = desc.MiscFlags;
        if (owner.Get() != device.Get()) return refuse(Stage::TextureDevice);
        if (!MirrorExtentSupported(desc.Width, desc.Height) || desc.SampleDesc.Count != 1 ||
            desc.SampleDesc.Quality || desc.ArraySize != 1 || !desc.MipLevels ||
            view.ViewDimension != D3D11_SRV_DIMENSION_TEXTURE2D || view.Texture2D.MostDetailedMip != 0 ||
            !view.Texture2D.MipLevels || (view.Texture2D.MipLevels != UINT_MAX && view.Texture2D.MipLevels > desc.MipLevels))
            return refuse(Stage::Layout);
        const auto legacyFormat = desc.Format == view.Format &&
            (view.Format == DXGI_FORMAT_R8G8B8A8_UNORM || view.Format == DXGI_FORMAT_B8G8R8A8_UNORM);
        if (!(allowCompatibleStorage ? CompatibleMirrorView(desc.Format, view.Format) : legacyFormat))
            return refuse(Stage::Format);
        if (eye && (width != desc.Width || height != desc.Height)) return refuse(Stage::EyeExtent);
        width = desc.Width;
        height = desc.Height;
        // Preserve the typed view for interpretation, and copy bytes into staging
        // with exactly the source's storage format. This performs no gamma conversion.
        format[eye] = view.Format;
        const D3D11_TEXTURE2D_DESC one{sample ? 3u : width, sample ? 1u : height, 1, 1, desc.Format, {1, 0},
                                      D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ, 0};
        hr = device->CreateTexture2D(&one, nullptr, &staging[eye]);
        if (FAILED(hr)) return refuse(Stage::Staging, hr);
    }
    if (views[0] == views[1] || sources[0].Get() == sources[1].Get()) return refuse(Stage::AliasedEyes);
    try {
        if (!sample) for (auto& pixels : cpuPixels) pixels.resize(static_cast<size_t>(width) * height * 4);
    } catch (...) { return refuse(Stage::CpuAllocation, E_OUTOFMEMORY); }
    prepare.stage = Stage::Ready;
    return true;
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::StartPrepared(uint32_t priorPresent,
    PresentLookup lookup, void* lookupContext) noexcept {
    if (!lookup || tagsOnly) return Result::Refused;
    return Queue(priorPresent, lookup, lookupContext);
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::StartSceneDiagnostic(uint32_t priorPresent) noexcept {
    if (tagsOnly) return Result::Refused;
    return Queue(priorPresent, nullptr, nullptr);
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::Queue(uint32_t priorPresent,
    PresentLookup lookup, void* lookupContext) noexcept {
    if (!runtime || copied || FAILED(device->GetDeviceRemovedReason())) return Result::Refused;
    uint32_t expectedPresent{};
    if (lookup && (!lookup(lookupContext, &expectedPresent) || expectedPresent <= priorPresent))
        return Result::Refused;
    LARGE_INTEGER stamp{};
    if (!QueryPerformanceCounter(&stamp) || stamp.QuadPart <= 0) return Result::Refused;
    openingQpc = static_cast<uint64_t>(stamp.QuadPart);
    opening = std::chrono::steady_clock::now();
    if (!Snapshot(frame) || frame <= priorPresent || (lookup && frame != expectedPresent)) return Result::Refused;
    for (unsigned eye = 0; eye < 2; ++eye) {
        if (!tagsOnly) {
            context->CopySubresourceRegion(staging[eye].Get(), 0, 0, 0, 0, sources[eye].Get(), 0, nullptr);
            continue;
        }
        for (unsigned band = 0; band < 3; ++band) {
            const auto x = (2 * band + 1) * width / 6, y = height / 2;
            const D3D11_BOX box{x, y, 0, x + 1, y + 1, 1};
            context->CopySubresourceRegion(staging[eye].Get(), 0, band, 0, 0, sources[eye].Get(), 0, &box);
        }
    }
    afterCopies = 0;
    uncertain = !Snapshot(afterCopies) || afterCopies != frame;
    queueBracketUs = std::chrono::duration_cast<std::chrono::microseconds>(
        std::chrono::steady_clock::now() - opening).count();
    context->End(fence.Get());
    context->Flush();
    copied = true;
    deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
    return Result::Pending;
}

OpenVRD3D12Mirror::Result OpenVRD3D12Mirror::Finish(Evidence& evidence) noexcept {
    if (!copied || !runtime) return Result::Refused;
    BOOL done = FALSE;
    const auto completed = context->GetData(fence.Get(), &done, sizeof(done), D3D11_ASYNC_GETDATA_DONOTFLUSH);
    if (FAILED(completed) || FAILED(device->GetDeviceRemovedReason()) ||
        std::chrono::steady_clock::now() >= deadline) uncertain = true;
    if (completed != S_OK || !done || FAILED(device->GetDeviceRemovedReason())) return uncertain ? Result::Held : Result::Pending;
    copied = false;
    uint32_t index{};
    Evidence captured{pid, frame, afterCopies, 0, processCreated, queueBracketUs, 0, openingQpc, 0, qpcFrequency, sourceFrame, width, height, {format[0], format[1]}, {}, {}};
    bool accepted = !uncertain && Snapshot(index) && frame == index;
    for (unsigned eye = 0; accepted && eye < 2; ++eye) {
        auto& pixels = cpuPixels[eye];
        D3D11_MAPPED_SUBRESOURCE bytes{};
        if (FAILED(context->Map(staging[eye].Get(), 0, D3D11_MAP_READ, 0, &bytes))) {
            accepted = false;
            break;
        }
        const auto* p = static_cast<const uint8_t*>(bytes.pData);
        if (!p || bytes.RowPitch < (tagsOnly ? 12u : width * 4)) accepted = false;
        else if (tagsOnly) {
            std::array<uint8_t, 12> row{};
            CopyMirrorRgbaRow(p, row.data(), 3, (format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM ||
                         format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB));
            for (unsigned band = 0; band < 3; ++band)
                std::memcpy(captured.rgba[eye][band].data(), row.data() + band * 4, 4);
        } else {
            const bool bgra = (format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM ||
                         format[eye] == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB);
            for (unsigned row = 0; row < height; ++row) {
                const auto* input = p + static_cast<size_t>(row) * bytes.RowPitch;
                auto* output = pixels.data() + static_cast<size_t>(row) * width * 4;
                CopyMirrorRgbaRow(input, output, width, bgra);
            }
            for (unsigned band = 0; band < 3; ++band) {
                const auto column = (2 * band + 1) * width / 6;
                const auto* sample = pixels.data() + (static_cast<size_t>(height / 2) * width + column) * 4;
                captured.rgba[eye][band] = {sample[0], sample[1], sample[2], sample[3]};
            }
        }
        context->Unmap(staging[eye].Get(), 0);
    }
    accepted = accepted && Snapshot(captured.afterRead) && frame == captured.afterRead && MatchPixels(sourceFrame, captured);
    LARGE_INTEGER stamp{};
    accepted = accepted && QueryPerformanceCounter(&stamp) && stamp.QuadPart > 0 &&
        static_cast<uint64_t>(stamp.QuadPart) >= openingQpc;
    if (accepted) captured.closingQpc = static_cast<uint64_t>(stamp.QuadPart);
    captured.fullBracketUs = std::chrono::duration_cast<std::chrono::microseconds>(
        std::chrono::steady_clock::now() - opening).count();
    if (accepted) captured.pixels = std::move(cpuPixels);
    Release();
    if (!accepted) return Result::Refused;
    evidence = std::move(captured);
    return Result::Complete;
}

bool OpenVRD3D12Mirror::ReleaseUnqueued(vr::IVRCompositor* confirmed) noexcept {
    if (copied || (runtime && runtime != confirmed)) return false;
    Release();
    return true;
}

void OpenVRD3D12Mirror::Release() noexcept {
    for (unsigned eye = 0; eye < 2; ++eye) {
        sources[eye].Reset();
        if (views[eye]) runtime->ReleaseMirrorTextureD3D11(views[eye]);
        views[eye] = nullptr;
        staging[eye].Reset();
        cpuPixels[eye].clear();
    }
    runtime = nullptr;
    fence.Reset();
    context.Reset();
    device.Reset();
}
}
