#include "D3D12Warp.h"
#include "../../src/D3D12FoveatedVrsAbi.h"
#include "../../src/D3D12FoveatedVrsBridge.h"

static void CheckSceneEvents(ID3D12Device* device, ID3D12CommandQueue* queue) {
    using namespace ugevr::vrs;
    Commands commands(device);
    ComPtr<ID3D12GraphicsCommandList5> list;
    OK(commands.list.As(&list));
    // Only the final two hardware calls are replaced. The SRI, barriers,
    // upload and command list execution are real WARP work.
    struct Trace { unsigned calls{}; ID3D12Resource* image{}; } trace;
    VrsCommandSink sink{&trace,
        [](void* raw, D3D12_SHADING_RATE rate, const D3D12_SHADING_RATE_COMBINER* modes) {
            auto& t = *static_cast<Trace*>(raw);
            CHECK(rate == D3D12_SHADING_RATE_1X1);
            if (t.calls % 4 == 0) {
                CHECK(modes && modes[0] == D3D12_SHADING_RATE_COMBINER_PASSTHROUGH &&
                      modes[1] == D3D12_SHADING_RATE_COMBINER_OVERRIDE);
            } else CHECK(t.calls % 4 == 3 && !modes);
            ++t.calls;
        },
        [](void* raw, ID3D12Resource* image) {
            auto& t = *static_cast<Trace*>(raw);
            if (t.calls % 4 == 1) CHECK(image && image->GetDesc().Format == DXGI_FORMAT_R8_UINT);
            else CHECK(t.calls % 4 == 2 && !image);
            t.image = image;
            ++t.calls;
        }};
    D3D12VrsCapabilities caps{D3D12_VARIABLE_SHADING_RATE_TIER_2, 16, false, true};
    D3D12VrsScene scene(device, &caps);
    const auto begin = [&](uintptr_t token, uint64_t done, uint64_t next) {
        return scene.Begin(list.Get(), token, 0, 1024, 1024, FoveationPreset::Performance,
                           {-0.8f, 0.8f, 0.8f, -0.8f}, done, next, &sink);
    };
    CHECK(!begin(4, 0, 0) && !begin(4, 1, 1) && !begin(4, 0, UINT64_MAX) &&
          !begin(4, UINT64_MAX, 1) && !trace.calls);
    CHECK(begin(4, 0, 1) && trace.image && scene.BoundTicket() == 4);
    auto* first = trace.image;
    CHECK(!begin(8, 0, 1) && !scene.Restore(list.Get(), 8, &sink) && trace.calls == 2);
    CHECK(scene.Restore(list.Get(), 4, &sink) && !scene.BoundTicket() && !trace.image && trace.calls == 4);
    CHECK(begin(4, 0, 1) && trace.image == first);
    CHECK(scene.Restore(list.Get(), 4, &sink) && trace.calls == 8);
    CHECK(!scene.Restore(list.Get(), 4, &sink) && !scene.Drained(0) && !scene.Drained(UINT64_MAX));
    commands.Run(queue);
    CHECK(scene.Drained(commands.fence->GetCompletedValue()));

    // Verify D3D12VrsScene ETFR eye-gaze center shift, hysteresis reuse, FFR fallback, and Restore.
    D3D12VrsScene etfr(device, &caps);
    const auto beginEtfr = [&](ID3D12GraphicsCommandList5* cl, uintptr_t token, uint64_t done, uint64_t next,
                               const GazeSample& gaze, bool eyeGazeActive) {
        return etfr.Begin(cl, token, 0, 1024, 1024, FoveationPreset::Balanced,
                          {-0.8f, 0.8f, 0.8f, -0.8f}, done, next, &sink, gaze, eyeGazeActive);
    };
    {
        Commands c1(device);
        ComPtr<ID3D12GraphicsCommandList5> l1;
        OK(c1.list.As(&l1));
        CHECK(beginEtfr(l1.Get(), 12, 0, 1, GazeSample::FromCenter(0.75f, 0.35f, 0.02f, true), true));
        auto st = etfr.Status();
        CHECK(st.active && st.capabilities.tileSize == 16 && st.eyeGaze.active &&
              st.eyePrepared[0] && st.eyeUsedEtfr[0] && st.inFlightResources == 2u && trace.image);
        auto* shiftedSri = trace.image;
        CHECK(etfr.Restore(l1.Get(), 12, &sink) && !etfr.BoundTicket() && !trace.image);
        c1.Run(queue);

        // Within dirtyThreshold: reuses uploaded shifted SRI with zero new staging uploads (only 1 draw-retained SRI).
        Commands c2(device);
        ComPtr<ID3D12GraphicsCommandList5> l2;
        OK(c2.list.As(&l2));
        CHECK(beginEtfr(l2.Get(), 16, c1.fence->GetCompletedValue(), 2,
                        GazeSample::FromCenter(0.76f, 0.35f, 0.02f, true), true));
        st = etfr.Status();
        CHECK(trace.image == shiftedSri && st.eyeUsedEtfr[0] && st.inFlightResources == 1u);
        CHECK(etfr.Restore(l2.Get(), 16, &sink) && !trace.image);
        c2.Run(queue);

        // Beyond dirtyThreshold: uploads a fresh SRI centered at the new gaze position.
        Commands c3(device);
        ComPtr<ID3D12GraphicsCommandList5> l3;
        OK(c3.list.As(&l3));
        CHECK(beginEtfr(l3.Get(), 20, 2, 3, GazeSample::FromCenter(0.25f, 0.70f, 0.02f, true), true));
        st = etfr.Status();
        CHECK(trace.image && st.eyeUsedEtfr[0] && st.inFlightResources == 2u);
        CHECK(etfr.Restore(l3.Get(), 20, &sink) && !trace.image);
        c3.Run(queue);

        // Invalid gaze falls back to centered FFR (eyeUsedEtfr == false).
        Commands c4(device);
        ComPtr<ID3D12GraphicsCommandList5> l4;
        OK(c4.list.As(&l4));
        CHECK(beginEtfr(l4.Get(), 24, 3, 4, GazeSample::FromCenter(0.5f, 0.5f, 0.02f, false), true));
        st = etfr.Status();
        CHECK(trace.image && !st.eyeUsedEtfr[0]);
        CHECK(etfr.Restore(l4.Get(), 24, &sink) && !trace.image);
        c4.Run(queue);

        // Disabled eyeGazeActive forces centered FFR even with a valid GazeSample.
        Commands c5(device);
        ComPtr<ID3D12GraphicsCommandList5> l5;
        OK(c5.list.As(&l5));
        CHECK(beginEtfr(l5.Get(), 28, 4, 5, GazeSample::FromCenter(0.8f, 0.2f, 0.02f, true), false));
        st = etfr.Status();
        CHECK(trace.image && !st.eyeGaze.active && !st.eyeUsedEtfr[0]);
        CHECK(etfr.Restore(l5.Get(), 28, &sink) && !trace.image);
        c5.Run(queue);
        CHECK(etfr.Drained(5));
    }

    caps.tier2Supported = false;
    D3D12VrsScene unsupported(device, &caps);
    const unsigned callsBefore = trace.calls;
    CHECK(!unsupported.Begin(list.Get(), 8, 0, 1024, 1024, FoveationPreset::Balanced,
                             {-0.8f, 0.8f, 0.8f, -0.8f}, 1, 2, &sink,
                             GazeSample::FromCenter(0.75f, 0.35f, 0.02f, true), true) &&
          trace.calls == callsBefore);
}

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
    CheckSceneEvents(device.Get(), queue.Get());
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
    puts("PASS D3D12 WARP scene bind/restore sink, gaze ABI, retired upload reuse, independent eyes and exact FFR return");
}
