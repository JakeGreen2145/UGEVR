#include "D3D12Warp.h"
#include "../../src/OpenVRD3D12Submission.h"
#include <d3d12sdklayers.h>

using Status = SubmissionStatus;
constexpr auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
constexpr auto submitted = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
constexpr auto shaderRead = OpenVRSubmission::Destination::ShaderRead;

struct Script {
    ID3D12Device* device;
    ID3D12CommandQueue* queue;
    OpenVRSubmission& adapter;
    OpenVRLease& lease;
    OpenVRFrame frame;
    ID3D12Resource* expected[2];
    unsigned calls = 0;
    vr::EVRCompositorError errors[2]{};
    D3D12_RESOURCE_STATES state = submitted;

    vr::EVRCompositorError Submit(vr::EVREye eye, const vr::Texture_t* texture,
                                  const vr::VRTextureBounds_t* bounds, vr::EVRSubmitFlags flags) {
        const unsigned index = calls++;
        CHECK(index < 2 && eye == (index ? vr::Eye_Right : vr::Eye_Left));
        CHECK(texture->eType == vr::TextureType_DirectX12 && texture->eColorSpace == vr::ColorSpace_Auto);
        CHECK(bounds->uMin == 0 && bounds->uMax == 1 && bounds->vMin == 1 && bounds->vMax == 0);
        CHECK(flags == vr::Submit_Default);
        auto* data = static_cast<vr::D3D12TextureData_t*>(texture->handle);
        CHECK(data && data->m_pResource == expected[index]);
        CHECK(data->m_pCommandQueue == queue && data->m_nNodeMask == 0);
        CHECK(lease.Held() && !lease.Retire(frame));
        CHECK(adapter.Submit(frame, this).status == Status::StaleFrame);
        Verify(device, queue, data->m_pResource, 0, index, state);
        return errors[index];
    }
};

static void CheckCopySourceReuse(ID3D12Device* device, ID3D12CommandQueue* queue, const Stereo& pair) {
    OpenVRLease lease;
    OpenVRSubmission adapter(device, queue, 6, lease);
    Script script{device, queue, adapter, lease, {}, {pair.target.resource, pair.secondTarget.resource}};
    script.state = source;
    auto mismatched = pair;
    mismatched.target.state = submitted;
    CHECK(adapter.Queue(queue, {6, 1, 1}, mismatched).transfer == Result::InvalidState);
    // Reuse the caller's original COPY_SOURCE declarations for the second copy.
    for (uint64_t frame : {1u, 2u}) {
        script.frame = {6, frame, 1};
        script.calls = 0;
        CHECK(adapter.Queue(queue, script.frame, pair).transfer == Result::Queued);
        Commands(device).Run(queue);
        CHECK(adapter.Submit(script.frame, &script).status == Status::Submitted);
        CHECK(script.calls == 2 && lease.Retire(script.frame));
    }
}

struct AsyncCompositor {
    ID3D12CommandQueue* expectedQueue;
    ID3D12Resource* expected[2];
    unsigned calls = 0;

    vr::EVRCompositorError Submit(vr::EVREye eye, const vr::Texture_t* texture,
                                  const vr::VRTextureBounds_t*, vr::EVRSubmitFlags) {
        const unsigned index = calls++;
        CHECK(index < 2 && eye == (index ? vr::Eye_Right : vr::Eye_Left));
        auto* data = static_cast<vr::D3D12TextureData_t*>(texture->handle);
        CHECK(data && data->m_pResource == expected[index] && data->m_pCommandQueue == expectedQueue);
        return vr::VRCompositorError_None;
    }
};

