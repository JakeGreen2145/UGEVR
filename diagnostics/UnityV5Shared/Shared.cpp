// One process, one WARP device, two DIRECT queues. No caller-supplied handles.
#include "../../tests/native/D3D12Warp.h"
#include "../UnityV5Copy/Copy.h"
#include <cstring>
#include <fstream>
#include <memory>
#include <string>
#include <utility>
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

auto expected = Pattern();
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

// All handles are unnamed, owned by the fixture and never inherited.
struct SharedHandle {
    HANDLE value = nullptr;

    SharedHandle(ID3D12Device* device, ID3D12DeviceChild* object) {
        OK(device->CreateSharedHandle(object, nullptr, GENERIC_ALL, nullptr, &value));
    }
    explicit SharedHandle(HANDLE source) {
        const auto process = GetCurrentProcess();
        CHECK(DuplicateHandle(process, source, process, &value, 0, FALSE, DUPLICATE_SAME_ACCESS));
        CHECK(value != source);
    }
    SharedHandle(const SharedHandle&) = delete;
    SharedHandle& operator=(const SharedHandle&) = delete;
    ~SharedHandle() { CHECK(CloseHandle(value)); }
};

struct Key {
    UINT64 generation, frameId, luid, completion;

    bool operator==(const Key& k) const {
        return generation == k.generation && frameId == k.frameId &&
               luid == k.luid && completion == k.completion;
    }
};

// The owner binds both objects to one immutable record. Receiving a raw
// texture handle alone would not grant permission to read or release it.
struct Lease {
private:
    const Key key;
    Resource image;
    Fence written, splitDone;
    Resource packedBuffer;
    bool packedChecked = false;
public:
    ID3D12Resource* Image() const { return image.Get(); }
    ID3D12Fence* Writer() const { return written.Get(); }

    bool consumed = false, invalid = false, retired = false;
    int readback = 0;
    Readback original{};
    UINT64 completed = 0;
    UINT matched[2]{}, packedMatches[2]{};

    D3D12_TEXTURE_COPY_LOCATION StartPacked(ID3D12Device* device, const Fence& completion) {
        CHECK(consumed && !retired && !packedBuffer && completion->GetCompletedValue() == 0);
        packedBuffer = Make(device, padded * height, 1, copyDest, D3D12_HEAP_TYPE_READBACK);
        splitDone = completion;
        return Footprint(packedBuffer.Get(), padded);
    }

    std::vector<BYTE> CheckPacked() {
        CHECK(!retired && !packedChecked && splitDone && splitDone->GetCompletedValue() == 1);
        std::vector<BYTE> raster(expected.size());
        void* mapped = nullptr;
        OK(packedBuffer->Map(0, nullptr, &mapped));
        for (UINT y = 0; y < height; ++y)
            std::memcpy(&raster[y * packed], static_cast<const BYTE*>(mapped) + y * padded, packed);
        const D3D12_RANGE noWrites{};
        packedBuffer->Unmap(0, &noWrites);
        for (UINT y = 0; y < height; ++y)
            for (UINT x = 0; x < 2 * width; ++x) {
                const UINT offset = y * packed + x * 4;
                if (!std::memcmp(&raster[offset], &expected[offset], 4)) ++packedMatches[x / width];
            }
        packedChecked = true;
        if (raster != expected) invalid = true;
        return raster;
    }

private:
    friend struct Offer;
    Lease(Key owner, Resource imported, Fence writer)
        : key(owner), image(std::move(imported)), written(std::move(writer)) {}
public:
    Lease(const Lease&) = delete;
    Lease& operator=(const Lease&) = delete;

    void StartReadback(ID3D12Resource* target, ID3D12CommandQueue* reader) {
        CHECK(consumed && !retired && !original.started);
        CHECK(original.Start({target, target}, reader));
    }

