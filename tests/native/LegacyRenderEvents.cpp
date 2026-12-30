#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <stdexcept>
#include <thread>
#include <future>
#include "../../src/NativeFrameContract.h"

using Microsoft::WRL::ComPtr;

static void Check(bool valid, const char* message) {
    if (!valid) throw std::runtime_error(message);
}

template<class T> static T Load(HMODULE module, const char* name) {
    auto proc = GetProcAddress(module, name);
    Check(proc != nullptr, name);
    return reinterpret_cast<T>(proc);
}

static ComPtr<ID3D11Device> Device() {
    ComPtr<ID3D11Device> device;
    Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, nullptr)), "create software device");
    return device;
}

static ComPtr<ID3D11Texture2D> Texture(ID3D11Device* device) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = 16;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    ComPtr<ID3D11Texture2D> texture;
    Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &texture)), "create eye");
    return texture;
}

static void Test(HMODULE dll) {
    auto deviceEvent = Load<void (__stdcall*)(void*, int, int)>(dll, "UnitySetGraphicsDevice");
    auto dispatch = Load<void (__stdcall*)(int)>(dll, "UnityRenderEvent");
    auto begin = Load<int (*)()>(dll, "UgevrLegacyBegin");
    auto stage = Load<int (*)(int, int)>(dll, "UgevrLegacyStage");
    auto end = Load<void (*)(int)>(dll, "UgevrLegacyEnd");
    auto terminal = Load<void (*)(int)>(dll, "UgevrLegacyEndAfterDrain");
    auto configure = Load<void (*)(int,int,int,int,int)>(dll, "TestConfigureRuntime");
    auto calls = Load<uint64_t (*)(int)>(dll, "TestGetRuntimeCalls");
    auto frame = Load<void (*)(uint64_t,uint64_t)>(dll, "SetFrameState");
    auto bind = Load<void (*)(void*,void*)>(dll, "SetEyeTextures");
    auto hud = Load<void (*)(uint64_t,void*)>(dll, "SetHudOverlayTexture");
    auto read = Load<int (*)(NativeFrameDiagnostics*,uint32_t)>(dll, "GetNativeFrameDiagnostics");
    auto fences = Load<uint64_t (*)()>(dll, "TestGetDrainFenceCalls");
    auto diagnostics = [&] {
        NativeFrameDiagnostics d{};
        Check(read(&d, sizeof(d)) != 0, "diagnostics");
        return d;
    };
    Check(!Load<void* (*)()>(dll, "GetRenderEventFunc")(), "no raw callback");
    configure(1, 0, 1, 0, 0);
    auto device = Device(), other = Device();
    auto left = Texture(device.Get()), right = Texture(device.Get()), foreign = Texture(other.Get());
    Check(!begin(), "uninitialized");
    deviceEvent(device.Get(), 1, 0);
    Check(!begin(), "wrong backend");
    deviceEvent(nullptr, 2, 0);
    Check(!begin(), "missing device");
    deviceEvent(device.Get(), 2, 0);
    int first = begin();
    Check(first > 0 && !begin(), "exclusive issuer");
    int stale = stage(first, 3);
    Check(stale > 0, "queued before reset");
    for (int i = 1; i < 16; ++i) Check(stage(first, 3) > 0, "bounded queue");
    Check(!stage(first, 3), "full queue refuses admission");
    deviceEvent(nullptr, 2, 2);
    Check(!begin() && !stage(first, 3), "reset revoked");
    deviceEvent(device.Get(), 2, 3);
    int second = begin();
    Check(second > first, "new owner after reset");
    int cancelled = stage(second, 3);
    end(second);
    int session = begin();
    Check(session > second && !stage(second, 3), "end revoked");
    end(second);
    dispatch(stale);
    dispatch(cancelled);
    Check(!diagnostics().textureRevision, "old drains ignored");
    int stolen = -1;
    std::thread([&] { stolen = stage(session, 3); end(session); }).join();
    Check(!stolen, "foreign issuer");
    frame(1, 1);
    Check(!stage(session, -1) && !stage(session, 4) && !stage(session, 5) &&
          !stage(session, 7), "operation whitelist");
    bind(left.Get(), foreign.Get());
    dispatch(stage(session, 0));
    Check(diagnostics().status == BridgeInvalidTextures && !calls(0), "wrong eye device");
    bind(left.Get(), right.Get());
    // A live COM interface that is neither a texture nor a view must clear
    // the previous pair. Never invoke the texture vtable on the device.
    bind(left.Get(), device.Get());
    dispatch(stage(session, 0));
    Check(diagnostics().status == BridgeInvalidTextures && !calls(0), "non-texture interface refused");
    ComPtr<ID3D11ShaderResourceView> view;
    Check(SUCCEEDED(device->CreateShaderResourceView(left.Get(), nullptr, &view)), "create legacy eye view");
    bind(view.Get(), right.Get());
    auto viewRevision = diagnostics().textureRevision;
    bind(left.Get(), right.Get());
    Check(diagnostics().textureRevision == viewRevision, "view and underlying texture share a revision");
    view.Reset();
    int outdated = stage(session, 0);
    frame(1, 2);
    dispatch(outdated);
    Check(diagnostics().status == BridgeStaleFrame && !calls(0), "stale frame");
    int pose = stage(session, 0);
    int submit = stage(session, 1);
    Check(pose > cancelled && submit > pose, "positive unique tickets");
    auto rejected = diagnostics().rejectedEvents;
    dispatch(0);
    dispatch(1);
    dispatch(-1);
    dispatch(submit);
    std::thread([&] { dispatch(pose); }).join();
    Check(!calls(0) && !calls(1) && diagnostics().rejectedEvents == rejected,
          "unrelated, out of order and wrong-thread events ignored");
    dispatch(pose);
    dispatch(pose);
    Check(calls(0) == 1 && diagnostics().rejectedEvents == rejected, "pose consumed once");
    hud(1, foreign.Get());
    dispatch(submit);
    Check(!calls(1) && diagnostics().status == BridgeInvalidTextures, "foreign HUD before submit");
    hud(0, nullptr);
    dispatch(submit);
    Check(!calls(1), "rejected ticket consumed");
    frame(1, 3);
    dispatch(stage(session, 0));
    submit = stage(session, 1);
    dispatch(submit);
    dispatch(submit);
    Check(calls(1) == 2 && diagnostics().submittedPairs == 1, "one stereo pair");
    dispatch(stage(session, 3));
    Check(diagnostics().completedDrainGeneration == 1, "reversible drain");
    frame(2, 1);
    bind(left.Get(), right.Get());
    pose = stage(session, 0);
    int drain = stage(session, 3);
    Check(pose > 0 && drain > pose, "same session after drain");
    terminal(session);
    Check(!stage(session, 3) && !begin(), "terminal admission closed");
    dispatch(pose);
    Check(calls(0) == 2, "terminal discarded pending pose");
    dispatch(drain);
    Check(diagnostics().completedDrainGeneration == 2, "terminal drain");
    int next = begin();
    Check(next > session, "terminal self-revocation");
    auto revision = diagnostics().textureRevision;
    dispatch(drain);
    auto revoked = stage(next, 3);
    deviceEvent(nullptr, 2, 1);
    dispatch(revoked);
    deviceEvent(device.Get(), 2, 3);
    Check(!begin() && !stage(next, 3) && diagnostics().textureRevision == revision,
          "shutdown and replay");

    // Reset/close while idle must drain on Unity's registered device thread.
    deviceEvent(device.Get(), 2, 0);
    int bound = begin();
    frame(3, 1);
    bind(left.Get(), right.Get());
    int pending = stage(bound, 0);
    auto priorFences = fences();
    deviceEvent(nullptr, 2, 2);
    Check(bound && pending && !stage(bound, 3) && fences() == priorFences + 1 &&
          diagnostics().completedDrainGeneration == 3, "reset drains bound eyes");
    deviceEvent(other.Get(), 2, 3);
    int replacement = begin();
    Check(replacement > bound, "old resources gone");
    dispatch(pending);
    Check(calls(0) == 2, "old ticket cannot run on replacement device");
    auto otherRight = Texture(other.Get());
    frame(4, 1);
    bind(foreign.Get(), otherRight.Get());
    deviceEvent(nullptr, 2, 1);
    Check(!begin() && fences() == priorFences + 2 &&
          diagnostics().completedDrainGeneration == 4, "shutdown drains bound eyes");

    deviceEvent(device.Get(), 2, 0);
    int prefetch{}, capture{};
    std::thread([&] {
        const int owner = begin();
        frame(5, 1);
        bind(left.Get(), right.Get());
        pose = stage(owner, 0);
        prefetch = stage(owner, SubmitAndWaitForNextPose);
        capture = stage(owner, 2);
        drain = stage(owner, 3);
    }).join();
    Check(pose && prefetch && capture && drain, "split issuer tickets");
    dispatch(pose);
    dispatch(prefetch);
    dispatch(capture);
    dispatch(drain);
    Check(calls(0) == 4 && calls(1) == 4 && diagnostics().submittedPairs == 2 &&
          diagnostics().completedDrainGeneration == 5, "split threads and prefetch");
    deviceEvent(nullptr, 2, 1);
    priorFences = fences();

    // A separate script thread owns admission. Simulate a foreign shutdown
    // while the render thread is inside WaitGetPoses with stateMutex unlocked.
    auto block = Load<void (*)()>(dll, "TestBlockNextWait");
    auto entered = Load<int (*)(int)>(dll, "TestWaitForBlockedWait");
    auto release = Load<void (*)()>(dll, "TestUnblockWait");
    auto detach = Load<int (*)()>(dll, "UgevrDetachOpenVrRuntime");
    deviceEvent(device.Get(), 2, 0);
    block();
    std::promise<int> ready;
    auto ticket = ready.get_future();
    bool invalidated = false;
    std::thread issuer([&] {
        int owner = begin();
        frame(6, 1);
        bind(left.Get(), right.Get());
        ready.set_value(stage(owner, 0));
        if (entered(3000)) {
            deviceEvent(nullptr, 2, 1);
            invalidated = !stage(owner, 3) && !begin() && detach() == BridgeNotReady;
        }
        release();
    });
    int blocked = ticket.get();
    dispatch(blocked);
    issuer.join();
    deviceEvent(other.Get(), 2, 0);
    Check(blocked && invalidated && calls(0) == 5 && !begin() &&
          detach() == BridgeNotReady && diagnostics().status == BridgeStaleFrame &&
          fences() == priorFences, "in-flight invalidation quarantines resources");
}

int wmain(int argc, wchar_t** argv) {
    try {
        Check(argc == 2, "expected fault DLL path");
        auto dll = LoadLibraryW(argv[1]);
        Check(dll != nullptr, "load fault bridge");
        Test(dll);
        std::puts("Legacy Unity render events passed");
        return 0;
    } catch (const std::exception& error) {
        std::fprintf(stderr, "Legacy Unity render events failed: %s\n", error.what());
        return 1;
    }
}
