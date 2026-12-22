#pragma once
#include "OpenVRD3D12Pattern.h"
#include <d3d11.h>
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <array>
#include <chrono>
#include <vector>

namespace ugevr::d3d12 {

inline bool MirrorExtentSupported(uint32_t width, uint32_t height) noexcept {
    return width >= 6 && width <= 2048 && height >= 4 && height <= 2048;
}

inline bool CompatibleMirrorView(DXGI_FORMAT texture, DXGI_FORMAT view) noexcept {
    switch (view) {
    case DXGI_FORMAT_R8G8B8A8_UNORM:
    case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
        return texture == view || texture == DXGI_FORMAT_R8G8B8A8_TYPELESS;
    case DXGI_FORMAT_B8G8R8A8_UNORM:
    case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        return texture == view || texture == DXGI_FORMAT_B8G8R8A8_TYPELESS;
    default:
        return false;
    }
}

inline bool ObserverMirrorView(DXGI_FORMAT texture, DXGI_FORMAT view) noexcept {
    return (texture == view && (view == DXGI_FORMAT_R8G8B8A8_UNORM || view == DXGI_FORMAT_B8G8R8A8_UNORM)) ||
        (texture == DXGI_FORMAT_R8G8B8A8_TYPELESS && view == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB);
}

inline bool PresentAdvanced(uint32_t original, bool valid, uint32_t observed) noexcept {
    return valid && original != 0 && observed > original;
}

// Bound the optional in-call polling window without changing the GPU query's
// own deadline. Pending keeps its original custody and is never a retry.
template<class Poll, class Now, class Yield>
auto PollSameIssuer(Poll poll, Now now, Yield yield, std::chrono::microseconds budget, decltype(poll()) pending) {
    const auto end = now() + budget;
    auto result = poll();
    while (result == pending && now() < end) {
        yield();
        if (now() >= end) break;
        result = poll();
    }
    return result;
}

// Copies exactly width pixels. Pitch and buffer bounds are checked by the mapper.
void CopyMirrorRgbaRow(const uint8_t* input, uint8_t* output, unsigned width, bool bgra) noexcept;

// The binding owner keeps the authenticated compositor alive until Finish.
// The capture produces an observation only, never a D3D12 retirement proof.
class OpenVRIndependentPresenter;

class OpenVRD3D12Mirror final {
public:
    enum class Result { Refused, Pending, Complete, Held, Retry };
    enum class PrepareStage : int32_t {
        Ready, Preconditions, Factory, Adapter, Device, Clock, Query, CompositorView,
        MissingResource, TextureInterface, TextureDevice, Layout, Format, EyeExtent,
        Staging, AliasedEyes, CpuAllocation
    };
    struct PrepareDiagnostic {
        PrepareStage stage{};
        int32_t eye{-1}, hresult{}, compositor{};
        uint32_t width{}, height{}, textureFormat{}, viewFormat{}, dimension{}, mostDetailedMip{},
            viewMips{}, textureMips{}, arraySize{}, samples{}, quality{}, usage{}, bind{}, cpu{}, misc{};
    };
    const PrepareDiagnostic& LastPrepare() const noexcept { return prepare; }

    enum class CaptureStage : int32_t {
        None, Device, OpeningClock, OpeningSnapshot, OpeningIndex, AfterCopiesSnapshot, AfterCopiesIndex,
        Query, QueryDeadline, GpuReadySnapshot, GpuReadyIndex, Map, MapLayout,
        AfterReadSnapshot, AfterReadIndex, Tags, ClosingClock, PeerLost
    };
    struct CaptureDiagnostic {
        CaptureStage firstRefusal{};
        int32_t queryResult{}, deviceStatus{}, mapResult{};
        uint32_t openingIndex{}, afterCopiesIndex{}, gpuReadyIndex{}, afterReadIndex{}, tagsReadMask{};
        uint32_t attempt{}, firstAttempt{};
        uint64_t openingQpc{}, afterCopiesQpc{}, gpuReadyQpc{}, afterReadQpc{}, qpcFrequency{};
        std::array<uint8_t, 24> observedTags{}, expectedTags{};
    };
    const CaptureDiagnostic& LastCapture() const noexcept { return diagnostic; }