    bool WriterCurrent() {
        const auto observed = written->GetCompletedValue();
        // Before acquisition a smaller value means wait. After acquisition
        // even a single unexpected sample permanently disqualifies the image.
        if (observed > key.completion || (consumed && observed != key.completion)) invalid = true;
        return observed == key.completion;
    }
    bool Acquire(ID3D12Device* device, Key requested) {
        if (consumed || invalid || !(key == requested) || !key.generation || !key.frameId || !key.luid ||
            key.luid != Adapter(device) || !key.completion || key.completion == UINT64_MAX ||
            FAILED(device->GetDeviceRemovedReason()) || !WriterCurrent()) return false;
        const auto d = image->GetDesc();
        if (d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.Width != 2 * width ||
            d.Height != height || d.Format != format || d.DepthOrArraySize != 1 || d.MipLevels != 1 ||
            d.SampleDesc.Count != 1 || d.SampleDesc.Quality || d.Flags != D3D12_RESOURCE_FLAG_NONE) return false;
        consumed = true;
        return true;
    }
    int Observe() {
        CHECK(consumed && !retired && !readback && original.started);
        WriterCurrent(); // Keep polling the original readback even on invalidation.
        // Readback.inl reports to shared scratch counters. Never inherit
        // another flight's pixels or use its completion to release this lease.
        pixels[0] = pixels[1] = 0;
        readback = original.Check();
        completed = privateDone;
        matched[0] = pixels[0];
        matched[1] = pixels[1];
        if (readback < 0 || completed > 1) invalid = true;
        return readback;
    }
    bool Retire(Key current, bool acknowledged) {
        if (!consumed || retired) return false;
        // GPU completion cannot authenticate the owner's acknowledgement.
        // Only a later exact match may release these references for cleanup.
        if (!(key == current)) { invalid = true; return false; }
        // A pixel mismatch (-3) follows a completed Map and comparison.
        // It permits cleanup only. Unknown completion never releases.
        if (!WriterCurrent() || (readback != 1 && readback != -3) || completed != 1) return false;
        if (!packedChecked) return false;
        if (splitDone->GetCompletedValue() != 1 || original.fence->GetCompletedValue() != completed) {
            invalid = true;
            return false;
        }
        if (!acknowledged) { invalid = true; return false; }
        image.Reset();
        written.Reset();
        retired = true;
        return !invalid;
    }
};

// A single-threaded owner creates one offer per presentation. Compare live
// duplicates of that exact export, not COM pointer addresses after reopening.
struct Offer {
    const Key key;
    const SharedHandle texture, fence;
    bool taken = false;

private:
    friend class Slot;
    Offer(ID3D12Device* d, ID3D12Resource* surface, ID3D12Fence* ready, Key owner)
        : key(owner), texture(d, surface), fence(d, ready) {}

    std::unique_ptr<Lease> Take(ID3D12Device* d, Key requested,
                                const SharedHandle& image, const SharedHandle& written) {
        if (taken || !(key == requested) || !CompareObjectHandles(texture.value, image.value) ||
            !CompareObjectHandles(fence.value, written.value)) return {};
        Resource imported;
        Fence writer;
        OK(d->OpenSharedHandle(image.value, IID_PPV_ARGS(&imported)));
        OK(d->OpenSharedHandle(written.value, IID_PPV_ARGS(&writer)));
        taken = true;
        return std::unique_ptr<Lease>(new Lease(key, std::move(imported), std::move(writer)));
    }
};

// One serialized owner per allocation. A fresh handle export must not reset
// custody, even when the reader has dropped its own reference to the lease.
class Slot {
    ID3D12Device* const d;
    const Resource surface;
    Fence ready;
    Key last{};
    std::shared_ptr<Lease> current;
    bool discontinuity = false;

    std::unique_ptr<Lease> Import(Key key, bool substitutions = false) {
        Offer owner(d, surface.Get(), ready.Get(), key);
        SharedHandle image(owner.texture.value), written(owner.fence.value);
        if (substitutions) {
            // Same dimensions, LUID and ticket. Only the unrelated fence is ready.
            auto other = Make(d, 2 * width, 1, common, D3D12_HEAP_TYPE_DEFAULT, true);
            Fence completed;
            OK(d->CreateFence(key.completion, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&completed)));
            Offer decoy(d, other.Get(), completed.Get(), key);
            SharedHandle wrongImage(decoy.texture.value), wrongFence(decoy.fence.value);
            CHECK(completed->GetCompletedValue() == key.completion && ready->GetCompletedValue() < key.completion);
            CHECK(!owner.Take(d, key, image, wrongFence));
            CHECK(!owner.Take(d, key, wrongImage, written));
            CHECK(!owner.Take(d, key, wrongImage, wrongFence));
            CHECK(!owner.Take(d, key, written, image));
            auto stale = key;
            --stale.frameId;
            CHECK(!owner.Take(d, stale, image, written) && !owner.taken);
        }
        auto lease = owner.Take(d, key, image, written);
        CHECK(lease && owner.taken);
        SharedHandle again(owner.texture.value), replay(owner.fence.value);
        CHECK(!owner.Take(d, key, again, replay));
        return lease; // All local handle copies close. Only imported COM references survive.
    }

