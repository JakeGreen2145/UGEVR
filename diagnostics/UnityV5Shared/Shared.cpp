// One process, one WARP device, two DIRECT queues. No caller-supplied handles.
#include "../../tests/native/D3D12Warp.h"
#include "../UnityV5Copy/Copy.h"
#include <cstring>
#include <fstream>
#include <string>
#include <vector>

namespace fixture {
constexpr UINT width = 1024, height = 1024, packed = 2 * width * 4, padded = packed + 256;
constexpr auto format = DXGI_FORMAT_B8G8R8A8_UNORM;
constexpr auto common = D3D12_RESOURCE_STATE_COMMON;
constexpr auto copySource = D3D12_RESOURCE_STATE_COPY_SOURCE, copyDest = D3D12_RESOURCE_STATE_COPY_DEST;
constexpr UINT64 value = 17;
using Fence = ComPtr<ID3D12Fence>;

// Same independent fixture pattern as the D3D11 producer. Padding never belongs to the raster.
std::vector<BYTE> Pattern() {
    std::vector<BYTE> bytes(packed * height);
    for (UINT y = 0; y < height; ++y)
        for (UINT x = 0; x < 2 * width; ++x) {
            auto* p = &bytes[y * packed + x * 4];
            p[0] = BYTE(x);
            p[1] = BYTE(y);
            p[2] = BYTE((x >> 8) + 16 * (y >> 8));
            p[3] = 255;
        }
    constexpr UINT centers[] = {358, 460, 563, 665};
    constexpr UINT words[] = {0x9e07, 0xfc5c};
    for (UINT eye = 0; eye < 2; ++eye)
        for (UINT i = 0; i < 16; ++i)
            std::memset(&bytes[packed * centers[i / 4] + 4 * (width * eye + centers[i % 4])],
                        words[eye] & (0x8000u >> i) ? 255 : 0, 3);
    return bytes;
}

const auto expected = Pattern();
UINT64 privateDone;
UINT pixels[2];
bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    return !std::memcmp(pixel, &expected[y * packed + 4 * (eye * width + x)], 4);
}
#define UGEVR_V5_CAMERA
#include "../UnityV5Player/Readback.inl"
#undef UGEVR_V5_CAMERA

UINT64 Adapter(ID3D12Device* device) {
    const auto id = device->GetAdapterLuid();
    return (UINT64(UINT(id.HighPart)) << 32) | id.LowPart;
}

Resource Make(ID3D12Device* device, UINT w, UINT16 slices, D3D12_RESOURCE_STATES state,
              D3D12_HEAP_TYPE type = D3D12_HEAP_TYPE_DEFAULT, bool shared = false) {
    const bool texture = type == D3D12_HEAP_TYPE_DEFAULT;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = type;
    heap.CreationNodeMask = heap.VisibleNodeMask = 1;
    D3D12_RESOURCE_DESC d{};
    d.Dimension = texture ? D3D12_RESOURCE_DIMENSION_TEXTURE2D : D3D12_RESOURCE_DIMENSION_BUFFER;
    d.Width = w;
    d.Height = texture ? height : 1;
    d.DepthOrArraySize = slices;
    d.MipLevels = 1;
    d.SampleDesc.Count = 1;
    d.Layout = texture ? D3D12_TEXTURE_LAYOUT_UNKNOWN : D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    d.Format = texture ? format : DXGI_FORMAT_UNKNOWN;
    if (slices == 2) d.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    Resource result;
    OK(device->CreateCommittedResource(&heap, shared ? D3D12_HEAP_FLAG_SHARED : D3D12_HEAP_FLAG_NONE,
                                       &d, state, nullptr, IID_PPV_ARGS(&result)));
    return result;
}

void Barrier(Commands& cmd, ID3D12Resource* resource, D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, from, to};
    cmd.list->ResourceBarrier(1, &barrier);
}

D3D12_TEXTURE_COPY_LOCATION Footprint(ID3D12Resource* buffer, UINT pitch) {
    D3D12_TEXTURE_COPY_LOCATION location{};
    location.pResource = buffer;
    location.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    location.PlacedFootprint.Footprint = {format, width * 2, height, 1, pitch};
    return location;
}

template<class T> ComPtr<T> Reopen(ID3D12Device* device, T* local) {
    HANDLE handle = nullptr;
    OK(device->CreateSharedHandle(local, nullptr, GENERIC_ALL, nullptr, &handle));
    ComPtr<T> imported;
    const HRESULT result = device->OpenSharedHandle(handle, IID_PPV_ARGS(&imported));
    CHECK(CloseHandle(handle));
    OK(result);
    return imported;
}

struct Key {
    UINT64 generation, frameId, luid, completion;
};

