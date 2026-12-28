// Built only into the standalone opt-in Mono DLL. The instance owns the
// loader, while the staged transport owns the session and private queue.
namespace {
struct Graphics {
    using Dispatch = D3D12SessionDispatch;
    static constexpr auto extension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
    static constexpr auto requirements = "xrGetD3D12GraphicsRequirementsKHR";
    static constexpr auto limit = D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION;
};
ugevr::openxr::detail::InstanceCore<Graphics> runtime;
ActionMailbox actions;
PFN_xrGetInstanceProcAddr resolveAction{};
LUID adapter{};
PFN_xrEnumerateViewConfigurationViews enumerateViews{};
State retiring{};
UINT64 lostEpoch;
// Chosen once per loader instance, including across session replacement.
bool resolve4x;
UINT scaleMilli = 1000;
UINT recommendedWidth, recommendedHeight;

bool Dimension(UINT recommendation, UINT maximum, UINT& value) {
    // Do not narrow an untrusted runtime extent until both limits pass.
    const UINT64 rounded = (UINT64(recommendation) * scaleMilli + 500) / 1000;
    if (!rounded || rounded > maximum || rounded > Graphics::limit) return false;
    value = static_cast<UINT>(rounded);
    return true;
}

bool Extent(UINT& w, UINT& h) {
    XrViewConfigurationView views[2]{{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    UINT count{};
    if (!enumerateViews || enumerateViews(runtime.instance, runtime.system,
        XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 2, &count, views) != XR_SUCCESS || count != 2) return false;
    // Unit scale preserves the common instance's original capped sizing.
    // Other scales start from the actual recommendation on every rebind.
    w = h = scaleMilli == 1000 ? Graphics::limit : UINT_MAX;
    UINT maxWidth = Graphics::limit, maxHeight = Graphics::limit;
    for (const auto& view : views) {
        if (!view.recommendedImageRectWidth || !view.recommendedImageRectHeight ||
            view.recommendedImageRectWidth > view.maxImageRectWidth ||
            view.recommendedImageRectHeight > view.maxImageRectHeight ||
            !view.recommendedSwapchainSampleCount ||
            view.recommendedSwapchainSampleCount > view.maxSwapchainSampleCount) return false;
        w = (std::min)(w, view.recommendedImageRectWidth);
        h = (std::min)(h, view.recommendedImageRectHeight);
        maxWidth = (std::min)(maxWidth, view.maxImageRectWidth);
        maxHeight = (std::min)(maxHeight, view.maxImageRectHeight);
    }
    recommendedWidth = w;
    recommendedHeight = h;
    return Dimension(recommendedWidth, maxWidth, w) && Dimension(recommendedHeight, maxHeight, h);
}
}

// Claim input after Boot on the issuer, before the first session is created.
// A rebind attaches fresh actions. A missing or stale pair always means release.
extern "C" UNITY_INTERFACE_EXPORT int V5EnableActions() {
    Call call;
    if (!call.entered || stopping || state != State::Empty || runtime.status.ready || route) return 0;
    actions.enabled = true;
    return 1;
}

extern "C" UNITY_INTERFACE_EXPORT int V5ReadActions(const Identity* expected, ActionPair* pair) {
    Call call;
    if (!call.entered || !pair || !Valid() || !Same(expected) ||
        (state != State::Scheduled && state != State::Submitted)) return 0;
    return actions.Snapshot(current.frame, *pair);
}

static int OpenMono(const wchar_t* path, UINT* w, UINT* h, bool multisample, UINT scale = 1000) {
    Call call;
    if (!call.entered || !w || !h || scale < 250 || scale > 2000 || !Valid() || state != State::Empty ||
        runtime.status.ready || runtime.status.stopped || GetModuleHandleW(L"openxr_loader.dll") ||
        GetModuleHandleW(L"openvr_api.dll")) return 0;
    if (!runtime.Load(path) || !Valid()) { state = State::Failed; return 0; }
    auto get = detail::Function<PFN_xrGetInstanceProcAddr>(GetProcAddress(runtime.loader, "xrGetInstanceProcAddr"));
    PFN_xrVoidFunction raw{};
    if (!get || get(runtime.instance, "xrEnumerateViewConfigurationViews", &raw) != XR_SUCCESS || !raw) {
        state = State::Failed;
        return 0;
    }
    resolveAction = get;
    enumerateViews = detail::Function<PFN_xrEnumerateViewConfigurationViews>(raw);
    resolve4x = multisample;
    scaleMilli = scale;
    *w = recommendedWidth = runtime.status.width;
    *h = recommendedHeight = runtime.status.height;
    // The common instance reports the recommended extent but not both
    // view maxima. Preserve its original single query for the default.
    if (scale != 1000 && !Extent(*w, *h)) { state = State::Failed; return 0; }
    runtime.status.width = *w;
    runtime.status.height = *h;
    return 1;
}

extern "C" UNITY_INTERFACE_EXPORT int V5Open(const wchar_t* path, UINT* w, UINT* h) {
    return OpenMono(path, w, h, false);
}

extern "C" UNITY_INTERFACE_EXPORT int V5Open4x(const wchar_t* path, UINT* w, UINT* h) {
    return OpenMono(path, w, h, true);
}

extern "C" UNITY_INTERFACE_EXPORT int V5OpenScaled(const wchar_t* path, UINT scale, int msaa, UINT* w, UINT* h) {
    if (msaa != 0 && msaa != 1) return 0;
    return OpenMono(path, w, h, msaa != 0, scale);
}

extern "C" UNITY_INTERFACE_EXPORT int V5BoundExtent(UINT64 revision, UINT* rw, UINT* rh, UINT* w, UINT* h) {
    Call call;
    if (!call.entered || state != State::Idle || !Valid() || !runtime.status.ready ||
        !revision || current.revision != revision || !rw || !rh || !w || !h) return 0;
    *rw = recommendedWidth;
    *rh = recommendedHeight;
    *w = width;
    *h = height;
    return 1;
}

static bool AcceptsMono(ID3D12Resource* a, ID3D12Resource* b, DXGI_FORMAT format) {
    return resolve4x ? v5copy::AcceptsUnity4x(epoch, {a, b}, format) : probe::Accepts(epoch, {a, b}, format);
}

// Explicit graceful exit for an external host after its last retired pair.
// Never expose the session handle or accept a caller-supplied dispatch.
extern "C" UNITY_INTERFACE_EXPORT int V5ExitAfter(const Identity* id) {
    Call call;
    if (!call.entered || !route || !Valid() || !Same(id) || !id->frame.number ||
        (state != State::Idle && state != State::Exiting)) return -1;
    if (state == State::Idle) {
        auto get = detail::Function<PFN_xrGetInstanceProcAddr>(GetProcAddress(runtime.loader, "xrGetInstanceProcAddr"));
        PFN_xrVoidFunction raw{};
        if (!get || get(runtime.instance, "xrRequestExitSession", &raw) != XR_SUCCESS ||
            !route->RequestExit(detail::Function<PFN_xrRequestExitSession>(raw))) return Fail();
        state = State::Exiting;
        return 0;
    }
    for (int i = 0; i < 16; ++i) {
        const bool consumed = route->Poll();
        const auto& status = route->Status();
        if (status.stopped || status.failure || !Valid()) return Fail();
        if (status.state == XR_SESSION_STATE_STOPPING && !status.generation && !status.draining) return 1;
        if (!consumed) break;
    }
    return 0;
}

// Issuer only. 1 = keep, 0 = drain/wait, 2 = detached, allocate a new pair.
// The dedicated instance remains owned across a session replacement. All
// counters, including the GL event serial, remain process-monotonic.
extern "C" UNITY_INTERFACE_EXPORT int V5Refresh(UINT64 revision, int replace, int query, UINT* w, UINT* h,
                                                UnityRenderingEvent* event, int* eventId) {
    Call call;
    if (!call.entered || stopping || !runtime.status.ready || !w || !h || !event || !eventId || !revision ||
        revision != current.revision || state == State::Empty || state == State::Failed) return -1;
    *event = nullptr;
    *eventId = 0;
    if (state == State::Exiting) return !replace && Valid() ? 0 : Fail();
    if (state != State::Recovering) {
        ComPtr<ID3D12Device> owner;
        if (!left || FAILED(left->GetDevice(IID_PPV_ARGS(&owner))) ||
            FAILED(owner->GetDeviceRemovedReason()) || !Valid()) lostEpoch = epoch;
        if (!lostEpoch && !replace) {
            if (!query || state != State::Idle) return 1;
            if (!Extent(*w, *h)) return Fail();
            if (*w == width && *h == height) return 1;
        }
        retiring = state;
        state = State::Recovering;
    }
    if (retiring == State::Scheduled || retiring == State::Predicted) {
        // Zero is never a valid revision. Finish cancels instead of submitting
        // and still polls the original token, even across a new device epoch.
        auto progress = route->Finish(0);
        if (!progress.finished) return 0;
        const auto& report = progress.finished->protocol;
        const auto expected = retiring == State::Scheduled ? v5copy::Result::Canceled : v5copy::Result::Unknown;
        if (report.outcome != Outcome::Skipped || report.teardownRequired ||
            report.end != XR_SUCCESS || progress.producer != expected) return Fail();
        retiring = State::Idle;
    }
    if (retiring == State::Submitted) {
        const auto result = route->Fence();
        if (result == Transfer::Pending) return 0;
        if (result != Transfer::Complete) return Fail();
        retiring = State::Idle;
    }
    const int result = DrainRoute();
    if (result < 0) return Fail();
    if (!result) return 0;
    const int pending = handoff.load();
    if (pending == -2) return Fail();
    if (pending) return 0;
    const auto next = V5Generation();
    if (!next || next == lostEpoch) return 0;
    if (next != renderEpoch) {
        if (serial >= INT_MAX - 1) return Fail();
        requestedEpoch = next;
        handoff = ++serial;
        *event = ConfirmRenderer;
        *eventId = serial;
        return 0;
    }
    if (!Extent(*w, *h)) return Fail();
    runtime.status.width = *w;
    runtime.status.height = *h;
    epoch = next;
    lostEpoch = 0;
    left.Reset();
    right.Reset();
    adapter = {};
    state = State::Empty;
    return 2;
}

// Read-only adapter identity for host diagnostics. No queue or device escapes.
extern "C" UNITY_INTERFACE_EXPORT int V5BoundAdapter(LUID* value) {
    if (!value || GetCurrentThreadId() != issuer || !runtime.status.ready || !Valid() ||
        (!adapter.HighPart && !adapter.LowPart)) return 0;
    *value = adapter;
    return 1;
}

extern "C" UNITY_INTERFACE_EXPORT int V5Connect(ID3D12Resource* a, ID3D12Resource* b, UINT64 revision) {
    if (GetCurrentThreadId() != issuer || busy || !Valid() || state != State::Empty ||
        !runtime.status.ready || !a || !b || !revision || revision <= current.revision) return 0;
    constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
    if (!AcceptsMono(a, b, format)) return 0;
    const auto desc = a->GetDesc();
    ComPtr<ID3D12Device> device;
    if (desc.Width != runtime.status.width || desc.Height != runtime.status.height ||
        FAILED(a->GetDevice(IID_PPV_ARGS(&device)))) return 0;
    adapter = device->GetAdapterLuid();
    return V5Bind(runtime.instance, runtime.system, &runtime.api, a, b, revision, format);
}
