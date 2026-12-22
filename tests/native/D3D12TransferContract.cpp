#include "D3D12Warp.h"

int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto queue = Queue(d);
    auto* q = queue.Get();
    auto other = Queue(d);
    auto copy = Queue(d, D3D12_COMMAND_LIST_TYPE_COPY);
    CHECK(Transfer(d, copy.Get(), 7).Poll() == Result::InvalidBinding);
    CHECK(Transfer(d, q, 0).Poll() == Result::InvalidBinding);
    CHECK(Transfer(nullptr, q, 7).Poll() == Result::InvalidBinding);

    auto left = Texture2D(d), right = Texture2D(d), array = Texture2D(d, 2);
    auto a = Texture2D(d), b = Texture2D(d);
    Paint(d, q, left.Get(), 0);
    Paint(d, q, right.Get(), 1);
    Paint(d, q, array.Get(), 2);
    Paint(d, q, a.Get(), 2);
    Paint(d, q, b.Get(), 2);
    const Stereo pair{{left.Get(), rt}, {right.Get(), rt}, {array.Get(), rt}};
    const Stereo separate{pair.left, pair.right, {a.Get(), rt}, {b.Get(), rt}};
    Transfer transfer(d, q, 7);
    CHECK(transfer.Poll() == Result::Ready);
    CHECK(transfer.Copy(other.Get(), 7, pair) == Result::WrongQueue);
    CHECK(transfer.Copy(q, 6, pair) == Result::StaleGeneration);
    auto bad = pair;
    bad.right.state = D3D12_RESOURCE_STATE_DEPTH_WRITE;
    CHECK(transfer.Copy(q, 7, bad) == Result::InvalidState);
    auto narrow = Texture2D(d, 1, width - 1);
    auto bgra = Texture2D(d, 1, width, DXGI_FORMAT_B8G8R8A8_UNORM);
    for (auto* invalid : {left.Get(), array.Get(), narrow.Get(), bgra.Get(), static_cast<ID3D12Resource*>(nullptr)}) {
        bad.right = {invalid, rt};
        CHECK(transfer.Copy(q, 7, bad) == Result::InvalidTexture);
    }
    bad = separate;
    bad.secondTarget = bad.target;
    CHECK(transfer.Copy(q, 7, bad) == Result::InvalidTexture);
    bad.secondTarget = {};
    CHECK(transfer.Copy(q, 7, bad) == Result::InvalidTexture);
    Verify(d, q, array.Get(), 0, 2);
    Verify(d, q, array.Get(), 1, 2);
    Verify(d, q, a.Get(), 0, 2);
    CHECK(transfer.Poll() == Result::Ready);

    ComPtr<ID3D12Fence> gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    const auto before = References(left.Get());
    OK(q->Wait(gate.Get(), 1));
    CHECK(transfer.Copy(q, 7, pair) == Result::Queued);
    CHECK(transfer.Poll() == Result::Pending);
    CHECK(transfer.Copy(q, 7, separate) == Result::Pending);
    CHECK(References(left.Get()) > before);
    OK(gate->Signal(1));
    Verify(d, q, array.Get(), 0, 0);
    Verify(d, q, array.Get(), 1, 1);
    Verify(d, q, a.Get(), 0, 2);
    CHECK(transfer.Poll() == Result::Complete);
    CHECK(References(left.Get()) == before);
    CHECK(transfer.Copy(q, 7, separate) == Result::Queued);
    Verify(d, q, a.Get(), 0, 0);
    Verify(d, q, b.Get(), 0, 1);
    Verify(d, q, left.Get(), 0, 0);
    Verify(d, q, right.Get(), 0, 1);
    CHECK(transfer.Poll() == Result::Complete);

    // Exercise a source already in copy state and a target in a shader read state.
    const auto changeStates = [&](bool restore) {
        Commands commands(d);
        D3D12_RESOURCE_BARRIER transitions[2]{};
        const auto read = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
        const auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
        transitions[0].Transition = {left.Get(), 0, restore ? source : rt, restore ? rt : source};
        transitions[1].Transition = {a.Get(), 0, restore ? read : rt, restore ? rt : read};
        commands.list->ResourceBarrier(2, transitions);
        commands.Run(q);
    };
    Paint(d, q, a.Get(), 2);
    changeStates(false);
    auto mixed = separate;
    mixed.left.state = D3D12_RESOURCE_STATE_COPY_SOURCE;
    mixed.target.state = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    Paint(d, q, b.Get(), 2);
    CHECK(transfer.Copy(q, 7, mixed) == Result::Queued);
    changeStates(true);
    CHECK(transfer.Poll() == Result::Complete);
    Verify(d, q, a.Get(), 0, 0);
    Verify(d, q, b.Get(), 0, 1);

    const auto arrayBefore = References(array.Get());
    OK(q->Wait(gate.Get(), 2));
    {
        Transfer departing(d, q, 8);
        CHECK(departing.Copy(q, 7, pair) == Result::StaleGeneration);
        CHECK(departing.Copy(q, 8, {pair.right, pair.left, pair.target}) == Result::Queued);
    }
    CHECK(Transfer::Collect() == 1);
    CHECK(References(left.Get()) > before);
    CHECK(References(array.Get()) > arrayBefore);
    left.Reset();
    right.Reset();
    OK(gate->Signal(2));
    Verify(d, q, array.Get(), 0, 1);
    Verify(d, q, array.Get(), 1, 0);
    CHECK(Transfer::Collect() == 0);
    CHECK(References(array.Get()) == arrayBefore);

    // 2-slot double-buffered pipelining contract:
    // - invalid slot counts (0, 3) fail closed
    // - 2 overlapping frames queue without stalling on Slot 0's fence
    // - 3rd frame while both slots are in flight returns Pending (zero use-before-retire)
    // - retiring Slot 0 unlocks Slot 0 reuse while Slot 1 stays in flight (Poll() remains Pending)
    // - teardown with both slots in flight retains resources until BOTH slots retire
    CHECK(Transfer(d, q, 11, 0).Poll() == Result::InvalidBinding);
    CHECK(Transfer(d, q, 11, 3).Poll() == Result::InvalidBinding);
    auto left2 = Texture2D(d), right2 = Texture2D(d);
    Paint(d, q, left2.Get(), 0);
    Paint(d, q, right2.Get(), 1);
    Paint(d, q, array.Get(), 2);
    Paint(d, q, a.Get(), 2);
    Paint(d, q, b.Get(), 2);
    const Stereo pairA{{left2.Get(), rt}, {right2.Get(), rt}, {array.Get(), rt}};
    const Stereo pairB{{left2.Get(), rt}, {right2.Get(), rt}, {a.Get(), rt}, {b.Get(), rt}};
    const auto refsArray2 = References(array.Get());
    const auto refsA2 = References(a.Get());
    {
        Transfer pipelined(d, q, 11, 2);
        CHECK(pipelined.Poll() == Result::Ready && pipelined.SlotReady() == Result::Ready);

        // Slot 0 blocked on gate=10
        OK(q->Wait(gate.Get(), 10));
        CHECK(pipelined.Copy(q, 11, pairA) == Result::Queued);
        CHECK(pipelined.Poll() == Result::Pending);
        CHECK(pipelined.SlotReady() == Result::Ready); // Slot 1 is free!

        // Slot 1 blocked on gate=11 while Slot 0 is still pending
        OK(q->Wait(gate.Get(), 11));
        CHECK(pipelined.Copy(q, 11, pairB) == Result::Queued);
        CHECK(pipelined.Poll() == Result::Pending);
        CHECK(pipelined.SlotReady() == Result::Pending); // Both slots in flight!
        CHECK(pipelined.Copy(q, 11, pairA) == Result::Pending); // Backpressure, zero use-before-retire
        CHECK(References(array.Get()) > refsArray2 && References(a.Get()) > refsA2);

        // Retire Slot 0 (gate=10) while Slot 1 (gate=11) stays pending
        OK(gate->Signal(10));
        while (pipelined.SlotReady() == Result::Pending) Sleep(1);
        CHECK(pipelined.SlotReady() == Result::Complete);
        CHECK(pipelined.Poll() == Result::Pending); // Slot 1 still in flight!
        CHECK(References(array.Get()) == refsArray2); // Slot 0 resources released
        CHECK(References(a.Get()) > refsA2); // Slot 1 resources still retained

        // Reuse Slot 0 cleanly while Slot 1 is still pending (gate=12)
        OK(q->Wait(gate.Get(), 12));
        CHECK(pipelined.Copy(q, 11, pairA) == Result::Queued);
        CHECK(pipelined.SlotReady() == Result::Pending);
        CHECK(References(array.Get()) > refsArray2);
    }
    // Destroyed with BOTH Slot 1 (gate=11) and Slot 0 (gate=12) in flight!
    CHECK(Transfer::Collect() == 1);
    OK(gate->Signal(11));
    // Slot 1 retires, but Slot 0 (gate=12) is still pending -> Collect must still retain!
    while (References(a.Get()) > refsA2) {
        CHECK(Transfer::Collect() == 1);
        Sleep(1);
    }
    CHECK(Transfer::Collect() == 1);
    CHECK(References(array.Get()) > refsArray2);
    OK(gate->Signal(12));
    Verify(d, q, array.Get(), 0, 0);
    Verify(d, q, array.Get(), 1, 1);
    Verify(d, q, a.Get(), 0, 0);
    Verify(d, q, b.Get(), 0, 1);
    CHECK(Transfer::Collect() == 0);
    CHECK(References(array.Get()) == refsArray2 && References(a.Get()) == refsA2);

    std::puts("D3D12 WARP passed: refusals, stereo bytes, reuse, gated retirement, 2-slot pipelining");
}
