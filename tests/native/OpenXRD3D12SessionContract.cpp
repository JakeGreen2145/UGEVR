#include "OpenXRD3D12SessionScript.h"

static XrResult XRAPI_CALL RequestExit(XrSession handle) {
    CHECK(handle == session);
    script.calls += 'E';
    return XR_SUCCESS;
}

int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto queue = Queue(d), copy = Queue(d, D3D12_COMMAND_LIST_TYPE_COPY);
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
    expectedDevice = d;
    expectedQueue = q;
    D3D12SessionDispatch dispatch{Requirements, CreateSession, Local, Color, Poll, Start, Stop,
        DestroyColor, DestroySpace, Destroy, api, Formats};
    uint64_t counter = 6;
    auto create = [&](D3D12Session& owner) {
        return owner.Create(instance, 9, d, q, width, height, format);
    };
    {
        D3D12Session refused(dispatch, counter), wrong(dispatch, counter), partial(dispatch, counter);
        mismatch = true;
        CHECK(!create(refused) && refused.Status().restart == D3D12Restart::Device);
        mismatch = false;
        CHECK(!wrong.Create(instance, 9, d, copy.Get(), width, height, format));
        script.Expect("QQ");
        colorResult = XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        destroyResult = XR_ERROR_RUNTIME_FAILURE;
        CHECK(!create(partial) && partial.Status().failure == colorResult);
        CHECK(!partial.Status().destroyColor && partial.Status().destroySpace == XR_SUCCESS &&
              partial.Status().destroySession == destroyResult && partial.Status().restart == D3D12Restart::Instance);
        script.Expect("QSHKhs");
        colorResult = destroyResult = XR_SUCCESS;
    }
    {
        D3D12Session failed(dispatch, counter);
        CHECK(create(failed));
        nextState = XR_SESSION_STATE_READY;
        beginResult = XR_ERROR_SESSION_LOST;
        CHECK(!failed.Poll() && failed.Status().failure == beginResult && counter == 6);
        script.Expect("QSHKVGkhs");
        beginResult = XR_SUCCESS;
    }

    {
        D3D12Session failed(dispatch, counter);
        CHECK(create(failed));
        nextState = XR_SESSION_STATE_READY;
        script.images[0] = nullptr;
        CHECK(!failed.Poll() && failed.Status().reason == D3D12Stage::Images && counter == 6);
        script.images[0] = a.Get();
        script.Expect("QSHKVGCIkhs");
    }
    ComPtr<ID3D12Fence> gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    const auto baseline = References(b.Get());
    auto start = [&](D3D12Session& owner) {
        CHECK(create(owner) && !owner.Poll());
        CHECK(owner.Run(counter, 1, source).protocol.outcome == Outcome::Inactive);
        nextState = XR_SESSION_STATE_READY;
        CHECK(owner.Poll() && owner.Status().generation == counter);
        source.generation = counter;
        source.number = 1;
        script.Expect("QSHKVGCI");
    };
    auto submit = [&](auto& owner, UINT64 value) {
        OK(q->Wait(gate.Get(), value));
        auto result = owner.Run(counter, 1, source);
        CHECK(result.transfer == Result::Queued && References(b.Get()) > baseline);
    };
    auto complete = [&](UINT64 value) {
        OK(gate->Signal(value));
        Verify(d, q, b.Get(), 0, 0);
        Verify(d, q, b.Get(), 1, 1);
    };
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        CHECK(counter == 7);
        submit(owner, 1);
        CHECK(!owner.RequestExit(RequestExit)); // private fence still pending
        nextState = XR_SESSION_STATE_STOPPING;
        CHECK(!owner.Poll() && owner.Status().draining && !owner.Status().generation);
        CHECK(owner.Run(counter, 2, source).protocol.outcome == Outcome::Inactive);
        nextState = XR_SESSION_STATE_IDLE;
        CHECK(!owner.Poll());
        script.Expect("WBLATDRPV");
        complete(1);
        CHECK(owner.Poll() && References(b.Get()) == baseline);
        nextState = XR_SESSION_STATE_READY;
        CHECK(owner.Poll() && counter == 8);
        CHECK(owner.Run(7, 1, source).protocol.outcome == Outcome::Stale);
        script.Expect("XVVGCI");
        script.imageWait = XR_ERROR_SESSION_LOST;
        auto loss = owner.Run(counter, 1, source);
        CHECK(loss.protocol.imageOutstanding && !loss.protocol.release && owner.Status().stopped);
        CHECK(owner.Stop());
        script.Expect("WBLATkhs");
    }
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        submit(owner, 2);
        nextState = XR_SESSION_STATE_LOSS_PENDING;
        CHECK(!owner.Poll() && owner.Status().stopped && !owner.Stop());
        CHECK(owner.Status().fence == Result::Pending && !owner.Status().destroySession);
        script.Expect("WBLATDRPV");
        complete(2);
        CHECK(owner.Stop() && owner.Stop() && owner.Status().fence == Result::Complete);
        script.Expect("khs");
    }
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        script.end = XR_ERROR_INSTANCE_LOST;
        submit(owner, 3);
        CHECK(owner.Status().restart == D3D12Restart::Instance && !owner.Status().generation);
        script.Expect("WBLATDRP");
    }
    D3D12SessionStatus saved;
    CHECK(!D3D12Session::Collect(instance, saved) && saved.draining && References(b.Get()) > baseline);
    D3D12Session blocked(dispatch, counter);
    CHECK(!create(blocked));
    script.Expect("");
    complete(3);
    CHECK(D3D12Session::Collect(instance, saved) && saved.destroySession == XR_SUCCESS);
    CHECK(saved.restart == D3D12Restart::Instance && References(b.Get()) == baseline);
    script.Expect("khs");
    {
        D3D12Session owner(dispatch, counter);
        script.end = XR_SUCCESS;
        start(owner);
        submit(owner, 4);
        CHECK(!owner.Stop() && !owner.Stop() && owner.Status().draining);
        CHECK(owner.Run(counter, 2, source).protocol.outcome == Outcome::Inactive);
        script.Expect("WBLATDRP");
        complete(4);
        CHECK(owner.Stop() && References(b.Get()) == baseline);
        script.Expect("khs");
    }
    for (missing = 1; missing <= 26; ++missing) {
        trace.clear();
        lookups = 0;
        D3D12Instance owner(counter);
        CHECK(!owner.Open(Get, Fallback) && owner.Status().failure == XR_ERROR_FUNCTION_UNSUPPORTED);
        CHECK(trace == (missing <= 2 ? "" : missing == 3 ? "CFI" : "CI"));
    }
    missing = 0;
    for (auto name : {"extension", "mono", "count", "limits", "blend"}) {
        trace.clear();
        fault = name;
        D3D12Instance owner(counter);
        CHECK(!owner.Open(Get, Fallback) && owner.Status().stopped);
        CHECK(trace == (fault == "extension" ? "" : "CI"));
    }
    for (auto name : {"format", "overflow"}) {
        fault = name;
        D3D12Instance owner(counter);
        CHECK(owner.Open(Get, Fallback) && !owner.CreateSession(d, q, format));
        CHECK(owner.Session()->reason == D3D12Stage::Formats);
        CHECK(owner.Session()->failure == (fault == "format" ?
            XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED : XR_ERROR_RUNTIME_FAILURE));
        script.Expect("QSs");
    }
    fault.clear();
    for (UINT64 value : {5u, 6u}) {
        trace.clear();
        {
            D3D12Instance owner(counter);
            CHECK(owner.Open(Get, Fallback) && owner.Status().width == width && owner.Status().height == height);
            CHECK(owner.CreateSession(d, q, format) && !owner.CreateSession(d, q, format));
            nextState = XR_SESSION_STATE_READY;
            CHECK(owner.Poll() && owner.Session()->generation == counter);
            source.generation = counter;
            submit(owner, value);
            CHECK(!owner.Stop() && owner.Session()->draining && !owner.Status().destroyInstance);
            CHECK(!owner.Open(Get, Fallback) && !owner.Poll() && trace == "C");
            script.Expect("QSHKVGCIWBLATDRP");
            if (value == 5) {
                complete(value);
                CHECK(owner.Stop() && owner.Stop() && owner.Status().destroyInstance == XR_SUCCESS);
            }
        }
        if (value == 6) {
            CHECK(!D3D12Instance::Collect() && trace == "C" && References(b.Get()) > baseline);
            script.Expect("");
            complete(value);
            CHECK(D3D12Instance::Collect() && D3D12Instance::Collect());
        }
        CHECK(trace == "CSI" && References(b.Get()) == baseline);
        script.Expect("khs");
    }
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        CHECK(!owner.RequestExit(RequestExit));
        submit(owner, 7);
        complete(7);
        CHECK(!owner.RequestExit(nullptr) && owner.RequestExit(RequestExit) && !owner.RequestExit(RequestExit));
        CHECK(!owner.Poll() && owner.Run(counter, 2, source).protocol.outcome == Outcome::Inactive);
        script.Expect("WBLATDRPE");
        nextState = XR_SESSION_STATE_STOPPING;
        CHECK(owner.Poll() && !owner.Status().generation && !owner.Status().failure);
        CHECK(owner.Stop());
        script.Expect("VXkhs");
    }
    for (const auto error : {XR_ERROR_INSTANCE_LOST, XR_ERROR_SESSION_LOST,
                             XR_ERROR_SESSION_NOT_RUNNING, XR_ERROR_HANDLE_INVALID, XR_ERROR_RUNTIME_FAILURE}) {
        D3D12Session owner(dispatch, counter);
        start(owner);
        std::array<XrView, 2> views{};
        auto predicted = owner.Predict(counter, 1, views);
        CHECK(predicted.outcome == Outcome::Predicted);
        CHECK(script.calls == "WBL");
        script.calls.clear();
        owner.FailInput(predicted.frame, error);
        CHECK(owner.Status().stopped && owner.Status().failure == error && owner.Stop());
        script.Expect(error == XR_ERROR_RUNTIME_FAILURE ? "Ekhs" : "khs");
    }

    // 2-slot double-buffered D3D12Session contract:
    // invalid flightSlots (0, 3) refused; 2 overlapping frames queue cleanly while
    // RequestExit() and Stop() require full drain of BOTH slots.
    {
        D3D12Session bad0(dispatch, counter), bad3(dispatch, counter);
        CHECK(!bad0.Create(instance, 9, d, q, width, height, format, false, false, 0));
        CHECK(!bad3.Create(instance, 9, d, q, width, height, format, false, false, 3));
        script.Expect("");

        D3D12Session pipe(dispatch, counter);
        CHECK(pipe.Create(instance, 9, d, q, width, height, format, false, false, 2));
        nextState = XR_SESSION_STATE_READY;
        CHECK(pipe.Poll() && pipe.Status().generation == counter);
        script.Expect("QSHKVGCI");
        source.generation = counter;
        source.number = 0;

        OK(q->Wait(gate.Get(), 20));
        auto r1 = pipe.Run(counter, ++source.number, source);
        CHECK(r1.transfer == Result::Queued && pipe.SlotReady() == Result::Ready && pipe.Fence() == Result::Pending);
        script.Expect("WBLATDRP");

        OK(q->Wait(gate.Get(), 21));
        auto r2 = pipe.Run(counter, ++source.number, source);
        CHECK(r2.transfer == Result::Queued && pipe.SlotReady() == Result::Pending && pipe.Fence() == Result::Pending);
        CHECK(!pipe.RequestExit(RequestExit)); // Both slots still in flight
        script.Expect("WBLATDRP");

        // Overlap case: Slot 0 retires while Slot 1 is still pending -> SlotReady() reports
        // Complete for the freed slot, while Fence() continues reporting Pending (not Complete).
        OK(gate->Signal(20));
        while (pipe.SlotReady() == Result::Pending) Sleep(1);
        CHECK(pipe.SlotReady() == Result::Complete && pipe.Fence() == Result::Pending);
        CHECK(!pipe.RequestExit(RequestExit));
        CHECK(!pipe.Stop() && pipe.Status().draining);

        OK(gate->Signal(21));
        Verify(d, q, b.Get(), 0, 0);
        Verify(d, q, b.Get(), 1, 1);
        CHECK(pipe.Stop() && References(b.Get()) == baseline);
        script.Expect("khs");
    }

    std::puts("PASS OpenXR D3D12 instance and session: scripted dispatch, WARP stereo, restart, deferred cleanup, 2-slot pipelining");
}
