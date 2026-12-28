#pragma once
#include "../../src/OpenXRD3D12Frame.h"
#include "D3D12Warp.h"

using namespace ugevr::openxr;

static void Check(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "Failed: %s\n", message);
        ExitProcess(1);
    }
}

namespace {
struct FrameImages {
    using Image = XrSwapchainImageD3D12KHR;
    static constexpr auto imageType = XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR;
    ID3D12Resource* images[2];
    ID3D12Device* verifyDevice = nullptr;
    ID3D12CommandQueue* verifyQueue = nullptr;

    void OnRelease(uint32_t index) const {
        // Act as the consumer on the binding queue at the point of release.
        if (verifyDevice) {
            for (UINT eye = 0; eye < 2; ++eye)
                Verify(verifyDevice, verifyQueue, images[index], eye, eye);
        }
    }
};
}

#include "OpenXRFrameScript.h"

namespace {
struct Source : D3D12StereoSource {
    D3D12Eyes eyes{};
    uint64_t generation = 7, number = 0;
    D3D12Eyes Render(const Frame& frame, const std::array<XrView, 2>& views) noexcept override {
        Check(frame.displayTime == script.time && frame.generation == generation && frame.number == number,
            "render identity");
        CheckView(views[0], 0);
        CheckView(views[1], 1);
        script.calls += 'D';
        return eyes;
    }
};
}
