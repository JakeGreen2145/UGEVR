#include "../../src/D3D12Transfer.h"
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <cstdio>
#include <initializer_list>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d12;
using Resource = ComPtr<ID3D12Resource>;
constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
constexpr UINT width = 13, height = 7;

#define CHECK(condition) do { if (!(condition)) { \
    std::fprintf(stderr, "Check failed at line %d: %s\n", __LINE__, #condition); \
    ExitProcess(1); } } while (false)
#define OK(call) CHECK(SUCCEEDED(call))

static ComPtr<ID3D12CommandQueue> Queue(ID3D12Device* device,
    D3D12_COMMAND_LIST_TYPE type = D3D12_COMMAND_LIST_TYPE_DIRECT) {
    D3D12_COMMAND_QUEUE_DESC desc{};
    desc.Type = type;
    ComPtr<ID3D12CommandQueue> queue;
    OK(device->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue)));
    return queue;
}

static Resource Texture2D(ID3D12Device* device, UINT16 slices = 1, UINT w = width,
                          DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = height;
    desc.DepthOrArraySize = slices;
    desc.MipLevels = 1;
    desc.Format = format;
    desc.SampleDesc.Count = 1;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    Resource resource;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr,
                                        IID_PPV_ARGS(&resource)));
    return resource;
}

struct Commands {
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    Commands(ID3D12Device* device) {
        OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
        OK(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)));
        OK(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr,
                                     IID_PPV_ARGS(&list)));
    }
    void Run(ID3D12CommandQueue* queue) {
        OK(list->Close());
        ID3D12CommandList* commands[] = {list.Get()};
        queue->ExecuteCommandLists(1, commands);
        OK(queue->Signal(fence.Get(), 1));
        const auto start = GetTickCount64();
        while (fence->GetCompletedValue() == 0) {
            CHECK(GetTickCount64() - start < 5000);
            Sleep(1);
        }
        CHECK(fence->GetCompletedValue() == 1);
    }
};

static void Paint(ID3D12Device* device, ID3D12CommandQueue* queue, ID3D12Resource* texture, UINT channel) {
    Commands commands(device);
    ComPtr<ID3D12DescriptorHeap> views;
    D3D12_DESCRIPTOR_HEAP_DESC desc{};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    desc.NumDescriptors = 1;
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&views)));
    const auto handle = views->GetCPUDescriptorHandleForHeapStart();
    device->CreateRenderTargetView(texture, nullptr, handle);
    float color[] = {0, 0, 0, 1};
    commands.list->ClearRenderTargetView(handle, color, 0, nullptr);
    color[channel] = 1;
    const D3D12_RECT rect{2, 1, 9, 4};
    commands.list->ClearRenderTargetView(handle, color, 1, &rect);
    commands.Run(queue);
}

static void Verify(ID3D12Device* device, ID3D12CommandQueue* queue, ID3D12Resource* texture,
                   UINT slice, UINT channel) {
    Commands commands(device);
    D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
    dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    const auto desc = texture->GetDesc();
    UINT64 bytes = 0;
    device->GetCopyableFootprints(&desc, slice, 1, 0, &dst.PlacedFootprint, nullptr, nullptr, &bytes);
    D3D12_RESOURCE_DESC buffer{};
    buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    buffer.Width = bytes;
    buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
    buffer.SampleDesc.Count = 1;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_READBACK;
    Resource staging;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
        D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&staging)));
    dst.pResource = staging.Get();
    src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
    src.pResource = texture;
    src.SubresourceIndex = slice;
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition = {texture, slice, rt, D3D12_RESOURCE_STATE_COPY_SOURCE};
    commands.list->ResourceBarrier(1, &barrier);
    commands.list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    barrier.Transition = {texture, slice, D3D12_RESOURCE_STATE_COPY_SOURCE, rt};
    commands.list->ResourceBarrier(1, &barrier);
    commands.Run(queue);
    void* mapped = nullptr;
    OK(staging->Map(0, nullptr, &mapped));
    for (UINT y = 0; y < height; ++y) {
        auto* row = static_cast<const BYTE*>(mapped) + y * dst.PlacedFootprint.Footprint.RowPitch;
        for (UINT x = 0; x < width; ++x) {
            const bool inside = x >= 2 && x < 9 && y >= 1 && y < 4;
            for (UINT c = 0; c < 4; ++c)
                CHECK(row[4 * x + c] == ((c == 3 || (c == channel && inside)) ? 255 : 0));
        }
    }
    const D3D12_RANGE written{};
    staging->Unmap(0, &written);
}

static ULONG References(ID3D12Resource* texture) {
    texture->AddRef();
    return texture->Release();
}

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
    std::puts("D3D12 WARP passed: refusals, stereo bytes, reuse, gated retirement");
}