// The owner binds both objects to one immutable record. Receiving a raw
// texture handle alone would not grant permission to read or release it.
struct Lease {
    const Key key;
    Resource image;
    Fence written;
    bool consumed = false, invalid = false, retired = false;
    int readback = 0;

    bool Same(Key k) const {
        return k.generation == key.generation && k.frameId == key.frameId &&
               k.luid == key.luid && k.completion == key.completion;
    }
    bool Acquire(ID3D12Device* device, Key requested) {
        if (consumed || !Same(requested) || !key.generation || !key.frameId || !key.luid ||
            key.luid != Adapter(device) || !key.completion || key.completion == UINT64_MAX ||
            FAILED(device->GetDeviceRemovedReason()) || written->GetCompletedValue() != key.completion) return false;
        const auto d = image->GetDesc();
        if (d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.Width != 2 * width ||
            d.Height != height || d.Format != format || d.DepthOrArraySize != 1 || d.MipLevels != 1 ||
            d.SampleDesc.Count != 1 || d.SampleDesc.Quality || d.Flags != D3D12_RESOURCE_FLAG_NONE) return false;
        consumed = true;
        return true;
    }
    int Observe() {
        CHECK(consumed && !retired && !readback && flight.started);
        readback = flight.Check();
        return readback;
    }
    bool Retire(Key current, bool acknowledged) {
        if (!consumed || retired) return false;
        // GPU completion cannot authenticate the owner's acknowledgement.
        // Only a later exact match may release these references for cleanup.
        if (!Same(current)) { invalid = true; return false; }
        if (readback != 1 || privateDone != 1 || written->GetCompletedValue() != key.completion)
            return false;
        if (!acknowledged) { invalid = true; return false; }
        image.Reset();
        written.Reset();
        retired = true;
        return !invalid;
    }
};

