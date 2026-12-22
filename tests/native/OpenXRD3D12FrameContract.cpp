#include "OpenXRD3D12Script.h"

int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto queue = Queue(d), other = Queue(d), copy = Queue(d, D3D12_COMMAND_LIST_TYPE_COPY);
    auto* q = queue.Get();
    auto a = Texture2D(d, 2), b = Texture2D(d, 2);
    auto left = Texture2D(d), right = Texture2D(d);
    Paint(d, q, left.Get(), 0);
    Paint(d, q, right.Get(), 1);
    Paint(d, q, a.Get(), 2);
    Paint(d, q, b.Get(), 2);
    script.images[0] = a.Get();
    script.images[1] = b.Get();
    Source source;
    source.eyes = {q, {left.Get(), rt}, {right.Get(), rt}};
    D3D12Dispatch api{Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End};
    D3D12RunningStereo binding{session, space, chain,
        {XR_TYPE_GRAPHICS_BINDING_D3D12_KHR, nullptr, d, q}, XR_ENVIRONMENT_BLEND_MODE_OPAQUE};
    auto invalid = binding;
    invalid.graphics.queue = copy.Get();
    CHECK(D3D12Frame(api, invalid, 7).Initialize() == XR_ERROR_GRAPHICS_DEVICE_INVALID);
    const auto refsA = References(a.Get()), refsB = References(b.Get()), refsLeft = References(left.Get());
    ComPtr<ID3D12Fence> gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    {
        D3D12Frame frame(api, binding, 7);
        CHECK(frame.Run(7, 1, source).protocol.outcome == Outcome::Inactive);
        CHECK(frame.Initialize() == XR_SUCCESS);
        script.Expect("CI");
        CHECK(frame.Run(6, 1, source).protocol.outcome == Outcome::Stale);
        auto run = [&](Outcome expected, const char* calls) {
            auto result = frame.Run(7, ++source.number, source);
            CHECK(result.protocol.outcome == expected);
            script.Expect(calls);
            return result;
        };
        script.imageWait = XR_TIMEOUT_EXPIRED;
        CHECK(!run(Outcome::Timeout, "WBLATTRE").transfer);
        source.eyes.producer = other.Get();
        CHECK(run(Outcome::WriteFailed, "WBLATDRE").transfer == Result::WrongQueue);
        source.eyes.producer = q;
        source.eyes.right.resource = a.Get();
        CHECK(run(Outcome::WriteFailed, "WBLATDRE").transfer == Result::InvalidTexture);
        source.eyes.right = {right.Get(), D3D12_RESOURCE_STATE_DEPTH_WRITE};
        CHECK(run(Outcome::WriteFailed, "WBLATDRE").transfer == Result::InvalidState);
        Verify(d, q, b.Get(), 0, 2);
        Verify(d, q, b.Get(), 1, 2);
        source.eyes.right.state = rt;
        script.verifyDevice = d;
        script.verifyQueue = q;
        auto submitted = run(Outcome::Submitted, "WBLATDRP");
        CHECK(submitted.index == 1u && submitted.transfer == Result::Queued);
        CHECK(frame.Poll() == Result::Complete);
        script.verifyDevice = nullptr;
        Verify(d, q, a.Get(), 0, 2);
        Verify(d, q, a.Get(), 1, 2);

        script.index = 0;
        OK(q->Wait(gate.Get(), 1));
        CHECK(run(Outcome::Submitted, "WBLATDRP").transfer == Result::Queued);
        CHECK(frame.Poll() == Result::Pending);
        script.index = 1;
        CHECK(run(Outcome::WriteFailed, "WBLATRE").transfer == Result::Pending);
        CHECK(frame.Stop() == Result::Pending);
        run(Outcome::Inactive, "");
    }
    CHECK(Transfer::Collect() == 1);
    CHECK(References(a.Get()) > refsA && References(left.Get()) > refsLeft);
    CHECK(References(b.Get()) == refsB);
    OK(gate->Signal(1));
    Verify(d, q, a.Get(), 0, 0);
    Verify(d, q, a.Get(), 1, 1);
    CHECK(Transfer::Collect() == 0);
    CHECK(References(a.Get()) == refsA && References(left.Get()) == refsLeft);

    D3D12Frame cleanup(api, binding, 10);
    CHECK(cleanup.Initialize() == XR_SUCCESS);
    source.generation = 10;
    source.eyes.producer = other.Get();
    script.release = XR_ERROR_RUNTIME_FAILURE;
    script.end = XR_ERROR_SESSION_LOST;
    auto failed = cleanup.Run(10, ++source.number, source);
    CHECK(failed.transfer == Result::WrongQueue && failed.protocol.outcome == Outcome::WriteFailed);
    CHECK(failed.protocol.teardownRequired && failed.protocol.imageOutstanding &&
        failed.protocol.release == XR_ERROR_RUNTIME_FAILURE && failed.protocol.end == XR_ERROR_SESSION_LOST);
    script.Expect("CIWBLATDRE");
    script.release = script.end = XR_SUCCESS;
    source.eyes.producer = q;

    D3D12Frame replacement(api, binding, 8);
    CHECK(replacement.Initialize() == XR_SUCCESS);
    script.index = 2;
    auto bad = replacement.Run(8, 1, source);
    CHECK(bad.protocol.teardownRequired && bad.protocol.outcome == Outcome::WriteFailed && !bad.transfer);
    script.Expect("CIWBLATRE");
    D3D12Frame lost(api, binding, 9);
    CHECK(lost.Initialize() == XR_SUCCESS);
    script.index = 0;
    script.imageWait = XR_ERROR_SESSION_LOST;
    auto loss = lost.Run(9, 1, source);
    CHECK(loss.protocol.imageOutstanding && loss.protocol.teardownRequired &&
        !loss.protocol.release && !loss.protocol.end && !loss.transfer);
    script.Expect("CIWBLAT");

    // 2-slot pipelined D3D12Frame contract: 2 overlapping frames queue cleanly,
    // 3rd frame returns Pending, and Stop()/Collect() drains BOTH slots before release.
    script.imageWait = XR_SUCCESS;
    script.release = script.end = XR_SUCCESS;
    auto pipelinedBinding = binding;
    pipelinedBinding.flightSlots = 2;
    {
        D3D12Frame pipelined(api, pipelinedBinding, 12);
        CHECK(pipelined.Initialize() == XR_SUCCESS);
        script.Expect("CI");
        source.generation = 12;
        script.index = 0;
        OK(q->Wait(gate.Get(), 10));
        auto f1 = pipelined.Run(12, ++source.number, source);
        CHECK(f1.protocol.outcome == Outcome::Submitted && f1.transfer == Result::Queued);
        CHECK(pipelined.Poll() == Result::Pending && pipelined.SlotReady() == Result::Ready);
        script.Expect("WBLATDRP");

        script.index = 1;
        OK(q->Wait(gate.Get(), 11));
        auto f2 = pipelined.Run(12, ++source.number, source);
        CHECK(f2.protocol.outcome == Outcome::Submitted && f2.transfer == Result::Queued);
        CHECK(pipelined.Poll() == Result::Pending && pipelined.SlotReady() == Result::Pending);
        script.Expect("WBLATDRP");

        // 3rd frame while both slots are in flight must fail closed with Pending
        script.index = 0;
        auto f3 = pipelined.Run(12, ++source.number, source);
        CHECK(f3.protocol.outcome == Outcome::WriteFailed && f3.transfer == Result::Pending);
        script.Expect("WBLATRE");

        CHECK(pipelined.Stop() == Result::Pending);
    }
    CHECK(Transfer::Collect() == 1);
    OK(gate->Signal(10));
    OK(gate->Signal(11));
    Verify(d, q, a.Get(), 0, 0);
    Verify(d, q, b.Get(), 1, 1);
    CHECK(Transfer::Collect() == 0);
    CHECK(References(a.Get()) == refsA && References(b.Get()) == refsB && References(left.Get()) == refsLeft);

    std::puts("PASS OpenXR scripted ABI + D3D12 WARP: release pixels, refusal, gated retirement, 2-slot pipelining");
}