public:
    explicit Slot(ID3D12Device* device)
        : d(device), surface(Make(d, 2 * width, 1, common, D3D12_HEAP_TYPE_DEFAULT, true)) {
        OK(d->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&ready)));
    }
    Slot(const Slot&) = delete;
    Slot& operator=(const Slot&) = delete;

    ID3D12Resource* Surface() const { return surface.Get(); }
    ID3D12Fence* Ready() const { return ready.Get(); }

    std::shared_ptr<Lease> Begin(Key key, bool substitutions = false) {
        if (discontinuity || (current && (!current->retired || current->invalid))) return {};
        if (ready->GetCompletedValue() != last.completion) {
            discontinuity = true;
            return {};
        }
        if (!key.generation || (current && key.generation != last.generation) ||
            key.luid != Adapter(d) || key.frameId <= last.frameId ||
            key.completion <= last.completion || key.completion == UINT64_MAX) return {};
        current = Import(key, substitutions);
        last = key;
        return current;
    }

    // Negative controls only. Neither malformed import is returned to a reader.
    void CheckMetadata(Key key, Key foreign) {
        CHECK(current && key == last && foreign.luid != last.luid);
        // Even matching metadata must agree with the actual importing device.
        auto wrongAdapter = Import(foreign);
        CHECK(!wrongAdapter->Acquire(d, foreign));
        auto old = key;
        --old.completion;
        auto reused = Import(old);
        CHECK(!reused->Acquire(d, old) && reused->invalid);
    }
};

Key Next(Key key) {
    ++key.frameId;
    ++key.completion;
    return key;
}

