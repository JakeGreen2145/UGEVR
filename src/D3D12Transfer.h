#pragma once
#include <d3d12.h>
#include <cstdint>

namespace ugevr::d3d12 {

struct Texture {
    ID3D12Resource* resource;
    D3D12_RESOURCE_STATES state; // Uniform across slices, restored after copy.
};

struct Stereo {
    Texture left, right;
    Texture target;
    Texture secondTarget{}; // Omit for a two-slice target.
};

enum class Result {
    Ready, Queued, Pending, Complete, InvalidBinding, StaleGeneration, WrongQueue,
    WrongDevice, InvalidTexture, InvalidState, RecordingFailed, SignalFailed, DeviceLost
};

// Serialized owner, 1 or 2 outstanding flight slots per instance. Poll/SlotReady before reusing.
class Transfer final {
public:
    Transfer(ID3D12Device* device, ID3D12CommandQueue* direct, uint64_t generation, unsigned flightSlots = 1) noexcept;
    ~Transfer();
    Transfer(const Transfer&) = delete;
    Transfer& operator=(const Transfer&) = delete;

    Result Copy(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept;
    // OpenVR requires both submitted eyes in PIXEL_SHADER_RESOURCE. Sources
    // are restored; the fence covers both destination transitions.
    Result CopyToShaderRead(ID3D12CommandQueue* producer, uint64_t generation, const Stereo& pair) noexcept;
    Result CopyXR(ID3D12CommandQueue*, uint64_t, const Stereo&, DXGI_FORMAT) noexcept;
    // Completed, exclusively owned COPY_SOURCE textures on this device.
    Result CopyStaged(uint64_t generation, const Stereo& pair) noexcept;
    // Returns Complete only when ALL in-flight slots have retired on the GPU.
    Result Poll() noexcept;
    // Returns Ready/Complete when the next flight slot is retired and ready to record.
    Result SlotReady() noexcept;
    // Reap abandoned pairs after owner teardown. Returns count still retained.
    static unsigned Collect() noexcept;

private:
    Result Record(ID3D12CommandQueue*, uint64_t generation, const Stereo&, bool staged, DXGI_FORMAT runtimeFormat = DXGI_FORMAT_UNKNOWN,
                  bool shaderRead = false) noexcept;
    struct Flight;
    Flight* flight = nullptr;
    static Flight* retired;
    const uint64_t generationId;
};

}