static void CheckAppQueueCopyRetirement(
    ID3D12Device* device,
    ID3D12CommandQueue* queue,
    ID3D12CommandQueue* other,
    const Stereo& pair) {
    OpenVRLease lease;
    OpenVRSubmission adapter(device, queue, 9, lease);
    ID3D12Resource* const texA = pair.target.resource;
    ID3D12Resource* const texB = pair.secondTarget.resource;

    // No receipts recorded yet.
    CHECK(!adapter.QueryAppQueueCopyRetirement(texA, queue).appQueueCopyRetired);
    CHECK(!adapter.QueryAppQueueCopyRetirement(texB, queue).appQueueCopyRetired);

    ComPtr<ID3D12Fence> submitGate;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&submitGate)));

    // 1. Frame 1: gate the submitting queue BEFORE Submit() so post-Submit fence stays pending.
    const OpenVRFrame f1{9, 1, 1};
    CHECK(adapter.Queue(queue, f1, pair).transfer == Result::Queued);
    Commands(device).Run(queue);

    OK(queue->Wait(submitGate.Get(), 1));
    AsyncCompositor comp{queue, {texA, texB}};
    const auto rep1 = adapter.Submit(f1, &comp);
    CHECK(rep1.status == Status::Submitted && comp.calls == 2);
    CHECK(rep1.leftReceipt.signalSucceeded && rep1.rightReceipt.signalSucceeded);
    CHECK(rep1.leftReceipt.texture == texA && rep1.rightReceipt.texture == texB);
    CHECK(rep1.leftReceipt.frameIndex == 1 && rep1.rightReceipt.frameIndex == 1);
    CHECK(rep1.leftReceipt.fenceValue > 0 && rep1.rightReceipt.fenceValue > rep1.leftReceipt.fenceValue);

    // No completion before the fence retires on the submitting queue.
    const auto pendingA1 = adapter.QueryAppQueueCopyRetirement(texA, queue);
    const auto pendingB1 = adapter.QueryAppQueueCopyRetirement(texB, queue);
    CHECK(pendingA1.fenceValue == rep1.leftReceipt.fenceValue && !pendingA1.appQueueCopyRetired);
    CHECK(pendingB1.fenceValue == rep1.rightReceipt.fenceValue && !pendingB1.appQueueCopyRetired);

    // Wrong queue refused even when that unrelated queue drains.
    Commands(device).Run(other);
    CHECK(!adapter.QueryAppQueueCopyRetirement(texA, other).appQueueCopyRetired);
    CHECK(!adapter.QueryAppQueueCopyRetirement(texB, other).appQueueCopyRetired);

    // Release gate and drain submitting queue -> both receipts retire.
    OK(submitGate->Signal(1));
    Commands(device).Run(queue);
    const auto doneA1 = adapter.QueryAppQueueCopyRetirement(texA, queue);
    const auto doneB1 = adapter.QueryAppQueueCopyRetirement(texB, queue);
    CHECK(doneA1.appQueueCopyRetired && doneA1.frameIndex == 1 && doneA1.fenceValue == rep1.leftReceipt.fenceValue);
    CHECK(doneB1.appQueueCopyRetired && doneB1.frameIndex == 1 && doneB1.fenceValue == rep1.rightReceipt.fenceValue);

    // Wrong queue is STILL refused even after the submitting queue drained.
    CHECK(!adapter.QueryAppQueueCopyRetirement(texA, other).appQueueCopyRetired);
    CHECK(!adapter.QueryAppQueueCopyRetirement(texB, other).appQueueCopyRetired);
    CHECK(lease.Retire(f1));

    // 2. Frame 2: reuse the exact same destination textures (texA, texB) behind a new gate.
    //    Receipts must advance strictly in order and supersede frame 1's retired status.
    const OpenVRFrame f2{9, 2, 1};
    CHECK(adapter.Queue(queue, f2, pair).transfer == Result::Queued);
    Commands(device).Run(queue);

    OK(queue->Wait(submitGate.Get(), 2));
    comp.calls = 0;
    const auto rep2 = adapter.Submit(f2, &comp);
    CHECK(rep2.status == Status::Submitted && comp.calls == 2);
    CHECK(rep2.leftReceipt.signalSucceeded && rep2.rightReceipt.signalSucceeded);
    CHECK(rep2.leftReceipt.frameIndex == 2 && rep2.rightReceipt.frameIndex == 2);
    CHECK(rep2.leftReceipt.fenceValue > rep1.rightReceipt.fenceValue);
    CHECK(rep2.rightReceipt.fenceValue > rep2.leftReceipt.fenceValue);

    const auto pendingA2 = adapter.QueryAppQueueCopyRetirement(texA, queue);
    const auto pendingB2 = adapter.QueryAppQueueCopyRetirement(texB, queue);
    CHECK(pendingA2.frameIndex == 2 && pendingA2.fenceValue == rep2.leftReceipt.fenceValue && !pendingA2.appQueueCopyRetired);
    CHECK(pendingB2.frameIndex == 2 && pendingB2.fenceValue == rep2.rightReceipt.fenceValue && !pendingB2.appQueueCopyRetired);

    OK(submitGate->Signal(2));
    Commands(device).Run(queue);
    const auto doneA2 = adapter.QueryAppQueueCopyRetirement(texA, queue);
    const auto doneB2 = adapter.QueryAppQueueCopyRetirement(texB, queue);
    CHECK(doneA2.frameIndex == 2 && doneA2.fenceValue == rep2.leftReceipt.fenceValue && doneA2.appQueueCopyRetired);
    CHECK(doneB2.frameIndex == 2 && doneB2.fenceValue == rep2.rightReceipt.fenceValue && doneB2.appQueueCopyRetired);
    CHECK(lease.Retire(f2));

    // 3. Anti-aliasing regression: destroying a submitted texture and creating new textures
    //    (even if the allocator reuses the freed address) must NEVER inherit a stale receipt.
    {
        auto ephemA = Texture2D(device);
        auto ephemB = Texture2D(device);
        Commands toSrc(device);
        D3D12_RESOURCE_BARRIER b[2]{};
        b[0].Transition = {ephemA.Get(), 0, rt, source};
        b[1].Transition = {ephemB.Get(), 0, rt, source};
        toSrc.list->ResourceBarrier(2, b);
        toSrc.Run(queue);

        const Stereo ephemPair{pair.left, pair.right, {ephemA.Get(), source}, {ephemB.Get(), source}};
        const OpenVRFrame f3{9, 3, 1};
        CHECK(adapter.Queue(queue, f3, ephemPair).transfer == Result::Queued);
        Commands(device).Run(queue);
        AsyncCompositor ephemComp{queue, {ephemA.Get(), ephemB.Get()}};
        const auto rep3 = adapter.Submit(f3, &ephemComp);
        CHECK(rep3.status == Status::Submitted && rep3.leftReceipt.textureToken != 0);
        Commands(device).Run(queue);
        CHECK(adapter.QueryAppQueueCopyRetirement(ephemA.Get(), queue).appQueueCopyRetired);
        CHECK(lease.Retire(f3));

        // Destroy the submitted textures completely so their addresses can be recycled.
        const ID3D12Resource* oldPtrA = ephemA.Get();
        const ID3D12Resource* oldPtrB = ephemB.Get();
        ephemA.Reset();
        ephemB.Reset();

        // Allocate fresh textures; even if D3D12/LFH reuses oldPtrA or oldPtrB,
        // none of them may inherit the destroyed texture's retired receipt!
        for (int i = 0; i < 16; ++i) {
            auto fresh = Texture2D(device);
            const auto qRes = adapter.QueryAppQueueCopyRetirement(fresh.Get(), queue);
            CHECK(!qRes.appQueueCopyRetired && qRes.fenceValue == 0 && qRes.textureToken == 0);
            if (fresh.Get() == oldPtrA || fresh.Get() == oldPtrB) {
                // Explicitly exercised address reuse!
                CHECK(!qRes.appQueueCopyRetired);
            }
        }
    }
}