    struct Evidence {
        uint32_t process, presentedIndex, afterCopies, afterRead;
        uint64_t processCreated, queueBracketUs, fullBracketUs, openingQpc, closingQpc, qpcFrequency;
        OpenVRFrame source;
        uint32_t width, height;
        std::array<DXGI_FORMAT, 2> formats;
        std::array<std::vector<uint8_t>, 2> pixels; // tightly packed RGBA8
        std::array<std::array<std::array<uint8_t, 4>, 3>, 2> rgba;
    };

    ~OpenVRD3D12Mirror();
    OpenVRD3D12Mirror() = default;
    OpenVRD3D12Mirror(const OpenVRD3D12Mirror&) = delete;
    OpenVRD3D12Mirror& operator=(const OpenVRD3D12Mirror&) = delete;

    // Read a pre-attested association without waiting or reentering the owner.
    using PresentLookup = bool (*)(void*, uint32_t*);
    bool Prepare(vr::IVRCompositor& compositor, LUID adapter, uint32_t sceneProcess,
                 uint64_t processCreated, OpenVRFrame source) noexcept;
    bool PrepareSceneDiagnostic(vr::IVRCompositor&, LUID, uint32_t, uint64_t, OpenVRFrame) noexcept;
    Result StartPrepared(uint32_t priorPresent, PresentLookup lookup, void* lookupContext) noexcept;
    // Same-client diagnostic only. No independent association is inferred.
    Result StartSceneDiagnostic(uint32_t priorPresent) noexcept;
    Result Finish(Evidence& evidence) noexcept;
    bool HasViews() const noexcept { return runtime != nullptr; }
    bool ReleaseUnqueued(vr::IVRCompositor* confirmed) noexcept;
    void InvalidateEvidence() noexcept {
        uncertain = true;
        crossedPresent = false;
        Remember(CaptureStage::PeerLost);
    }

    static bool MatchPixels(OpenVRFrame source, const Evidence& evidence) noexcept {
        if (!ValidOpenVRPattern(source) || !(source == evidence.source)) return false;
        for (unsigned eye = 0; eye < 2; ++eye)
            for (unsigned band = 0; band < 3; ++band)
                if (evidence.rgba[eye][band] != OpenVRPatternPixel(source, eye, band)) return false;
        return true;
    }

private:
    friend class OpenVRIndependentPresenter;
    bool Prepare(vr::IVRCompositor& compositor, LUID adapter, uint32_t sceneProcess,
                 uint64_t processCreated, OpenVRFrame source, bool tagsOnly, bool allowCompatibleStorage = false) noexcept;
    Result Queue(uint32_t priorPresent, PresentLookup lookup, void* lookupContext) noexcept;
    bool Snapshot(uint32_t& index) const noexcept;
    void Release() noexcept;
    bool ReadSceneEyes(Evidence&) noexcept;

    void Remember(CaptureStage stage) noexcept {
        if (sceneDiagnostic && diagnostic.firstRefusal == CaptureStage::None) {
            diagnostic.firstRefusal = stage;
            diagnostic.firstAttempt = diagnostic.attempt;
        }
    }

    PrepareDiagnostic prepare{};
    CaptureDiagnostic diagnostic{};
    bool sceneDiagnostic = false;
    bool independentCapture = false, crossedPresent = false;
    vr::IVRCompositor* runtime = nullptr;
    ID3D11ShaderResourceView* views[2]{};
    Microsoft::WRL::ComPtr<ID3D11Device> device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context;
    Microsoft::WRL::ComPtr<ID3D11Query> fence;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> sources[2], staging[2];
    DXGI_FORMAT format[2]{};
    std::array<std::vector<uint8_t>, 2> cpuPixels;
    uint32_t pid{}, frame{}, afterCopies{}, width{}, height{};
    uint64_t processCreated{};
    OpenVRFrame sourceFrame{};
    std::chrono::steady_clock::time_point opening, deadline;
    uint64_t queueBracketUs{}, openingQpc{}, qpcFrequency{};
    bool tagsOnly = false;
    bool copied = false, uncertain = false;
};

}
