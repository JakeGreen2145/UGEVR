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
LUID adapter{};
}

extern "C" UNITY_INTERFACE_EXPORT int V5Open(const wchar_t* path, UINT* w, UINT* h) {
    Call call;
    if (!call.entered || !w || !h || !Valid() || state != State::Empty ||
        runtime.status.ready || runtime.status.stopped || GetModuleHandleW(L"openxr_loader.dll") ||
        GetModuleHandleW(L"openvr_api.dll")) return 0;
    if (!runtime.Load(path) || !Valid()) { state = State::Failed; return 0; }
    *w = runtime.status.width;
    *h = runtime.status.height;
    return 1;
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
        !runtime.status.ready || !a || !b || !revision) return 0;
    constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
    if (!probe::Accepts(epoch, {a, b}, format)) return 0;
    const auto desc = a->GetDesc();
    ComPtr<ID3D12Device> device;
    if (desc.Width != runtime.status.width || desc.Height != runtime.status.height ||
        FAILED(a->GetDevice(IID_PPV_ARGS(&device)))) return 0;
    adapter = device->GetAdapterLuid();
    return V5Bind(runtime.instance, runtime.system, &runtime.api, a, b, revision, format);
}
