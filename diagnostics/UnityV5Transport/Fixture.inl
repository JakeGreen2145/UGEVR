// Included in the scripted dispatch translation unit only.
constexpr UINT width = imageWidth, height = imageHeight;
UINT64 privateDone;
UINT pixels[2];
// The CLR WARP harness selects this dispatch before binding. The default
// player keeps Locate and its ordinary single-square readback.
bool optics;
XrResult XRAPI_CALL LocateOptics(XrSession s, const XrViewLocateInfo* info, XrViewState* state,
                                 uint32_t capacity, uint32_t* count, XrView* out) {
    const auto result = Locate(s, info, state, capacity, count, out);
    if (result != XR_SUCCESS) return result;
    struct Pose { float mm, cant, yaw; };
    constexpr Pose poses[] = {{54,0,0}, {54,7,0}, {72,7,0}, {62,4,12}, {66,10,-10}, {72,0,0}};
    const auto p = poses[tag.number % 6];
    constexpr float radians = .01745329252f;
    for (unsigned i = 0; i < 2; ++i) {
        const float side = i ? 1.f : -1.f;
        const float half = side * p.mm * .0005f;
        const float yaw = p.yaw * radians;
        const float angle = -.5f * (yaw + side * p.cant * radians);
        // OpenXR forward is -Z. Exercise opposite quaternion hemispheres.
        out[i].pose = {{0, side * sinf(angle), 0, side * cosf(angle)},
                       {half * cosf(yaw), .02f, half * sinf(yaw) - .08f}};
        out[i].fov = i ? XrFovf{atanf(-.86f), atanf(1.06f), atanf(.57f), atanf(-.46f)}
                       : XrFovf{atanf(-1.12f), atanf(.88f), atanf(.49f), atanf(-.53f)};
        views[i] = out[i]; // End checks each submitted pose and FOV against this snapshot.
    }
    return XR_SUCCESS;
}

bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    if (optics) {
        // Independent reference pixels for three points at different depths.
        // Rows follow the six scripted poses. Columns are left then right.
        constexpr int centers[6][2][6] = {
            {{54,25,78,42,93,22}, {32,29,59,47,76,27}},
            {{62,25,86,43,102,21}, {22,29,51,47,67,27}},
            {{63,25,87,43,102,21}, {20,29,50,47,67,27}},
            {{44,24,69,42,83,22}, {7,28,40,47,56,27}},
            {{77,25,103,44,122,20}, {31,29,58,47,75,27}},
            {{55,25,79,42,93,22}, {30,29,58,47,75,27}}
        };
        const int* points = centers[tag.number % 6][eye];
        BYTE expected = 0;
        for (int j = 0; j < 6; j += 2)
            if (abs(int(x) - points[j]) <= 1 && abs(int(y) - points[j+1]) <= 1) expected = 255;
        return pixel[0] == expected && pixel[1] == expected && pixel[2] == expected && pixel[3] == 255;
    }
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

// Only the isolated WARP dispatch installs this script. A visible but
// unfocused session can still submit. WaitFrame decides when to skip.
struct Transition { unsigned after; XrSessionState state; };
constexpr Transition focusEvents[] = {
    {0, XR_SESSION_STATE_SYNCHRONIZED}, {0, XR_SESSION_STATE_VISIBLE}, {0, XR_SESSION_STATE_FOCUSED},
    {1, XR_SESSION_STATE_VISIBLE}, {2, XR_SESSION_STATE_SYNCHRONIZED},
    {4, XR_SESSION_STATE_VISIBLE}, {4, XR_SESSION_STATE_FOCUSED}
};
unsigned transition, suppressed;
UINT64 beforeSuppression;
ComPtr<ID3D12Fence> focusGate;
XrResult XRAPI_CALL FocusPoll(XrInstance i, XrEventDataBuffer* out) {
    if (!events) return Poll(i, out); // original not-ready poll, then READY
    if (transition == _countof(focusEvents) || waits < focusEvents[transition].after)
        return XR_EVENT_UNAVAILABLE;
    if (waits != focusEvents[transition].after) return XR_ERROR_CALL_ORDER_INVALID;
    XrEventDataSessionStateChanged event{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
        session, focusEvents[transition++].state};
    std::memcpy(out, &event, sizeof(event));
    return XR_SUCCESS;
}
XrResult XRAPI_CALL FocusWait(XrSession s, const XrFrameWaitInfo* info, XrFrameState* state) {
    constexpr unsigned expected[] = {3, 4, 5, 5, 7};
    if (transition != expected[waits < 4 ? waits : 4] || focusGate || flight.started)
        return XR_ERROR_CALL_ORDER_INVALID;
    const auto result = Wait(s, info, state);
    if (result == XR_SUCCESS && (waits == 3 || waits == 4)) state->shouldRender = XR_FALSE;
    return result;
}
XrResult XRAPI_CALL FocusEnd(XrSession s, const XrFrameEndInfo* info) {
    if (waits != 3 && waits != 4) return End(s, info);
    const auto snap = Inspect();
    if (phase != 2 || info->layerCount || flight.started || snap.callbacks != 2 ||
        snap.id.frame.number != 2 || tag.number != 2 || waits != suppressed + 3 ||
        !beforeSuppression || snap.submitted != beforeSuppression)
        return XR_ERROR_VALIDATION_FAILURE;
    const auto result = End(s, info);
    if (result == XR_SUCCESS) {
        ++suppressed;
        display += 11111111;
        phase = 0;
    }
    return result;
}
}

int FixtureFocus() {
    using namespace scripted;
    if (owner || !optics || dispatch.poll != Poll) return 0;
    dispatch.poll = FocusPoll;
    dispatch.frames.wait = FocusWait;
    dispatch.frames.end = FocusEnd;
    return 1;
}

int FixtureFocusGate(int block) {
    using namespace scripted;
    if (owner != GetCurrentThreadId() || dispatch.poll != FocusPoll || (waits != 2 && waits != 5)) return 0;
    if (block) {
        if (focusGate || phase != 3 || !image) return 0;
        const auto snap = Inspect();
        if (snap.observed >= snap.submitted || snap.submitted == UINT64_MAX ||
            (waits == 5 && (snap.before != beforeSuppression || snap.observed != beforeSuppression))) return 0;
        ComPtr<ID3D12Device> gpu;
        return SUCCEEDED(image->GetDevice(IID_PPV_ARGS(&gpu))) &&
               SUCCEEDED(gpu->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&focusGate))) &&
               FixtureDelay(focusGate.Get());
    }
    const auto snap = Inspect();
    if (!focusGate || phase != 7 || !flight.started || flight.fence->GetCompletedValue() != 0 ||
        snap.idle || snap.callbacks != tag.number + 1 || snap.submitted <= snap.before ||
        snap.observed < snap.submitted || snap.observed == UINT64_MAX ||
        FAILED(focusGate->Signal(1))) return 0;
    if (waits == 2) beforeSuppression = snap.submitted;
    focusGate.Reset();
    return 1;
}

int FixtureOptics() {
    using namespace scripted;
    if (owner || optics || !GetModuleHandleW(L"WarpHost.dll")) return 0;
    dispatch.frames.locate = LocateOptics;
    optics = true;
    return 1;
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
        snapshot.id.frame.number != tag.number + suppressed + 1 || snapshot.id.frame.displayTime != display ||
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