void Run(const std::string& mode) {
    CHECK(mode == "success" || mode == "stale" || mode == "unconfirmed" || mode == "late");
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> device;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto writer = Queue(d), reader = Queue(d);
    const Key key{1, 1200, Adapter(d), value};
    Fence ready, gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&ready)));
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    auto surface = Make(d, 2 * width, 1, common, D3D12_HEAP_TYPE_DEFAULT, true);
    Lease lease{key, Reopen(d, surface.Get()), Reopen(d, ready.Get())};
    auto upload = Make(d, packed * height, 1, D3D12_RESOURCE_STATE_GENERIC_READ, D3D12_HEAP_TYPE_UPLOAD);
    void* mapped = nullptr;
    OK(upload->Map(0, nullptr, &mapped));
    std::memcpy(mapped, expected.data(), expected.size());
    upload->Unmap(0, nullptr);
    Commands write(d);
    auto input = Footprint(upload.Get(), packed);
    D3D12_TEXTURE_COPY_LOCATION output{};
    output.pResource = surface.Get();
    Barrier(write, surface.Get(), common, copyDest);
    write.list->CopyTextureRegion(&output, 0, 0, 0, &input, nullptr);
    Barrier(write, surface.Get(), copyDest, common);
    OK(write.list->Close());
    ID3D12CommandList* work[] = {write.list.Get()};
    OK(writer->Wait(gate.Get(), 1));
    writer->ExecuteCommandLists(1, work);
    OK(writer->Signal(ready.Get(), value));
    CHECK(!lease.Acquire(d, key) && !lease.consumed);
    OK(gate->Signal(1));
    Commands(d).Run(writer.Get());
    CHECK(lease.written->GetCompletedValue() == value);
    auto stale = key, foreign = key, previous = key, uncertain = key;
    ++stale.generation;
    foreign.luid ^= 1;
    --previous.frameId;
    uncertain.completion = UINT64_MAX;
    CHECK(!lease.Acquire(d, stale) && !lease.Acquire(d, foreign) && !lease.Acquire(d, previous));
    CHECK(!lease.Acquire(d, uncertain) && !lease.consumed);
    {
        // Even matching metadata must agree with the actual importing device.
        Lease wrongAdapter{foreign, lease.image, lease.written};
        CHECK(!wrongAdapter.Acquire(d, foreign));
        auto old = key;
        --old.completion;
        Lease reused{old, lease.image, lease.written};
        CHECK(!reused.Acquire(d, old));
    }
    CHECK(lease.Acquire(d, key) && !lease.Acquire(d, key));

    // Read the original packed surface and split the two viewports on the
    // same queue. Finish before handing exclusive COPY_SOURCE eyes to V5.
    auto buffer = Make(d, padded * height, 1, copyDest, D3D12_HEAP_TYPE_READBACK);
    auto destination = Footprint(buffer.Get(), padded);
    Resource eyes[2]{Make(d, width, 1, copyDest), Make(d, width, 1, copyDest)};
    Commands split(d);
    D3D12_TEXTURE_COPY_LOCATION source{};
    source.pResource = lease.image.Get();
    Barrier(split, source.pResource, common, copySource);
    split.list->CopyTextureRegion(&destination, 0, 0, 0, &source, nullptr);
    for (UINT i = 0; i < 2; ++i) {
        D3D12_TEXTURE_COPY_LOCATION eye{};
        eye.pResource = eyes[i].Get();
        const D3D12_BOX box{width * i, 0, 0, width * (i + 1), height, 1};
        split.list->CopyTextureRegion(&eye, 0, 0, 0, &source, &box);
        Barrier(split, eye.pResource, copyDest, copySource);
    }
    Barrier(split, source.pResource, copySource, common);
    split.Run(reader.Get());

    auto target = Make(d, width, 2, rt);
    Transfer copy(d, reader.Get(), key.generation);
    const Stereo pair{{eyes[0].Get(), copySource}, {eyes[1].Get(), copySource}, {target.Get(), rt}};
    CHECK(copy.CopyStaged(stale.generation, pair) == Result::StaleGeneration);
    OK(reader->Wait(gate.Get(), 2));
    CHECK(copy.CopyStaged(key.generation, pair) == Result::Queued);
    CHECK(copy.Poll() == Result::Pending && !lease.Retire(mode == "stale" ? stale : key, true));
    CHECK(lease.image && lease.written && !lease.retired);
    OK(gate->Signal(2));
    Commands(d).Run(reader.Get());
    CHECK(copy.Poll() == Result::Complete);
    OK(reader->Wait(gate.Get(), 3));
    CHECK(flight.Start({target.Get(), target.Get()}, reader.Get()));
    CHECK(lease.Observe() == 0 && !lease.Retire(key, true) && !lease.retired);
    OK(gate->Signal(3));
    Commands(d).Run(reader.Get());
    CHECK(lease.Observe() == 1 && pixels[0] == width * height && pixels[1] == width * height);
    OK(buffer->Map(0, nullptr, &mapped));
    std::vector<BYTE> raster(expected.size());
    const UINT pitch = destination.PlacedFootprint.Footprint.RowPitch;
    for (UINT y = 0; y < height; ++y)
        std::memcpy(&raster[y * packed], static_cast<const BYTE*>(mapped) + y * pitch, packed);
    const D3D12_RANGE noWrites{};
    buffer->Unmap(0, &noWrites);
    CHECK(raster == expected);
    if (mode == "late") {
        // A completed readback is not permission to retire another owner's
        // lease. Exercise all four identity fields after the GPU is idle.
        auto otherValue = key;
        ++otherValue.completion;
        for (const auto& request : {stale, foreign, previous, otherValue}) {
            CHECK(!lease.Retire(request, true));
            CHECK(lease.invalid && !lease.retired && lease.image && lease.written);
            CHECK(lease.written->GetCompletedValue() == value);
        }
    }
    const bool publish = lease.Retire(key, mode != "unconfirmed");
    if (mode == "unconfirmed") {
        CHECK(!publish && !lease.retired && lease.image && lease.written);
        CHECK(!lease.Retire(key, true)); // reconcile without restoring publication
    }
    CHECK(lease.retired && !lease.image && !lease.written && !lease.Retire(key, true));
    CHECK(publish == (mode == "success"));
    if (!publish) {
        if (mode == "late") {
            std::puts("Late retirement mismatches refused and reconciled");
            return;
        }
        std::printf("PASS refused %s and drained\n", mode.c_str());
        return;
    }
    std::ofstream bytes("warp.bgra", std::ios::binary);
    bytes.write(reinterpret_cast<const char*>(raster.data()), raster.size());
    bytes.close();
    CHECK(bytes.good());
    char luid[17]{};
    std::snprintf(luid, sizeof(luid), "%016llx", key.luid);
    std::ofstream meta("warp.json"), retirement("retirement.json");
    meta << R"({"luid":")" << luid << R"(","frameId":)" << key.frameId
         << R"(,"ticks":80,"sourcePitch":)" << pitch << R"(,"pitch":)" << packed << "}";
    retirement << R"({"generation":)" << key.generation << R"(,"writer":)" << ready->GetCompletedValue()
               << R"(,"split":)" << split.fence->GetCompletedValue() << R"(,"readback":)" << privateDone
               << R"(,"uploadPitch":)" << input.PlacedFootprint.Footprint.RowPitch
               << R"(,"slicePitch":[)" << flight.pitch[0] << "," << flight.pitch[1]
               << R"(],"transferComplete":true,"retired":true})";
    meta.close();
    retirement.close();
    CHECK(meta.good() && retirement.good());
    std::puts("PASS V5 shared WARP stereo 1048576/1048576 retired");
}
}

int main(int argc, char** argv) {
    CHECK(argc == 2);
    fixture::Run(argv[1]);
}
