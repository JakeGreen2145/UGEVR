// Included only by the opt-in Mono bridge. Unity's integer event is global:
// the host must guarantee exclusive registration. A ticket selects an operation,
// never an address. All admission and consumption use the frame state mutex.
#ifdef UGEVR_IL2CPP_OPENVR_FIXTURE
#error Legacy Unity rendering events are Mono only
#endif

namespace {
struct LegacyTicket {
    int token, eventId;
    uint64_t generation, frame, revision;
};

struct LegacyEvents {
    // Exactly one issuer and one Unity device callback thread. Unity owns
    // the device reference from initialization through reset or shutdown.
    ID3D11Device* device{};
    DWORD renderer{}, issuer{};
    bool resetting{}, dispatching{}, closing{}, quarantined{};
    int session{}, lastSession{}, lastToken{0x40000000};
    static constexpr unsigned capacity = 16;
    LegacyTicket queue[capacity]{};
    unsigned head{}, count{};

    bool Owned(int id) const {
        return id > 0 && id == session && issuer == GetCurrentThreadId();
    }
    void Revoke() {
        session = 0;
        issuer = 0;
        head = count = 0;
        closing = false;
        requestedValid = poseReady = false;
        handoff = {};
        poseCompletion.notify_all();
    }
    bool Matches(ID3D11Texture2D* texture) const {
        if (!texture) return true;
        ID3D11Device* owner = nullptr;
        texture->GetDevice(&owner);
        const bool same = owner && owner == device;
        if (owner) owner->Release();
        return same;
    }
    bool HasResources() const {
        return textures[0] || textures[1] || hudOverlayTexture || !retired.empty();
    }
    bool CanDrain() const {
        if (!device || dispatching || renderer != GetCurrentThreadId() ||
            !Matches(textures[0]) || !Matches(textures[1]) || !Matches(hudOverlayTexture)) return false;
        for (auto* texture : retired) if (!Matches(texture)) return false;
        return true;
    }
} legacyEvents;
}

// No callback pointer route exists in this build.
EXPORT void* GetRenderEventFunc() { return nullptr; }

// MSVC decorates stdcall exports on Win32. Unity resolves the plain names.
#ifdef _M_IX86
#pragma comment(linker, "/export:UnitySetGraphicsDevice=_UnitySetGraphicsDevice@12")
#pragma comment(linker, "/export:UnityRenderEvent=_UnityRenderEvent@4")
#define LEGACY_UNITY_CALLBACK extern "C" void __stdcall
#else
#define LEGACY_UNITY_CALLBACK EXPORT void __stdcall
#endif

LEGACY_UNITY_CALLBACK UnitySetGraphicsDevice(void* device, int renderer, int eventType) {
    std::unique_lock<std::mutex> lock(stateMutex);
    constexpr int d3d11 = 2, initialize = 0, beforeReset = 2, afterReset = 3;
    auto& s = legacyEvents;
    const bool resume = s.resetting && eventType == afterReset;
    s.resetting = eventType == beforeReset && renderer == d3d11 && s.device;
    s.Revoke();
    if (s.quarantined || g_processTerminating.load()) return;
    if (s.HasResources()) {
        // A cross-thread shutdown cannot race the compositor or use another
        // thread's immediate context. Retain the old COM references and refuse
        // to adopt another device for the remainder of this process.
        if (!s.CanDrain()) {
            s.quarantined = true;
            s.device = nullptr;
            s.renderer = 0;
            return;
        }
        s.dispatching = true;
        RenderEventLocked(3, lock);
        s.dispatching = false;
    }
    s.device = nullptr;
    s.renderer = 0;
    if ((eventType == initialize || resume) && renderer == d3d11 && device && !s.dispatching) {
        s.device = static_cast<ID3D11Device*>(device);
        s.renderer = GetCurrentThreadId();
    }
}

EXPORT int __cdecl UgevrLegacyBegin() {
    std::lock_guard<std::mutex> lock(stateMutex);
    auto& s = legacyEvents;
    // Never adopt an undrained owner's resources, even after a device reset.
    if (!s.device || s.session || s.dispatching || s.quarantined || s.lastSession == INT_MAX ||
        s.HasResources() ||
        g_processTerminating.load() || FAILED(s.device->GetDeviceRemovedReason())) return 0;
    renderThread = s.renderer;
    s.issuer = GetCurrentThreadId();
    s.session = ++s.lastSession;
    return s.session;
}

EXPORT int __cdecl UgevrLegacyStage(int session, int eventId) {
    if ((eventId < 0 || eventId > 3) && eventId != SubmitAndWaitForNextPose) return 0;
    std::lock_guard<std::mutex> lock(stateMutex);
    auto& s = legacyEvents;
    if (!s.Owned(session) || s.closing || s.count == s.capacity || s.lastToken == INT_MAX ||
        g_processTerminating.load() || (eventId != 3 && !requestedValid)) return 0;
    const int token = ++s.lastToken;
    s.queue[(s.head + s.count) % s.capacity] =
        {token, eventId, diag.generation, diag.frame, diag.textureRevision};
    ++s.count;
    return token;
}

EXPORT void __cdecl UgevrLegacyEnd(int session) {
    std::lock_guard<std::mutex> lock(stateMutex);
    if (legacyEvents.Owned(session)) legacyEvents.Revoke();
}

EXPORT void __cdecl UgevrLegacyEndAfterDrain(int session) {
    std::lock_guard<std::mutex> lock(stateMutex);
    auto& s = legacyEvents;
    if (!s.Owned(session) || s.closing) return;
    // OnDestroy cannot poll. Keep only a terminal drain already sent to Unity.
    const unsigned last = (s.head + s.count + s.capacity - 1) % s.capacity;
    if (!s.count || s.queue[last].eventId != 3) {
        s.Revoke();
        return;
    }
    s.head = last;
    s.count = 1;
    s.closing = true;
}

LEGACY_UNITY_CALLBACK UnityRenderEvent(int token) {
    std::unique_lock<std::mutex> lock(stateMutex);
    auto& s = legacyEvents;
    if (!s.session || !s.count || s.dispatching || s.renderer != GetCurrentThreadId() ||
        s.queue[s.head].token != token || g_processTerminating.load()) return;
    const LegacyTicket ticket = s.queue[s.head];
    s.head = (s.head + 1) % s.capacity;
    --s.count;
    if (ticket.generation != diag.generation || ticket.frame != diag.frame ||
        ticket.revision != diag.textureRevision) {
        Reject(BridgeStaleFrame);
    } else if (!s.Matches(textures[0]) || !s.Matches(textures[1]) ||
               !s.Matches(hudOverlayTexture) || FAILED(s.device->GetDeviceRemovedReason())) {
        Reject(BridgeInvalidTextures);
    } else {
        // The bridge drops stateMutex during blocking runtime calls. A second
        // session cannot enter until this callback returns with the lock held.
        s.dispatching = true;
        RenderEventLocked(ticket.eventId, lock);
        s.dispatching = false;
    }
    if (s.closing && !s.count) s.Revoke();
}
#undef LEGACY_UNITY_CALLBACK
