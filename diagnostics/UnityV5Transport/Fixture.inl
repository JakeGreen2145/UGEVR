// Included in the scripted dispatch translation unit only.
constexpr UINT width = imageWidth, height = imageHeight;
UINT64 privateDone;
UINT pixels[2];
bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    constexpr unsigned centers[3][2] = {{70, 58}, {62, 50}, {78, 66}};
    const auto center = centers[tag.number % 3][eye];
    const BYTE color = x >= center - 8 && x < center + 8 && y >= 24 && y < 40 ? 255 : 0;
    return pixel[0] == color && pixel[1] == color && pixel[2] == color && pixel[3] == 255;
}
#include "../UnityV5Player/Readback.inl"
}

bool Read(ID3D12CommandQueue* binding, ID3D12Resource* resource) {
    return !flight.started && flight.Start({resource, resource}, binding);
}
}

int FixtureBind(ID3D12Resource* a, ID3D12Resource* b, UINT64 revision) {
    using namespace scripted;
    if (owner || !a || !b || FAILED(a->GetDevice(IID_PPV_ARGS(&device)))) return 0;
    owner = GetCurrentThreadId();
    validated = ready = true;
    const auto result = V5Bind(instance, 9, &dispatch, a, b, revision, format);
    device.Reset(); // Only needed during requirements and swapchain creation.
    return result;
}

void FixtureQueue(unsigned visible, XrStructureType terminal) {
    scripted::visibleEvents = visible;
    scripted::terminalEvent = terminal;
}

unsigned FixtureEventsBeforeWait() {
    return scripted::waits ? UINT_MAX : scripted::events;
}

int FixtureSkip() {
    using namespace scripted;
    if (!skip) { skip = true; return 1; }
    if (phase != 8) return 0;
    skip = false;
    phase = 0;
    display += 11111111;
    return 1;
}

int FixtureDrain() {
    using namespace scripted;
    if (!flight.started) return 1;
    privateDone = flight.fence->GetCompletedValue();
    if (!privateDone || privateDone == UINT64_MAX || FAILED(flight.device->GetDeviceRemovedReason())) return 0;
    flight = {};
    return 1;
}

int FixtureDelay(ID3D12Fence* gate) {
    return scripted::queue && gate && SUCCEEDED(scripted::queue->Wait(gate, 1));
}

int FixtureRead(const ugevr::v5::Identity* managed) {
    using namespace scripted;
    auto snapshot = Inspect();
    if (!managed || owner != GetCurrentThreadId() || !snapshot.id.epoch ||
        !snapshot.idle || !flight.started || phase != 7 || snapshot.id.epoch != V5Generation() ||
        std::memcmp(managed, &snapshot.id, sizeof(*managed)) ||
        snapshot.id.frame.number != tag.number + 1 || snapshot.id.frame.displayTime != display ||
        snapshot.callbacks != tag.number + 1) return -1;
    pixels[0] = pixels[1] = 0;
    const auto status = flight.Check();
    if (status != 1) return status;
    flight = {};
    ++tag.number;
    display += 11111111;
    phase = 0;
    return 1;
}

const char* FixtureReport() {
    using namespace scripted;
    const auto s = Inspect();
    static char text[512];
    sprintf_s(text, "issuer=%lu boot=%lu render=%lu marker=%lu callbacks=%u before=%llu submitted=%llu "
        "completed=%llu private=%llu matched=%u,%u native=%llu,%llu,%lld,%llu,%llu verified=%llu closed=%d",
        s.issuer, s.boot, s.render, s.marker, s.callbacks, s.before, s.submitted, s.observed,
        privateDone, pixels[0], pixels[1], s.id.frame.generation, s.id.frame.number,
        s.id.frame.displayTime, s.id.revision, s.id.epoch, tag.number, int(s.closed && !flight.started && !image));
    return text;
}