int main() {
    ComPtr<ID3D12Debug> debug;
    if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)))) debug->EnableDebugLayer();
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    ComPtr<ID3D12InfoQueue> messages;
    if (debug) {
        OK(device.As(&messages));
        D3D12_MESSAGE_SEVERITY severity[] = {D3D12_MESSAGE_SEVERITY_CORRUPTION, D3D12_MESSAGE_SEVERITY_ERROR};
        D3D12_INFO_QUEUE_FILTER filter{};
        filter.AllowList.NumSeverities = 2;
        filter.AllowList.pSeverityList = severity;
        OK(messages->PushStorageFilter(&filter));
    }
    auto* d = device.Get();
    auto queue = Queue(d), other = Queue(d), copy = Queue(d, D3D12_COMMAND_LIST_TYPE_COPY);
    auto* q = queue.Get();
    auto left = Texture2D(d), right = Texture2D(d), a = Texture2D(d), b = Texture2D(d);
    Paint(d, q, left.Get(), 0);
    Paint(d, q, right.Get(), 1);
    Paint(d, q, a.Get(), 2);
    Paint(d, q, b.Get(), 2);
    Commands setup(d);
    D3D12_RESOURCE_BARRIER transitions[2]{};
    transitions[0].Transition = {a.Get(), 0, rt, source};
    transitions[1].Transition = {b.Get(), 0, rt, source};
    setup.list->ResourceBarrier(2, transitions);
    setup.Run(q);

    const Stereo pair{{left.Get(), rt}, {right.Get(), rt}, {a.Get(), source}, {b.Get(), source}};
    const Stereo reused{pair.left, pair.right, {a.Get(), submitted}, {b.Get(), submitted}};
    const OpenVRFrame first{7, 1, 3}, second{7, 2, 3}, third{7, 3, 3};
    OpenVRLease lease;
    CHECK(OpenVRSubmission(d, copy.Get(), 7, lease).Queue(copy.Get(), first, pair).transfer == Result::InvalidBinding);
    CHECK(OpenVRSubmission(nullptr, q, 7, lease).Queue(q, first, pair).transfer == Result::InvalidBinding);
    ComPtr<ID3D12Fence> gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    const auto before = References(a.Get());
    {
        OpenVRSubmission adapter(d, q, 7, lease);
        Script script{d, q, adapter, lease, first, {a.Get(), b.Get()}};
        CHECK(adapter.Submit(first, &script).status == Status::StaleFrame);
        CHECK(adapter.Queue(other.Get(), first, pair).transfer == Result::WrongQueue);
        CHECK(adapter.Queue(q, {6, 1, 3}, pair).transfer == Result::StaleGeneration);
        CHECK(adapter.Queue(q, {7, 0, 3}, pair).status == Status::StaleFrame);
        CHECK(adapter.Queue(q, {7, 1, 0}, pair).status == Status::StaleFrame);
        auto bad = pair;
        bad.secondTarget = {};
        CHECK(adapter.Queue(q, first, bad).transfer == Result::InvalidTexture);
        bad.secondTarget = bad.target;
        CHECK(adapter.Queue(q, first, bad).transfer == Result::InvalidTexture);
        bad.secondTarget = {b.Get(), rt};
        CHECK(adapter.Queue(q, first, bad).transfer == Result::InvalidState);
        Verify(d, q, a.Get(), 0, 2, source);
        Verify(d, q, b.Get(), 0, 2, source);

        OK(q->Wait(gate.Get(), 1));
        CHECK(adapter.Queue(q, first, pair, shaderRead).transfer == Result::Queued);
        CHECK(adapter.Submit(first, &script).transfer == Result::Pending);
        CHECK(adapter.Discard(first).transfer == Result::Pending);
        CHECK(adapter.Queue(q, second, pair).status == Status::Busy);
        CHECK(!lease.Held() && !script.calls);
        OK(gate->Signal(1));
        Commands(d).Run(q);
        CHECK(adapter.Submit(first, nullptr).status == Status::Unavailable);
        CHECK(adapter.Submit({8, 1, 3}, &script).status == Status::StaleFrame);
        CHECK(adapter.Submit({7, 1, 4}, &script).status == Status::StaleFrame);
        CHECK(adapter.Submit(second, &script).status == Status::StaleFrame);
        CHECK(!script.calls);
        for (auto frame : {first, second, third}) {
            script.frame = frame;
            script.calls = 0;
            if (frame.number > 1) {
                CHECK(adapter.Queue(q, frame, reused, shaderRead).transfer == Result::Queued);
                Commands(d).Run(q);
                script.errors[frame.number - 2] = vr::VRCompositorError_InvalidTexture;
            }
            const auto report = adapter.Submit(frame, &script);
            CHECK(report.status == (frame.number == 1 ? Status::Submitted : Status::Rejected));
            CHECK(report.left == script.errors[0] && report.right == script.errors[1]);
            CHECK(adapter.Submit(frame, &script).status == Status::StaleFrame);
            CHECK(script.calls == 2 && lease.Held());
            CHECK(adapter.Queue(q, {7, 4, 3}, pair).status == Status::Busy);
            CHECK(!lease.Retire({7, frame.number, 4}));
            if (frame == third) break;
            CHECK(lease.Retire(frame) && !lease.Held());
            CHECK(References(a.Get()) == before);
            CHECK(adapter.Queue(q, first, pair).status == Status::StaleFrame);
            CHECK(adapter.Queue(q, {7, frame.number, 4}, pair).status == Status::StaleFrame);
            script.errors[0] = vr::VRCompositorError_None;
        }
    }
    CHECK(References(a.Get()) > before);
    CHECK(lease.Retire(third) && References(a.Get()) == before);

    {
        OpenVRSubmission departing(d, q, 8, lease);
        CHECK(departing.Queue(q, {8, 1, 1}, reused, shaderRead).transfer == Result::Queued);
        Commands(d).Run(q);
        CHECK(departing.Discard({8, 1, 2}).status == Status::StaleFrame);
        CHECK(departing.Discard({8, 1, 1}).transfer == Result::Complete);
        CHECK(departing.Queue(q, {8, 1, 2}, pair).status == Status::StaleFrame);
        OK(q->Wait(gate.Get(), 2));
        CHECK(departing.Queue(q, {8, 2, 2}, reused, shaderRead).transfer == Result::Queued);
    }
    CHECK(Transfer::Collect() == 1 && !lease.Held());
    left.Reset();
    right.Reset();
    OK(gate->Signal(2));
    Verify(d, q, a.Get(), 0, 0, submitted);
    Verify(d, q, b.Get(), 0, 1, submitted);
    CHECK(Transfer::Collect() == 0 && References(a.Get()) == before);
    // Return the fixture destinations to COPY_SOURCE before testing the
    // default route. Verify above left them in PIXEL_SHADER_RESOURCE.
    Commands restore(d);
    transitions[0].Transition.StateBefore = submitted;
    transitions[1].Transition.StateBefore = submitted;
    restore.list->ResourceBarrier(2, transitions);
    restore.Run(q);
    left = Texture2D(d);
    right = Texture2D(d);
    Paint(d, q, left.Get(), 0);
    Paint(d, q, right.Get(), 1);
    CheckCopySourceReuse(d, q, {{left.Get(), rt}, {right.Get(), rt}, pair.target, pair.secondTarget});
    CheckAppQueueCopyRetirement(d, q, other.Get(), {{left.Get(), rt}, {right.Get(), rt}, pair.target, pair.secondTarget});
    CHECK(!messages || messages->GetNumStoredMessagesAllowedByRetrievalFilter() == 0);
    std::puts(messages ? "D3D12 debug layer: zero state errors" : "D3D12 debug layer unavailable");
    std::puts("OpenVR D3D12 WARP passed: consecutive COPY_SOURCE and shader-read pairs, eye bytes, frame identity, retirement");
}
