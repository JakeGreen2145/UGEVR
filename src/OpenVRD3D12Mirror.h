#pragma once
#include "../vendor/openvr.h"
#include <d3d11.h>
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <array>

namespace ugevr::d3d12 {

// The binding owner keeps the authenticated compositor alive until Finish.
// The capture produces an observation only, never a D3D12 retirement proof.
class OpenVRD3D12Mirror final {
public:
    enum class Result { Refused, Pending, Complete };
    struct Evidence {
        uint32_t process, presentedIndex;
        std::array<std::array<uint8_t, 4>, 2> rgba;
    };

    ~OpenVRD3D12Mirror();
    OpenVRD3D12Mirror() = default;
    OpenVRD3D12Mirror(const OpenVRD3D12Mirror&) = delete;
    OpenVRD3D12Mirror& operator=(const OpenVRD3D12Mirror&) = delete;

    Result Start(vr::IVRCompositor& compositor, LUID adapter, uint32_t sceneProcess,
                 uint32_t priorPresent, uint8_t marker) noexcept;
    Result Finish(Evidence& evidence) noexcept;

    static bool MatchPixels(uint8_t marker, const Evidence& evidence) noexcept {
        return marker && evidence.rgba[0] == std::array<uint8_t, 4>{255, 0, marker, 255} &&
            evidence.rgba[1] == std::array<uint8_t, 4>{0, 255, marker, 255};
    }

private:
    bool Snapshot(uint32_t& index) const noexcept;
    void Release() noexcept;

    vr::IVRCompositor* runtime = nullptr;
    ID3D11ShaderResourceView* views[2]{};
    Microsoft::WRL::ComPtr<ID3D11Device> device;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context;
    Microsoft::WRL::ComPtr<ID3D11Query> fence;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> sources[2], staging[2];
    DXGI_FORMAT format[2]{};
    uint32_t pid{}, frame{};
    uint8_t expectedMarker{};
    bool copied = false, uncertain = false;
};

}
