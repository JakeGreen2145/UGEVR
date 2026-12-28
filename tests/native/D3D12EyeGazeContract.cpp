#include "D3D12Warp.h"
#include "../../src/D3D12FoveatedVrsAbi.h"

// WARP exercises real command lists, uploads and fences. Override Tier 2
// capability only for preparing the image, never issue a hardware VRS draw.
int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto queue = Queue(device.Get());
    UgevrVrsInitConfigAbi setup{sizeof(setup), 1, 2, 1, 1, 1, 1, 1, 1, 16};
    CHECK(UgevrVrs_Initialize(device.Get(), &setup) == 0);
    uint64_t completed = 0;
    auto prepare = [&](uint32_t eye, float x, bool active, bool upload) {
        Commands commands(device.Get());
        UgevrVrsPrepareEyeAbi input{sizeof(input), 2, eye, 1024, 1024, unsigned(active),
            -0.9f, 0.7f, 0.8f, -0.8f, x, 0.5f, 0.02f, 0, ++completed};
        CHECK(UgevrVrs_PrepareEye(commands.list.Get(), &input) == 0);
        UgevrVrsDiagnosticsAbi diag{sizeof(diag), 1};
        CHECK(UgevrVrs_ReadDiagnostics(&diag) == 0);
        CHECK(diag.eyePrepared[eye] && diag.eyeUsedEtfr[eye] == unsigned(active));
        CHECK(diag.inFlightResources == (upload ? 2u : 0u));
        commands.Run(queue.Get());
        uint64_t remaining{};
        CHECK(UgevrVrs_NotifyCompletedFence(completed, &remaining) == 0 && !remaining);
    };
    prepare(0, 0.6f, true, true);
    prepare(1, 0.3f, true, true);
    prepare(0, 0.615f, true, false);
    prepare(0, 0.63f, true, true);
    prepare(1, 0.3f, true, false);
    prepare(0, 0.51f, false, true);
    prepare(0, 0.5f, false, true);
    prepare(0, 0.5f, false, false);
    CHECK(UgevrVrs_Shutdown(completed) == 0);
    puts("PASS D3D12 WARP gaze ABI, retired upload reuse, independent eyes and exact FFR return");
}