void Capture(ID3D12Device* d, ID3D12CommandQueue* writer, ID3D12CommandQueue* reader,
             Slot& slot, const Key& key, const std::string& mode,
             std::vector<BYTE>& retained) {
    Fence gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    auto imported = slot.Begin(key, mode == "writer-binding");
    CHECK(imported && !slot.Begin(key) && !slot.Begin(Next(key)));
    auto* surface = slot.Surface();
    auto* ready = slot.Ready();
    auto& lease = *imported;
    const bool staleLeft = mode == "stale-left" && key.completion > value;
    const bool staleRight = mode == "stale-right" && key.completion > value;
    if (key.completion > value) {
        // The old completion is still visible before the second upload.
        CHECK(lease.Writer()->GetCompletedValue() == value && !lease.Acquire(d, key) && !lease.invalid);
    }
    auto upload = Make(d, packed * height, 1, D3D12_RESOURCE_STATE_GENERIC_READ, D3D12_HEAP_TYPE_UPLOAD);
    void* mapped = nullptr;
    OK(upload->Map(0, nullptr, &mapped));
    std::memcpy(mapped, expected.data(), expected.size());
    upload->Unmap(0, nullptr);
    Commands write(d);
    auto input = Footprint(upload.Get(), packed);
    D3D12_TEXTURE_COPY_LOCATION output{};
    output.pResource = surface;
    Barrier(write, surface, common, copyDest);
    // Signal the new ticket even when only one viewport was refreshed.
    const UINT start = staleLeft ? width : 0;
    const D3D12_BOX update{start, 0, 0, staleRight ? width : 2 * width, height, 1};
    write.list->CopyTextureRegion(&output, start, 0, 0, &input, &update);
    Barrier(write, surface, copyDest, common);
    OK(write.list->Close());
    ID3D12CommandList* work[] = {write.list.Get()};
    OK(writer->Wait(gate.Get(), 1));
    writer->ExecuteCommandLists(1, work);
    OK(writer->Signal(ready, key.completion));
    CHECK(!lease.Acquire(d, key) && !lease.consumed);
    OK(gate->Signal(1));
    Commands(d).Run(writer);
    CHECK(lease.Writer()->GetCompletedValue() == key.completion);
    auto stale = key, foreign = key, previous = key, uncertain = key;
    ++stale.generation;
    foreign.luid ^= 1;
    --previous.frameId;
    uncertain.completion = UINT64_MAX;
    CHECK(!lease.Acquire(d, stale) && !lease.Acquire(d, foreign) && !lease.Acquire(d, previous));
    CHECK(!lease.Acquire(d, uncertain) && !lease.consumed);
    slot.CheckMetadata(key, foreign);
    CHECK(lease.Acquire(d, key) && !lease.Acquire(d, key));

    CHECK(!slot.Begin(key) && !slot.Begin(Next(key)));
    // Read the original packed surface and split the two viewports on the
    // same queue. Finish before handing exclusive COPY_SOURCE eyes to V5.
    Resource eyes[2]{Make(d, width, 1, copyDest), Make(d, width, 1, copyDest)};
    Commands split(d);
    auto destination = lease.StartPacked(d, split.fence);
    D3D12_TEXTURE_COPY_LOCATION source{};
    source.pResource = lease.Image();
    Barrier(split, source.pResource, common, copySource);
    if (mode == "packed-row") {
        // Duplicate the penultimate row only in the packed readback.
        const D3D12_BOX prefix{0, 0, 0, 2 * width, height - 1, 1};
        const D3D12_BOX repeat{0, height - 2, 0, 2 * width, height - 1, 1};
        split.list->CopyTextureRegion(&destination, 0, 0, 0, &source, &prefix);
        split.list->CopyTextureRegion(&destination, 0, height - 1, 0, &source, &repeat);
    } else {
        split.list->CopyTextureRegion(&destination, 0, 0, 0, &source, nullptr);
    }
    for (UINT i = 0; i < 2; ++i) {
        D3D12_TEXTURE_COPY_LOCATION eye{};
        eye.pResource = eyes[i].Get();
        const UINT viewport = mode == "wrong-right" && i == 1 ? 0 : i;
        const D3D12_BOX box{width * viewport, 0, 0, width * (viewport + 1), height, 1};
        split.list->CopyTextureRegion(&eye, 0, 0, 0, &source, &box);
        Barrier(split, eye.pResource, copyDest, copySource);
    }
    Barrier(split, source.pResource, copySource, common);
    split.Run(reader);

    auto target = Make(d, width, 2, rt);
    Transfer copy(d, reader, key.generation);
    const Stereo pair{{eyes[0].Get(), copySource}, {eyes[1].Get(), copySource}, {target.Get(), rt}};
    CHECK(copy.CopyStaged(stale.generation, pair) == Result::StaleGeneration);
    OK(reader->Wait(gate.Get(), 2));
    CHECK(copy.CopyStaged(key.generation, pair) == Result::Queued);
    CHECK(copy.Poll() == Result::Pending && !lease.Retire(mode == "stale" ? stale : key, true));
    CHECK(lease.Image() && lease.Writer() && !lease.retired);
    CHECK(!slot.Begin(Next(key)));
    OK(gate->Signal(2));
    Commands(d).Run(reader);
    CHECK(copy.Poll() == Result::Complete);
    if (mode == "foreign-read") {
        // An earlier copy has the same target, queue, bytes and signal value.
        // Leave it in the shared helper slot while the real readback is blocked.
        CHECK(flight.Start({target.Get(), target.Get()}, reader));
        Commands(d).Run(reader);
        CHECK(flight.fence->GetCompletedValue() == 1);
    }
    OK(reader->Wait(gate.Get(), 3));
    lease.StartReadback(target.Get(), reader);
    CHECK(lease.Observe() == 0 && !lease.Retire(key, true) && !lease.retired);
    if (mode == "reuse") {
        // Lose the reader reference while its actual fence is still pending.
        std::weak_ptr<Lease> pending = imported;
        imported.reset();
        CHECK(!slot.Begin(Next(key)));
        imported = pending.lock();
        CHECK(imported && imported.get() == &lease && !lease.retired);
    }
    CHECK(!slot.Begin(Next(key)));
    if (mode == "foreign-read") {
        CHECK(lease.original.fence.Get() != flight.fence.Get());
        CHECK(flight.Check() == 1 && privateDone == 1);
        CHECK(pixels[0] == width * height && pixels[1] == width * height);
        CHECK(lease.original.fence->GetCompletedValue() == 0);
        CHECK(!lease.Retire(key, true) && lease.Image() && lease.Writer());
        CHECK(lease.Observe() == 0 && lease.completed == 0 && !lease.Retire(key, true));
        CHECK(lease.Image() && lease.Writer() && !lease.retired && !lease.invalid);
    }
    if (mode == "rewind" || mode == "poll-rewind") {
        // Only the private readback is pending. Change no texture contents.
        // A sampled writer advance must survive a return to the original value.
        OK(writer->Signal(ready, key.completion + 1));
        Commands(d).Run(writer);
        CHECK(lease.Writer()->GetCompletedValue() == key.completion + 1);
        if (mode == "rewind") CHECK(!lease.Retire(key, true));
        else CHECK(lease.Observe() == 0);
        CHECK(lease.invalid && lease.Image() && lease.Writer() && !lease.retired);
        OK(writer->Signal(ready, key.completion));
        Commands(d).Run(writer);
        CHECK(lease.Writer()->GetCompletedValue() == key.completion);
    }
    OK(gate->Signal(3));
    Commands(d).Run(reader);
    const bool wrongRight = mode == "wrong-right";
    const bool mixed = staleLeft || staleRight;
    CHECK(lease.Observe() == (wrongRight || mixed ? -3 : 1) && lease.completed == 1);
    CHECK(lease.matched[0] == (staleLeft ? 0u : width * height));
    // The two viewports differ everywhere except the eight equal marker bits.
    CHECK(lease.matched[1] == (wrongRight ? 8u : staleRight ? 0u : width * height));
    if (mode == "foreign-read") {
        // Advancing the other fence must not invalidate the original
        // completion or change the retained pixel counts.
        OK(reader->Signal(flight.fence.Get(), 2));
        Commands(d).Run(reader);
        CHECK(flight.fence->GetCompletedValue() == 2 && lease.original.fence->GetCompletedValue() == 1);
        pixels[0] = pixels[1] = 0;
        CHECK(flight.Check() == 1 && privateDone == 2 && lease.completed == 1);
    }
    CHECK(!lease.Retire(key, true) && !lease.retired && lease.Image() && lease.Writer());
    auto raster = lease.CheckPacked();
    const UINT pitch = destination.PlacedFootprint.Footprint.RowPitch;
    const UINT fresh = width * (mode == "packed-row" ? height - 1 : height);
    CHECK(lease.packedMatches[0] == (staleLeft ? 0u : fresh));
    CHECK(lease.packedMatches[1] == (staleRight ? 0u : fresh));
    CHECK((raster == expected) == (!mixed && mode != "packed-row"));
    if (mode == "split-rewind" || mode == "reader-rewind") {
        // The captured completion alone must not mask a later discontinuity.
        auto* changed = mode == "split-rewind" ? split.fence.Get() : lease.original.fence.Get();
        OK(reader->Signal(changed, 2));
        Commands(d).Run(reader);
        CHECK(changed->GetCompletedValue() == 2 && !lease.Retire(key, true));
        CHECK(lease.invalid && !lease.retired && lease.Image() && lease.Writer());
        OK(reader->Signal(changed, 1));
        Commands(d).Run(reader);
        CHECK(changed->GetCompletedValue() == 1);
    }
    if (mode == "late") {
        // A completed readback is not permission to retire another owner's
        // lease. Exercise all four identity fields after the GPU is idle.
        auto otherValue = key;
        ++otherValue.completion;
        for (const auto& request : {stale, foreign, previous, otherValue}) {
            CHECK(!lease.Retire(request, true));
            CHECK(lease.invalid && !lease.retired && lease.Image() && lease.Writer());
            CHECK(lease.Writer()->GetCompletedValue() == key.completion);
        }
    }
    CHECK(!slot.Begin(Next(key))); // Pixels alone cannot permit overwrite.
    const bool publish = lease.Retire(key, mode != "unconfirmed");
    if (mode == "rewind" || mode == "poll-rewind") {
        CHECK(!publish && lease.invalid && lease.retired && !lease.Image() && !lease.Writer());
        CHECK(!slot.Begin(Next(key)));
        std::printf("Writer advance and rewind refused after drain (%s)\n", mode.c_str());
        return;
    }
    if (mode == "unconfirmed") {
        CHECK(!publish && !lease.retired && lease.Image() && lease.Writer());
        CHECK(!slot.Begin(Next(key)));
        CHECK(!lease.Retire(key, true)); // reconcile without restoring publication
    }
    CHECK(lease.retired && !lease.Image() && !lease.Writer() && !lease.Retire(key, true));
    if (!publish) CHECK(!slot.Begin(Next(key))); // Reconciliation is cleanup only.
    if (mode == "foreign-read") {
        CHECK(publish && !lease.invalid);
        std::puts("Foreign completed readback ignored until original retirement");
        return;
    }
    if (mixed || mode == "packed-row" || mode == "split-rewind") {
        CHECK(!publish && lease.invalid && retained.empty());
        std::printf("Stereo refusal (%s) packed %u/%u slices %u/%u drained\n",
                    mode.c_str(), lease.packedMatches[0], lease.packedMatches[1],
                    lease.matched[0], lease.matched[1]);
        return;
    }
    if (wrongRight || mode == "reader-rewind") {
        CHECK(!publish && lease.invalid);
        std::printf("Original readback refused and reconciled (%s) %u/%u\n",
                    mode.c_str(), lease.matched[0], lease.matched[1]);
        return;
    }
    if (mode == "writer-binding") {
        CHECK(publish && !lease.invalid);
        std::puts("Writer pair substitutions and duplicate import refused, original retired");
        return;
    }
    if (mode == "reuse" || mode == "slot-rewind" || mode == "slot-advance") {
        CHECK(publish && retained.empty());
        retained.swap(raster);
        return;
    }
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
               << R"(,"split":)" << split.fence->GetCompletedValue() << R"(,"readback":)" << lease.completed
               << R"(,"uploadPitch":)" << input.PlacedFootprint.Footprint.RowPitch
               << R"(,"slicePitch":[)" << lease.original.pitch[0] << "," << lease.original.pitch[1]
               << R"(],"transferComplete":true,"retired":true})";
    meta.close();
    retirement.close();
    CHECK(meta.good() && retirement.good());
    std::puts("PASS V5 shared WARP stereo 1048576/1048576 retired");
}

