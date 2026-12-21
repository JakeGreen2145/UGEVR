#pragma once
#include "OpenVRD3D12Submission.h"
#include <dxgi.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <memory>

namespace ugevr::d3d12 {

enum class ProducerState { Empty, Refused, Pending, Ready, Stale, Uncertain };

// The native recorder and inert contract share this state machine. Driver
// storage owns the exact command list, state declarations and texture refs.
template<class Driver>
class ProducerFlight final {
public:
    ProducerState Start() noexcept { return Start([] { return true; }); }

    template<class BeforeExecute>
    ProducerState Start(BeforeExecute beforeExecute) noexcept {
        if (state != ProducerState::Empty) return state;
        if (!driver.Current()) return state = ProducerState::Refused;
        const auto before = driver.Completed();
        if (before == UINT64_MAX) return state = ProducerState::Refused;
        const auto next = driver.Next();
        if (!next || next == UINT64_MAX || next <= before || !driver.Record() || !driver.Current())
            return state = ProducerState::Refused;

        if (!beforeExecute()) return state = ProducerState::Refused;
        // ExecuteCommandList may have accepted work even if its receipt is invalid.
        state = ProducerState::Uncertain;
        const auto value = driver.Execute();
        if (value < next || value == UINT64_MAX) return state;
        expected = value;
        return state = ProducerState::Pending;
    }

    ProducerState Poll(bool current) noexcept {
        if (state != ProducerState::Pending) return state;
        invalidated |= !current;
        const auto done = observed = driver.Completed();
        if (done == UINT64_MAX) return state = ProducerState::Uncertain;
        if (done < expected) return state;
        return state = invalidated ? ProducerState::Stale : ProducerState::Ready;
    }

    bool Releasable() const noexcept {
        return state != ProducerState::Pending && state != ProducerState::Uncertain;
    }

    bool Readable() const noexcept { return state == ProducerState::Ready; }
    uint64_t Expected() const noexcept { return expected; }
    uint64_t Observed() const noexcept { return observed; }
    Driver driver;
private:
    ProducerState state = ProducerState::Empty;
    uint64_t expected = 0, observed = 0;
    bool invalidated = false;
};

// All calls from the serialized, adapter-checked render event except
// Invalidate/Collect. The owning plugin must remain loaded until collect succeeds.
class UnityD3D12Producer final {
public:
    UnityD3D12Producer() noexcept;
    ~UnityD3D12Producer();
    UnityD3D12Producer(const UnityD3D12Producer&) = delete;
    UnityD3D12Producer& operator=(const UnityD3D12Producer&) = delete;

    ProducerState Start(IUnityGraphicsD3D12v7* api, ID3D12Device* device,
                        ID3D12CommandQueue* queue, OpenVRFrame frame, const Stereo& pair, bool readback = false,
                        vr::IVRCompositor* explicitTiming = nullptr, int* timingCode = nullptr) noexcept;
    ProducerState Poll(IUnityGraphicsD3D12v7* api, ID3D12Device* device,
                       ID3D12CommandQueue* queue, OpenVRFrame frame, Stereo* ready) noexcept;
    bool Read(OpenVRFrame frame, uint8_t* left, uint8_t* right, unsigned bytes,
              uint64_t& expected, uint64_t& observed) noexcept;
    void Invalidate() noexcept;
    bool Collect() noexcept;
private:
    struct Pending;
    std::unique_ptr<Pending> pending;
};

}