void Run(const std::string& mode) {
    CHECK(mode == "success" || mode == "stale" || mode == "unconfirmed" || mode == "late" || mode == "rewind" ||
          mode == "poll-rewind" || mode == "reuse" || mode == "foreign-read" || mode == "wrong-right" ||
          mode == "reader-rewind" || mode == "writer-binding" ||
          mode == "slot-rewind" || mode == "slot-advance" || mode == "packed-row" ||
          mode == "split-rewind" || mode == "stale-left" || mode == "stale-right");
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> device;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto writer = Queue(d), reader = Queue(d);
    const Key key{1, 1200, Adapter(d), value};
    Slot slot(d);
    auto* ready = slot.Ready();
    std::vector<BYTE> first;
    const bool partial = mode == "stale-left" || mode == "stale-right";
    Capture(d, writer.Get(), reader.Get(), slot, key, partial ? "reuse" : mode, first);
    const auto next = Next(key);
    if (mode == "slot-rewind" || mode == "slot-advance") {
        CHECK(first == expected && ready->GetCompletedValue() == value);
        const auto changed = mode == "slot-rewind" ? value - 1 : value + 1;
        OK(writer->Signal(ready, changed));
        Commands(d).Run(writer.Get());
        CHECK(ready->GetCompletedValue() == changed && !slot.Begin(next));
        OK(writer->Signal(ready, value));
        Commands(d).Run(writer.Get());
        CHECK(ready->GetCompletedValue() == value && !slot.Begin(next));
        std::printf("Retired slot blocked after writer discontinuity (%s)\n", mode.c_str());
        return;
    }
    if (mode != "reuse" && !partial) { CHECK(first.empty()); return; }

    // The original owner may overwrite only after successful retirement.
    // Keep the old packed result while the same shared allocation changes.
    CHECK(first == expected && ready->GetCompletedValue() == value);
    flight = Readback{};
    privateDone = pixels[0] = pixels[1] = 0;
    for (size_t i = 0; i < expected.size(); i += 4)
        for (size_t c = 0; c < 3; ++c) expected[i + c] ^= 0xff;
    auto wrongGeneration = next, wrongAdapter = next, staleFrame = next, staleTicket = next;
    ++wrongGeneration.generation;
    wrongAdapter.luid ^= 1;
    staleFrame.frameId = key.frameId;
    staleTicket.completion = key.completion;
    for (auto rejected : {key, wrongGeneration, wrongAdapter, staleFrame, staleTicket})
        CHECK(!slot.Begin(rejected));
    std::vector<BYTE> second;
    Capture(d, writer.Get(), reader.Get(), slot, next, mode, second);
    CHECK(ready->GetCompletedValue() == next.completion && first == Pattern());
    if (partial) { CHECK(second.empty()); return; }
    CHECK(second.size() == first.size());
    for (size_t i = 0; i < first.size(); ++i)
        CHECK(second[i] == (i % 4 == 3 ? first[i] : 255 - first[i]));
    std::printf("Shared surface reused after retirement %llu/%llu writer %llu/%llu retained %zu bytes\n",
                key.frameId, next.frameId, key.completion, next.completion, first.size());
}
}

int main(int argc, char** argv) {
    CHECK(argc == 2);
    fixture::Run(argv[1]);
}
