#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <atomic>
#include <cstring>
#include <thread>
#include <stdexcept>
#include <cstdio>
#include <vector>
#include <string>
#include <chrono>
#include "../../src/NativeFrameContract.h"
#pragma comment(lib, "ole32.lib")

static void Check(bool valid,const char* message) { if(!valid) throw std::runtime_error(message); }
template<class T> T Load(HMODULE dll,const char* name) { auto value=GetProcAddress(dll,name); Check(value!=nullptr,name); return reinterpret_cast<T>(value); }
static std::atomic<int> destroyed{0};
class LifetimeMarker final:public IUnknown {
    std::atomic<ULONG> count{1};
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void** value) override { if(id==__uuidof(IUnknown)) { *value=this; AddRef(); return S_OK; } *value=nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++count; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG value=--count; if(!value) { ++destroyed; delete this; } return value; }
};
static ID3D11Texture2D* Texture(ID3D11Device* device,UINT size=16) {
    D3D11_TEXTURE2D_DESC desc{}; desc.Width=desc.Height=size; desc.MipLevels=desc.ArraySize=1;
    desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM; desc.SampleDesc.Count=1; desc.BindFlags=D3D11_BIND_RENDER_TARGET;
    ID3D11Texture2D* result=nullptr; Check(SUCCEEDED(device->CreateTexture2D(&desc,nullptr,&result)),"create WARP texture");
    auto* marker=new LifetimeMarker;
    const GUID id={0x6587dcaa,0x5c9a,0x4e66,{0x95,0xe6,0x82,0x67,0x31,0x94,0xb2,0x88}};
    Check(SUCCEEDED(result->SetPrivateDataInterface(id,marker)),"set lifetime marker"); marker->Release(); return result;
}
static void CheckMasks(HMODULE dll) {
    auto read = Load<ReadHiddenAreaMesh>(dll, "UgevrReadHiddenAreaMesh");
    auto restart = Load<void (*)()>(dll, "TestRestartMasks");
    int count{};
    uint64_t generation{};
    float xy[7]{42,0,0,0,0,0,43};
    Check(read(0,nullptr,0,&count,&generation) && count==3 && generation, "mask size");
    const auto initial = generation;
    Check(!read(0,xy,2,&count,&generation) && count==3 && xy[0]==42, "short mask");
    Check(read(0,xy,3,&count,&generation) && generation==initial && xy[0]==-1 && xy[1]==1 &&
          xy[2]==1 && xy[3]==-1 && xy[4]==-.5f && xy[5]==-.5f && xy[6]==43, "OpenVR inverted V bounds");
    Check(read(1,nullptr,0,&count,&generation) && !count, "empty mask");
    Check(!read(2,xy,3,&count,&generation) && !count && !generation, "invalid mask eye");
    Check(!read(0,xy,-1,&count,&generation) && !read(0,nullptr,3,&count,&generation) &&
          !read(0,xy,3,nullptr,&generation), "invalid mask buffers");
    restart();
    Check(read(0,nullptr,0,&count,&generation) && generation>initial, "mask refresh");
}

static void CheckCaptureEncoder(HMODULE dll) {
    auto write = Load<HRESULT (*)(const wchar_t*, const BYTE*, UINT, UINT, UINT)>(dll, "WriteEyePng");
    BYTE pixels[] = {255,0,0, 0,255,0, 0,0,255, 255,255,255};
    wchar_t dir[MAX_PATH]{}, path[MAX_PATH]{};
    DWORD size = GetTempPathW(MAX_PATH, dir);
    Check(size && size < MAX_PATH && GetTempFileNameW(dir, L"vrp", 0, path), "temporary PNG");
    struct Temp { wchar_t* path; ~Temp() { DeleteFileW(path); } } temp{path};
    Check(write(path, pixels, 11, 2, 2) == E_INVALIDARG, "reject short RGB buffer");
    Check(write(path, pixels, 12, 2, 2) == S_OK, "encode on fresh thread");
    Check(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED) == S_OK, "encoder released its apartment");
    HRESULT result = write(path, pixels, 12, 2, 2);
    HRESULT changed = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    CoUninitialize();
    Check(result == S_OK && changed == RPC_E_CHANGED_MODE, "encode without disturbing existing STA");
    FILE* file = nullptr;
    Check(_wfopen_s(&file, path, L"rb") == 0, "open PNG");
    BYTE signature[8]{};
    size_t read = fread(signature, 1, sizeof(signature), file);
    fclose(file);
    Check(read == 8 && memcmp(signature, "\x89PNG\r\n\x1a\n", 8) == 0, "expected PNG signature");
}

static void CheckBitmap(HMODULE dll, ID3D11Device* device, DXGI_FORMAT format) {
    auto begin = Load<uint64_t (*)(const char*, const char*, uint64_t, uint64_t)>(dll, "BeginDeferredMirrorCapture");
    auto stage = Load<int (*)(ID3D11Device*, ID3D11Texture2D*, uint64_t)>(dll, "TestStageTexture");
    auto write = Load<int (*)(uint64_t)>(dll, "WriteDeferredMirrorCapture");
    char dir[MAX_PATH]{}, path[MAX_PATH]{};
    DWORD size = GetTempPathA(MAX_PATH,dir);
    Check(size && size < MAX_PATH && GetTempFileNameA(dir,"vrb",0,path), "temporary bitmap");
    std::string metadata = std::string(path)+".txt";
    struct Temp {
        const char *path, *metadata;
        ~Temp() { DeleteFileA(path); DeleteFileA(metadata); }
    } temp{path,metadata.c_str()};
    // Odd dimensions exercise staging pitch padding.
    const bool benchmark = GetEnvironmentVariableA("UGEVR_BENCH_BITMAP",nullptr,0)!=0;
    const UINT width = benchmark ? 2504 : 513, height = benchmark ? 2504 : 527;
    std::vector<DWORD> pixels(width*height);
    for (UINT i=0; i<pixels.size(); ++i) pixels[i]=i*2654435761u;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=width; desc.Height=height; desc.Format=format;
    desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
    D3D11_SUBRESOURCE_DATA data{pixels.data(),width*4,0};
    ID3D11Texture2D* texture=nullptr;
    Check(SUCCEEDED(device->CreateTexture2D(&desc,&data,&texture)), "bitmap source");
    if(format==DXGI_FORMAT_R8G8B8A8_UNORM) {
        auto missed=begin(path,nullptr,1,1);
        Check(missed && write(missed)!=0,"missing render event times out");
        // A regular file cannot serve as the destination directory.
        auto failed=begin((std::string(path)+"\\missing.bmp").c_str(),nullptr,1,2);
        Check(failed && stage(device,texture,failed)==0 && write(failed)!=0,
            "worker reports write failure and releases the batch");
    }
    for(int i=0;i<(benchmark ? 7 : 1);++i) {
        auto start=std::chrono::steady_clock::now();
        Check(DeleteFileA(path)!=0,"clear bitmap destination");
        auto ticket=begin(path,nullptr,1,1);
        Check(ticket && !begin(path,nullptr,1,1) && write(ticket+1)!=0,"single pending capture and exact ticket");
        Check(stage(device,texture,ticket)==0,"stage bitmap");
        Check(GetFileAttributesA(path)==INVALID_FILE_ATTRIBUTES,"staging performs no disk write");
        int status=-1;
        std::thread worker([&]{status=write(ticket);});
        worker.join();
        Check(status==0 && write(ticket)!=0,"write bitmap exactly once");
        if(benchmark) printf("BMP %u %.2f ms\n",unsigned(format),
            std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count());
    }
    texture->Release();
    FILE* file=nullptr;
    Check(fopen_s(&file,path,"rb")==0,"read bitmap");
    BITMAPFILEHEADER fh{}; BITMAPINFOHEADER ih{};
    std::vector<DWORD> result(pixels.size());
    bool valid=fread(&fh,sizeof(fh),1,file)==1 && fread(&ih,sizeof(ih),1,file)==1 &&
        fread(result.data(),4,result.size(),file)==result.size() && fgetc(file)==EOF;
    fclose(file);
    Check(valid && fh.bfType==0x4d42 && fh.bfOffBits==sizeof(fh)+sizeof(ih) &&
        fh.bfSize==fh.bfOffBits+width*height*4 && ih.biWidth==LONG(width) &&
        ih.biHeight==-LONG(height) && ih.biBitCount==32, "top-down bitmap header and size");
    for(size_t i=0;i<pixels.size();++i) {
        DWORD value=pixels[i];
        if(format==DXGI_FORMAT_R8G8B8A8_UNORM)
            value=RGB(GetBValue(value),GetGValue(value),GetRValue(value));
        Check(result[i]==(value|0xff000000u), "bitmap channel order, alpha and row pitch");
    }
}

struct MockPresentCall {
    UINT syncInterval{};
    UINT flags{};
    DWORD threadId{};
};

class MockSwapChain final : public IDXGISwapChain1 {
    std::atomic<ULONG> refCount_{1};
public:
    ID3D11Device* ownerDevice{};
    HWND outputWindow{};
    bool exposeSwapChain1{true};
    HRESULT getDesc1Hr{S_OK};
    DXGI_SWAP_CHAIN_DESC1 desc1{};
    HRESULT getFullscreenHr{S_OK};
    BOOL fullscreen{FALSE};
    HRESULT presentHr{S_OK};
    bool failAllowTearingOnce{false};
    bool triggerReentrancy{false};
    std::vector<MockPresentCall> calls;
    std::vector<std::string>* eventLog{};

    explicit MockSwapChain(ID3D11Device* device) : ownerDevice(device) {
        desc1.Width = 1280;
        desc1.Height = 720;
        desc1.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc1.SampleDesc.Count = 1;
        desc1.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc1.BufferCount = 2;
        desc1.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc1.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING | DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override {
        if (!ppvObject) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IDXGIObject) ||
            riid == __uuidof(IDXGIDeviceSubObject) || riid == __uuidof(IDXGISwapChain)) {
            *ppvObject = static_cast<IDXGISwapChain*>(this);
            AddRef();
            return S_OK;
        }
        if (exposeSwapChain1 && riid == __uuidof(IDXGISwapChain1)) {
            *ppvObject = static_cast<IDXGISwapChain1*>(this);
            AddRef();
            return S_OK;
        }
        *ppvObject = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refCount_; }
    ULONG STDMETHODCALLTYPE Release() override { return --refCount_; }

    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID, UINT, const void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID, const IUnknown*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID, UINT*, void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetParent(REFIID, void**) override { return E_NOTIMPL; }

    HRESULT STDMETHODCALLTYPE GetDevice(REFIID riid, void** ppDevice) override {
        if (!ppDevice) return E_POINTER;
        if (!ownerDevice || riid != __uuidof(ID3D11Device)) {
            *ppDevice = nullptr;
            return E_NOINTERFACE;
        }
        ownerDevice->AddRef();
        *ppDevice = ownerDevice;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Present(UINT SyncInterval, UINT Flags) override {
        if (eventLog) eventLog->push_back("present:begin");
        calls.push_back(MockPresentCall{SyncInterval, Flags, GetCurrentThreadId()});
        if (triggerReentrancy) {
            triggerReentrancy = false;
            static_cast<IDXGISwapChain*>(this)->Present(1, 0);
        }
        HRESULT result = presentHr;
        if (failAllowTearingOnce && (Flags & DXGI_PRESENT_ALLOW_TEARING) != 0) {
            failAllowTearingOnce = false;
            result = DXGI_ERROR_INVALID_CALL;
        }
        if (eventLog) eventLog->push_back("present:end");
        return result;
    }

    HRESULT STDMETHODCALLTYPE GetBuffer(UINT, REFIID, void**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetFullscreenState(BOOL, IDXGIOutput*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetFullscreenState(BOOL* pFullscreen, IDXGIOutput** ppTarget) override {
        if (ppTarget) *ppTarget = nullptr;
        if (FAILED(getFullscreenHr)) return getFullscreenHr;
        if (pFullscreen) *pFullscreen = fullscreen;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetDesc(DXGI_SWAP_CHAIN_DESC* pDesc) override {
        if (!pDesc) return E_POINTER;
        ZeroMemory(pDesc, sizeof(*pDesc));
        pDesc->BufferDesc.Width = desc1.Width;
        pDesc->BufferDesc.Height = desc1.Height;
        pDesc->BufferDesc.Format = desc1.Format;
        pDesc->SampleDesc = desc1.SampleDesc;
        pDesc->BufferUsage = desc1.BufferUsage;
        pDesc->BufferCount = desc1.BufferCount;
        pDesc->OutputWindow = outputWindow;
        pDesc->Windowed = fullscreen == FALSE;
        pDesc->SwapEffect = desc1.SwapEffect;
        pDesc->Flags = desc1.Flags;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ResizeBuffers(UINT, UINT, UINT, DXGI_FORMAT, UINT) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE ResizeTarget(const DXGI_MODE_DESC*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetContainingOutput(IDXGIOutput**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetFrameStatistics(DXGI_FRAME_STATISTICS*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetLastPresentCount(UINT*) override { return E_NOTIMPL; }

    HRESULT STDMETHODCALLTYPE GetDesc1(DXGI_SWAP_CHAIN_DESC1* pDesc) override {
        if (FAILED(getDesc1Hr)) return getDesc1Hr;
        if (!pDesc) return E_POINTER;
        *pDesc = desc1;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFullscreenDesc(DXGI_SWAP_CHAIN_FULLSCREEN_DESC*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetHwnd(HWND*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetCoreWindow(REFIID, void**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE Present1(UINT, UINT, const DXGI_PRESENT_PARAMETERS*) override { return E_NOTIMPL; }
    BOOL STDMETHODCALLTYPE IsTemporaryMonoSupported() override { return FALSE; }
    HRESULT STDMETHODCALLTYPE GetRestrictToOutput(IDXGIOutput**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetBackgroundColor(const DXGI_RGBA*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetBackgroundColor(DXGI_RGBA*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetRotation(DXGI_MODE_ROTATION) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetRotation(DXGI_MODE_ROTATION*) override { return E_NOTIMPL; }
};

using PresentFn = HRESULT (STDMETHODCALLTYPE*)(IDXGISwapChain*, UINT, UINT);
static PresentFn gThirdPartyNextPresent = nullptr;
static int gThirdPartyCalls = 0;
static HRESULT STDMETHODCALLTYPE ThirdPartyChainedPresent(IDXGISwapChain* sc, UINT syncInterval, UINT flags) {
    ++gThirdPartyCalls;
    return gThirdPartyNextPresent(sc, syncInterval, flags);
}

static void* gInlineDetourTarget = nullptr;
static uint8_t gInlineDetourSaved[12]{};
static uint8_t gInlineDetourJump[12]{};
static int gInlineOverlayCalls = 0;

static void WriteCodeBytesForTest(void* address, const uint8_t* bytes, size_t size) {
    DWORD oldProtect = 0;
    Check(VirtualProtect(address, size, PAGE_EXECUTE_READWRITE, &oldProtect) != 0,
          "test VirtualProtect RWX");
    std::memcpy(address, bytes, size);
    DWORD dummy = 0;
    Check(VirtualProtect(address, size, oldProtect, &dummy) != 0,
          "test VirtualProtect code restore");
    FlushInstructionCache(GetCurrentProcess(), address, size);
}

static HRESULT STDMETHODCALLTYPE InlineOverlayChainedPresent(
    IDXGISwapChain* sc, UINT syncInterval, UINT flags) {
    ++gInlineOverlayCalls;
    WriteCodeBytesForTest(gInlineDetourTarget, gInlineDetourSaved, sizeof(gInlineDetourSaved));
    auto fn = reinterpret_cast<PresentFn>(gInlineDetourTarget);
    const HRESULT hr = fn(sc, syncInterval, flags);
    WriteCodeBytesForTest(gInlineDetourTarget, gInlineDetourJump, sizeof(gInlineDetourJump));
    return hr;
}

static void PatchPointerForTest(void** slot, void* value) {
    DWORD oldProtect = 0;
    Check(VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &oldProtect) != 0, "test VirtualProtect RW");
    *slot = value;
    DWORD dummy = 0;
    Check(VirtualProtect(slot, sizeof(void*), oldProtect, &dummy) != 0, "test VirtualProtect restore");
}

static void __cdecl RecordHandoffEvent(void* context) {
    if (auto* log = static_cast<std::vector<std::string>*>(context)) {
        log->push_back("handoff");
    }
}

static void CheckD3D11PresentHook(HMODULE dll, ID3D11Device* device) {
    auto event = static_cast<void (__stdcall*)(int)>(Load<void* (*)()>(dll, "GetRenderEventFunc")());
    auto set = Load<void (*)(void*, void*)>(dll, "SetEyeTextures");
    auto frame = Load<void (*)(uint64_t, uint64_t)>(dll, "SetFrameState");
    auto configure = Load<void (*)(int, int, int, int, int)>(dll, "TestConfigureRuntime");
    auto claim = Load<int (__cdecl*)(uint64_t, uint64_t, int)>(dll, "ClaimNextPose");
    auto setEnabled = Load<int (*)(int)>(dll, "SetPresentHookEnabled");
    auto setPacingEnabled = Load<int (*)(int)>(dll, "SetPresentHookPacingEnabled");
    auto getPacingEnabled = Load<int (*)()>(dll, "GetPresentHookPacingEnabled");
    auto hookStatus = Load<int (*)()>(dll, "GetPresentHookStatus");
    auto installOnSc = Load<int (*)(void*)>(dll, "TestInstallPresentHookOnSwapChain");
    auto installImageVtable = Load<int (*)(void**)>(dll, "TestInstallImageBackedVtable");
    auto setTargetSc = Load<void (*)(void*)>(dll, "TestSetPresentHookTargetSwapChain");
    auto setCompanionHwnd = Load<void (*)(void*)>(dll, "TestSetPresentHookCompanionWindow");
    auto isSelfPinned = Load<int (*)()>(dll, "TestIsPresentHookSelfPinned");
    auto installDummy = Load<int (*)()>(dll, "TestInstallDummyPresentHook");
    auto dummyDiscoveries = Load<uint64_t (*)()>(dll, "TestGetPresentHookDummyDiscoveries");
    auto uninstall = Load<void (*)()>(dll, "TestUninstallPresentHook");
    auto setHandoffCb = Load<void (*)(void (__cdecl*)(void*), void*)>(dll, "TestSetPostPresentHandoffCallback");
    auto handoffCalls = Load<uint64_t (*)()>(dll, "TestGetPostPresentHandoffCalls");
    auto resetHandoff = Load<void (*)()>(dll, "TestResetPostPresentHandoffCalls");
    auto waitPose = Load<int (__cdecl*)(uint64_t, uint64_t, int)>(dll, "WaitForPoseCompletion");
    auto bridgeStatus = Load<int (*)()>(dll, "GetBridgeStatus");
    auto blockInstall = Load<void (*)()>(dll, "TestBlockNextPresentHookInstall");
    auto waitInstallBlocked = Load<int (*)(int)>(dll, "TestWaitForBlockedPresentHookInstall");
    auto unblockInstall = Load<void (*)()>(dll, "TestUnblockPresentHookInstall");

    ID3D11Device* otherDevice = nullptr;
    ID3D11DeviceContext* otherContext = nullptr;
    Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
                                      &otherDevice, nullptr, &otherContext)),
          "create secondary WARP device for present hook check");

    std::vector<std::string> events;
    setHandoffCb(&RecordHandoffEvent, &events);
    resetHandoff();

    using CreateWindowExWFn = HWND (WINAPI*)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND, HMENU, HINSTANCE, LPVOID);
    using DestroyWindowFn = BOOL (WINAPI*)(HWND);
    HMODULE user32 = LoadLibraryW(L"user32.dll");
    Check(user32 != nullptr, "load user32.dll for test HWNDs");
    auto createWindowExW = reinterpret_cast<CreateWindowExWFn>(GetProcAddress(user32, "CreateWindowExW"));
    auto destroyWindow = reinterpret_cast<DestroyWindowFn>(GetProcAddress(user32, "DestroyWindow"));
    Check(createWindowExW != nullptr && destroyWindow != nullptr, "resolve user32 window functions");
    HWND mainTestHwnd = createWindowExW(0, L"STATIC", L"", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, nullptr, nullptr);
    HWND auxTestHwnd = createWindowExW(0, L"STATIC", L"", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, nullptr, nullptr);
    Check(mainTestHwnd != nullptr && auxTestHwnd != nullptr && mainTestHwnd != auxTestHwnd,
          "create distinct test HWNDs for companion swapchain filtering");
    MockSwapChain mock(device);
    MockSwapChain auxSameDeviceMock(device);
    MockSwapChain otherMock(otherDevice);
    mock.outputWindow = mainTestHwnd;
    auxSameDeviceMock.outputWindow = auxTestHwnd;
    mock.eventLog = &events;
    auxSameDeviceMock.eventLog = &events;
    otherMock.eventLog = &events;

    void** vtable = *reinterpret_cast<void***>(&mock);
    void* origSlot = vtable[8];

    Check(hookStatus() == 0, "present hook inactive before install");
    Check(getPacingEnabled() == 0, "present hook pacing override defaults to disabled until managed ownership");
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "install present hook on mock swapchain");
    Check(vtable[8] != origSlot, "vtable slot 8 patched");

    // Before VR activation, Present forwards unmodified with no PostPresentHandoff.
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "inactive present succeeds");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 && handoffCalls() == 0,
          "inactive present untouched");

    auto* left = Texture(device);
    auto* right = Texture(device);
    configure(1, 0, 1, 0, 0);
    set(left, right);

    // 0. Default unowned pacing: non-prefetched event 1 still delivers PostPresentHandoff
    //    strictly after origPresent, while leaving desktop syncInterval and flags unmodified.
    frame(18, 1); event(0); event(1);
    Check(hookStatus() == 1 && getPacingEnabled() == 0, "present hook active with pacing unowned");
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "unowned pacing present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0,
          "unowned pacing preserves game SyncInterval and flags");
    Check(events.size() == 3 && events[0] == "present:begin" && events[1] == "present:end" && events[2] == "handoff",
          "unowned pacing still runs PostPresentHandoff strictly after origPresent");
    Check(handoffCalls() == 1, "exactly one PostPresentHandoff with unowned pacing");
    resetHandoff();

    // Grant managed pacing ownership for the pacing override matrix.
    Check(setPacingEnabled(1) == 1 && getPacingEnabled() == 1, "managed pacing ownership enables native pacing override");

    // 1. Non-prefetched event 1 + flip + ALLOW_TEARING + windowed:
    //    always-forwards origPresent, SyncInterval -> 0, ALLOW_TEARING added,
    //    PostPresentHandoff fired strictly AFTER origPresent returns.
    frame(18, 2); event(0); event(1);
    Check(hookStatus() == 1, "present hook active after submit");
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "active flip tearing present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 &&
          mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING,
          "flip+windowed+not-test forces SyncInterval=0 and adds ALLOW_TEARING");
    Check(events.size() == 3 && events[0] == "present:begin" && events[1] == "present:end" && events[2] == "handoff",
          "PostPresentHandoff fires strictly after origPresent returns");
    Check(handoffCalls() == 1, "exactly one PostPresentHandoff after event 1");

    // Second Present without another submit still forces SyncInterval=0 but does NOT double-handoff.
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "second present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 &&
          mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING && handoffCalls() == 1 && events.size() == 2,
          "PostPresentHandoff consumed once per submit");

    // 2. Unity 2019 Firewatch case: blt DISCARD without DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING.
    mock.desc1.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    mock.desc1.Flags = 0;
    frame(18, 3); event(0); event(1);
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "firewatch blt present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted when flag absent (Firewatch)");
    Check(events.size() == 3 && events[0] == "present:begin" && events[1] == "present:end" && events[2] == "handoff",
          "Firewatch path still runs PostPresentHandoff after origPresent");

    // 3. Flip-model without ALLOW_TEARING creation flag (waitable-only swapchain).
    mock.desc1.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    mock.desc1.Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(2, 0) == S_OK, "flip without tearing flag");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted when flip swapchain lacks DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING");

    // 4. Non-flip SwapEffect even if ALLOW_TEARING bit set.
    mock.desc1.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
    mock.desc1.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "non-flip with tearing bit");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted for non-flip SwapEffect");

    // 5. Exclusive fullscreen: GetFullscreenState -> TRUE.
    mock.desc1.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    mock.desc1.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    mock.fullscreen = TRUE;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "fullscreen present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted in fullscreen");

    // 6. GetFullscreenState failure fails closed (no ALLOW_TEARING).
    mock.fullscreen = FALSE;
    mock.getFullscreenHr = E_FAIL;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "GetFullscreenState failure present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted when GetFullscreenState fails");
    mock.getFullscreenHr = S_OK;

    // 7. Missing IDXGISwapChain1 or GetDesc1 failure fails closed (no ALLOW_TEARING).
    mock.exposeSwapChain1 = false;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "no IDXGISwapChain1 present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted when IDXGISwapChain1 unavailable");
    mock.exposeSwapChain1 = true;
    mock.getDesc1Hr = E_FAIL;
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "GetDesc1 failure present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && mock.calls[0].flags == 0,
          "ALLOW_TEARING omitted when GetDesc1 fails");
    mock.getDesc1Hr = S_OK;

    // 8. DXGI_PRESENT_TEST: still forwards origPresent, no ALLOW_TEARING, does NOT consume PostPresentHandoff.
    frame(18, 4); event(0); event(1);
    const uint64_t handoffsBeforeTest = handoffCalls();
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, DXGI_PRESENT_TEST) == S_OK, "DXGI_PRESENT_TEST forwarded");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 &&
          mock.calls[0].flags == DXGI_PRESENT_TEST && handoffCalls() == handoffsBeforeTest,
          "DXGI_PRESENT_TEST omits ALLOW_TEARING and preserves pending PostPresentHandoff");
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "real present after DXGI_PRESENT_TEST");
    Check(mock.calls.size() == 1 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          handoffCalls() == handoffsBeforeTest + 1 &&
          events.size() == 3 && events[2] == "handoff",
          "pending PostPresentHandoff delivered after real present");

    // 9. DXGI_ERROR_INVALID_CALL fail-closed fallback retries without ALLOW_TEARING.
    frame(18, 5); event(0); event(1);
    mock.failAllowTearingOnce = true;
    mock.calls.clear(); events.clear();
    const uint64_t handoffsBeforeFallback = handoffCalls();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "ALLOW_TEARING fallback recovers S_OK");
    Check(mock.calls.size() == 2 &&
          mock.calls[0].syncInterval == 0 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          mock.calls[1].syncInterval == 0 && mock.calls[1].flags == 0 &&
          handoffCalls() == handoffsBeforeFallback + 1 &&
          events.size() == 5 && events[4] == "handoff",
          "DXGI_ERROR_INVALID_CALL retries without ALLOW_TEARING and invokes handoff once after return");

    // 10. Prefetched event 6 (SubmitAndWaitForNextPose) does NOT invoke PostPresentHandoff,
    //     but still overrides SyncInterval -> 0 + safe ALLOW_TEARING.
    frame(18, 6); event(0); event(SubmitAndWaitForNextPose);
    const uint64_t handoffsBeforePrefetch = handoffCalls();
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "prefetched submit present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 &&
          mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          handoffCalls() == handoffsBeforePrefetch,
          "prefetched event 6 paces Present without redundant PostPresentHandoff");

    // 11. Failed event 1 does NOT queue PostPresentHandoff.
    Check(claim(18, 7, 0) == 1, "claim prefetched pose");
    configure(1, 0, 1, 0, 104);
    event(1);
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "present after failed submit");
    Check(handoffCalls() == handoffsBeforePrefetch, "failed submit never fires PostPresentHandoff");
    configure(1, 0, 1, 0, 0);

    // 12. Next event 0 clears unconsumed pending PostPresentHandoff.
    frame(18, 8); event(0); event(1);
    frame(18, 9); event(0);
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "present after event 0 cleared stale handoff");
    Check(handoffCalls() == handoffsBeforePrefetch, "event 0 clears stale pending PostPresentHandoff");

    // 13. Wrong thread and wrong ID3D11Device pass through untouched with no PostPresentHandoff.
    event(1);
    mock.calls.clear(); otherMock.calls.clear();
    std::thread wrongPresentThread([&] {
        Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "wrong thread present");
    });
    wrongPresentThread.join();
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforePrefetch,
          "wrong thread passes through unmodified");
    Check(static_cast<IDXGISwapChain*>(&otherMock)->Present(1, 0) == S_OK, "other device present");
    Check(otherMock.calls.size() == 1 && otherMock.calls[0].syncInterval == 1 && otherMock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforePrefetch,
          "wrong D3D11 device passes through unmodified");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "matching thread/device consumes pending handoff");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 &&
          handoffCalls() == handoffsBeforePrefetch + 1,
          "matching render thread and device receives queued handoff");

    // 14. Re-entrancy inside origPresent passes nested call untouched without premature handoff.
    frame(18, 10); event(0); event(1);
    mock.triggerReentrancy = true;
    mock.calls.clear(); events.clear();
    const uint64_t handoffsBeforeReentrant = handoffCalls();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "reentrant present");
    Check(mock.calls.size() == 2 &&
          mock.calls[0].syncInterval == 0 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          mock.calls[1].syncInterval == 1 && mock.calls[1].flags == 0 &&
          handoffCalls() == handoffsBeforeReentrant + 1 &&
          events.size() == 5 &&
          events[0] == "present:begin" && events[1] == "present:begin" &&
          events[2] == "present:end" && events[3] == "present:end" && events[4] == "handoff",
          "reentrant Present is guarded and fires PostPresentHandoff only after outer return");

    // 14b. Same-device auxiliary swapchain (same render thread & ID3D11Device) is NOT paced
    //      and does NOT consume PostPresentHandoff — both under explicit targetSwapChain and companion HWND modes.
    frame(18, 11); event(0); event(1);
    const uint64_t handoffsBeforeAux = handoffCalls();
    auxSameDeviceMock.calls.clear(); mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&auxSameDeviceMock)->Present(1, 0) == S_OK, "same-device aux present");
    Check(auxSameDeviceMock.calls.size() == 1 && auxSameDeviceMock.calls[0].syncInterval == 1 &&
          auxSameDeviceMock.calls[0].flags == 0 && handoffCalls() == handoffsBeforeAux,
          "same-device auxiliary swapchain passes through unmodified and preserves pending handoff");
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "companion swapchain consumes handoff");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && handoffCalls() == handoffsBeforeAux + 1,
          "companion swapchain receives queued handoff after aux swapchain");

    // Verify actual production companion-window auto-discovery (targetSwapChain == nullptr, companionWindow == nullptr):
    // 1) A single visible unowned non-STATIC window is uniquely discovered.
    // 2) Two visible unowned non-STATIC windows are rejected (fail-closed) as ambiguous.
    HWND autoMainHwnd = createWindowExW(0, L"BUTTON", L"", WS_POPUP | WS_VISIBLE, -32000, -32000, 8, 8, nullptr, nullptr, nullptr, nullptr);
    Check(autoMainHwnd != nullptr, "create single visible unowned window for production discovery");
    mock.outputWindow = autoMainHwnd;
    setTargetSc(nullptr);
    setCompanionHwnd(nullptr);
    frame(18, 12); event(0); event(1);
    auxSameDeviceMock.calls.clear(); mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&auxSameDeviceMock)->Present(1, 0) == S_OK, "auto-discovered aux present");
    Check(auxSameDeviceMock.calls.size() == 1 && auxSameDeviceMock.calls[0].syncInterval == 1 &&
          auxSameDeviceMock.calls[0].flags == 0 && handoffCalls() == handoffsBeforeAux + 1,
          "auxiliary HWND swapchain is bypassed under production companion-window discovery");
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "auto-discovered companion present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && handoffCalls() == handoffsBeforeAux + 2,
          "production discovery uniquely matches single visible unowned companion window");

    // Create a second visible unowned window WITHOUT clearing any cache so
    // live revalidation detects single-to-multiple-window ambiguity and fails closed.
    HWND autoAmbiguousHwnd = createWindowExW(0, L"BUTTON", L"", WS_POPUP | WS_VISIBLE, -32000, -32000, 8, 8, nullptr, nullptr, nullptr, nullptr);
    Check(autoAmbiguousHwnd != nullptr, "create second visible unowned window for ambiguity check");
    frame(18, 13); event(0); event(1);
    mock.calls.clear(); auxSameDeviceMock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "ambiguous multi-window present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeAux + 2,
          "single-to-multi-window transition fails closed without cache clearing");
    destroyWindow(autoAmbiguousHwnd);
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "recovered unambiguous companion present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 0 && handoffCalls() == handoffsBeforeAux + 3,
          "destroying secondary window restores unambiguous companion discovery");
    destroyWindow(autoMainHwnd);
    mock.outputWindow = mainTestHwnd;
    setTargetSc(static_cast<IDXGISwapChain*>(&mock));
    setCompanionHwnd(nullptr);

    // 14c. Failed Present (DXGI_ERROR_WAS_STILL_DRAWING / DXGI_ERROR_DEVICE_REMOVED) never invokes PostPresentHandoff.
    frame(18, 14); event(0); event(1);
    const uint64_t handoffsBeforeFailedPresent = handoffCalls();
    mock.presentHr = DXGI_ERROR_WAS_STILL_DRAWING;
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == DXGI_ERROR_WAS_STILL_DRAWING, "still-drawing present");
    Check(handoffCalls() == handoffsBeforeFailedPresent,
          "DXGI_ERROR_WAS_STILL_DRAWING does not invoke PostPresentHandoff");
    mock.presentHr = DXGI_ERROR_DEVICE_REMOVED;
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == DXGI_ERROR_DEVICE_REMOVED, "device-removed present");
    Check(handoffCalls() == handoffsBeforeFailedPresent,
          "DXGI_ERROR_DEVICE_REMOVED does not invoke PostPresentHandoff");
    mock.presentHr = S_OK;
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "recovered present delivers handoff");
    Check(handoffCalls() == handoffsBeforeFailedPresent + 1,
          "subsequent S_OK Present delivers preserved PostPresentHandoff");

    // 14d. Reversible pacing release leaves PostPresentHandoff working while restoring desktop syncInterval.
    frame(18, 15); event(0); event(1);
    Check(setPacingEnabled(0) == 0 && getPacingEnabled() == 0, "release managed pacing ownership");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "present after pacing release");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeFailedPresent + 2,
          "releasing pacing restores desktop syncInterval while keeping handoff independent");
    Check(setPacingEnabled(1) == 1, "re-enable pacing for drain test");

    // 15. Drain (event 3) clears pending handoff, pacing override, deactivates, and atomically restores vtable slot 8.
    frame(18, 16); event(0); event(1);
    const uint64_t handoffsBeforeDrain = handoffCalls();
    event(3);
    Check(hookStatus() == 0 && getPacingEnabled() == 0, "drain deactivates present hook and pacing override");
    Check(vtable[8] == origSlot, "drain restores vtable slot 8");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "post-drain present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeDrain,
          "drained bridge leaves desktop Present unmodified");

    // 16. Explicit disable / re-enable API.
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "reinstall present hook");
    frame(19, 1); set(left, right); event(0); event(1);
    Check(setEnabled(0) == -1 && hookStatus() == -1 && vtable[8] == origSlot, "explicit disable restores vtable");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "disabled present");
    Check(mock.calls.size() == 1 && mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeDrain,
          "disabled hook does not alter Present or fire handoff");
    Check(setEnabled(1) == 0 && hookStatus() == 0, "re-enable hook");
    event(3);

    // 17. Chained third-party hook safety (CAS preserves external hook and avoids recursion on re-install).
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "install before third-party hook");
    gThirdPartyNextPresent = reinterpret_cast<PresentFn>(vtable[8]);
    gThirdPartyCalls = 0;
    PatchPointerForTest(&vtable[8], reinterpret_cast<void*>(&ThirdPartyChainedPresent));
    frame(20, 1); set(left, right); event(0); event(1);
    event(3); // Drain while third-party hook sits above us.
    Check(vtable[8] == reinterpret_cast<void*>(&ThirdPartyChainedPresent),
          "CAS uninstall preserves third-party hook sitting on top");
    Check(isSelfPinned() == 1,
          "externally chained detour pins bridge DLL to guarantee detour lifetime");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "chained passthrough after drain");
    Check(gThirdPartyCalls == 1 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeDrain,
          "chained passthrough leaves Present untouched while drained");
    // Re-install while still chained externally must not recurse and must re-activate cleanly.
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "reinstall while chained externally");
    Check(vtable[8] == reinterpret_cast<void*>(&ThirdPartyChainedPresent),
          "reinstall does not overwrite external hook or form cycle");
    frame(21, 1); set(left, right); event(0); event(1);
    Check(setPacingEnabled(1) == 1, "re-enable pacing after re-activation");
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "re-activated chained present");
    Check(gThirdPartyCalls == 2 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 0 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          handoffCalls() == handoffsBeforeDrain + 1 &&
          events.size() == 3 && events[2] == "handoff",
          "re-activated externally-chained hook paces Present and fires PostPresentHandoff");
    event(3);
    // Simulate third-party hook cleanly uninstalling itself, restoring our detour slot, then uninstall ours.
    PatchPointerForTest(&vtable[8], reinterpret_cast<void*>(gThirdPartyNextPresent));
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "reclaim slot after third-party unhooks");
    uninstall();
    Check(vtable[8] == origSlot, "vtable restored after third-party unhooked");

    // 17b. Inline-patched third-party overlay on our detour entry point (Steam Overlay model):
    //      drain and disable must preserve vtable[8] pointing at our detour in inactive passthrough
    //      mode so a later swapchain creation never inline-hooks origPresent into a recursive cycle.
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "install before inline overlay hook");
    void* detourAddr = vtable[8];
    Check(detourAddr != nullptr && detourAddr != origSlot, "detour installed before inline overlay hook");
    gInlineDetourTarget = detourAddr;
    gInlineOverlayCalls = 0;
    std::memcpy(gInlineDetourSaved, detourAddr, sizeof(gInlineDetourSaved));
    gInlineDetourJump[0] = 0x48;
    gInlineDetourJump[1] = 0xB8;
    const uintptr_t overlayAddr = reinterpret_cast<uintptr_t>(&InlineOverlayChainedPresent);
    std::memcpy(&gInlineDetourJump[2], &overlayAddr, sizeof(overlayAddr));
    gInlineDetourJump[10] = 0xFF;
    gInlineDetourJump[11] = 0xE0;
    WriteCodeBytesForTest(detourAddr, gInlineDetourJump, sizeof(gInlineDetourJump));
    frame(22, 1); set(left, right); event(0); event(1);
    Check(setPacingEnabled(1) == 1, "enable pacing with inline overlay hook");
    const uint64_t handoffsBeforeInline = handoffCalls();
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "active present with inline overlay");
    Check(gInlineOverlayCalls == 1 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 0 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          handoffCalls() == handoffsBeforeInline + 1 &&
          events.size() == 3 && events[2] == "handoff",
          "inline overlay + active hook paces Present and delivers handoff");
    event(3); // Drain while inline overlay patches our detour prologue.
    Check(hookStatus() == 0 && getPacingEnabled() == 0, "drain deactivates inline-chained hook");
    Check(vtable[8] == detourAddr,
          "drain preserves detour in vtable when detour prologue is inline-hooked");
    Check(isSelfPinned() == 1, "inline-chained detour keeps bridge DLL pinned");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "drained present with inline overlay");
    Check(gInlineOverlayCalls == 2 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeInline + 1,
          "drained inline-chained hook passes through without modifying Present");
    // Re-enable VR after drain: must reclaim without overwriting vtable or recursing.
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "reclaim inline-chained hook on re-enable");
    Check(vtable[8] == detourAddr, "reclaim keeps detour slot intact");
    frame(23, 1); set(left, right); event(0); event(1);
    Check(setPacingEnabled(1) == 1, "re-enable pacing after inline-chained drain");
    mock.calls.clear(); events.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "re-enabled present with inline overlay");
    Check(gInlineOverlayCalls == 3 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 0 && mock.calls[0].flags == DXGI_PRESENT_ALLOW_TEARING &&
          handoffCalls() == handoffsBeforeInline + 2 &&
          events.size() == 3 && events[2] == "handoff",
          "re-enabled inline-chained hook paces Present and fires handoff without recursion");
    Check(setEnabled(0) == -1 && hookStatus() == -1 && vtable[8] == detourAddr,
          "explicit disable also preserves inline-chained detour in vtable");
    mock.calls.clear();
    Check(static_cast<IDXGISwapChain*>(&mock)->Present(1, 0) == S_OK, "disabled present with inline overlay");
    Check(gInlineOverlayCalls == 4 && mock.calls.size() == 1 &&
          mock.calls[0].syncInterval == 1 && mock.calls[0].flags == 0 &&
          handoffCalls() == handoffsBeforeInline + 2,
          "disabled inline-chained hook passes through unmodified");
    Check(setEnabled(1) == 0 && hookStatus() == 0, "re-enable after inline-chained disable");
    event(3);
    // Cleanly remove simulated inline overlay and verify normal vtable restoration resumes.
    WriteCodeBytesForTest(detourAddr, gInlineDetourSaved, sizeof(gInlineDetourSaved));
    Check(installOnSc(static_cast<IDXGISwapChain*>(&mock)) == 1, "reclaim after inline overlay removed");
    uninstall();
    Check(vtable[8] == origSlot, "vtable restored cleanly once inline overlay is removed");

    // 18. Heap-allocated (MEM_PRIVATE) vtable is rejected by image-backed discovery;
    //     real DXGI dummy swapchain discovery (MEM_IMAGE) succeeds, reclaims without
    //     re-creating dummy swapchains on re-enable, and restores cleanly.
    std::vector<void*> heapVtable(16, reinterpret_cast<void*>(&ThirdPartyChainedPresent));
    Check(installImageVtable(heapVtable.data()) == 0,
          "image-backed vtable discovery refuses per-instance heap/private vtables");
    const uint64_t discoveriesBefore = dummyDiscoveries();
    Check(installDummy() == 1 && dummyDiscoveries() == discoveriesBefore + 1,
          "dummy DXGI swapchain vtable discovery succeeds");
    uninstall();
    Check(installDummy() == 1 && dummyDiscoveries() == discoveriesBefore + 1,
          "re-enabling after drain reclaims discovered DXGI vtable without creating another dummy swapchain");
    uninstall();

    // 19. Delayed hook installation during event 0 must NOT publish pose completion early.
    frame(24, 1); set(left, right);
    blockInstall();
    bool sawEarlyCompletion = false;
    int concurrentStatus = BridgeNotReady;
    bool finalWaitOk = false;
    std::thread poseWaiter([&] {
        Check(waitInstallBlocked(2000) == 1, "event 0 entered delayed hook install window");
        sawEarlyCompletion = waitPose(24, 1, 5) != 0;
        unblockInstall();
        finalWaitOk = waitPose(24, 1, 15) == 1;
        concurrentStatus = bridgeStatus();
    });
    event(0);
    poseWaiter.join();
    Check(!sawEarlyCompletion && finalWaitOk && concurrentStatus == BridgeOk,
          "WaitForPoseCompletion never observes premature status before hook install finishes");
    event(3);

    setHandoffCb(nullptr, nullptr);
    destroyWindow(auxTestHwnd);
    destroyWindow(mainTestHwnd);
    FreeLibrary(user32);
    left->Release();
    right->Release();
    otherContext->Release();
    otherDevice->Release();
}

int main(int argc,char** argv) {
    try {
        Check(argc==2,"pass test DLL path");
        using WaitPose=int (__cdecl*)(uint64_t,uint64_t,int);
        // Probe the shipping ABI without invoking the compositor. The build
        // script puts both DLLs in the same output directory.
        std::string path=argv[1];
        auto shippingPath=path.substr(0,path.find_last_of("/\\")+1)+"UnityVRRenderBridge.dll";
        HMODULE shipping=LoadLibraryA(shippingPath.c_str()); Check(shipping!=nullptr,"load shipping DLL");
        auto shippingWait=Load<WaitPose>(shipping,"WaitForPoseCompletion");
        Check(!shippingWait(0,0,0) && !shippingWait(1,1,0),"no shipping pose before a request");
        Load<WaitPose>(shipping,"ClaimNextPose");
        Load<void (*)(int)>(shipping,"SetEyeTextureTopDown");
        Load<void (*)(uint64_t,void*)>(shipping,"SetHudOverlayTexture");
        Load<int (*)()>(shipping,"GetLastHudOverlayError");
        auto shippingHookStatus=Load<int (*)()>(shipping,"GetPresentHookStatus");
        Load<int (*)(int)>(shipping,"SetPresentHookEnabled");
        Load<int (*)(int)>(shipping,"SetPresentHookPacingEnabled");
        auto shippingHookPacing=Load<int (*)()>(shipping,"GetPresentHookPacingEnabled");
        Check(shippingHookStatus()==0 && shippingHookPacing()==0,"shipping present hook inactive and pacing disabled before VR frames");
        FreeLibrary(shipping);
        HMODULE dll=LoadLibraryA(argv[1]); Check(dll!=nullptr,"load test DLL");
        auto waitPose=Load<WaitPose>(dll,"WaitForPoseCompletion");
        CheckCaptureEncoder(dll);
        CheckMasks(dll);
        auto event=static_cast<void (__stdcall*)(int)>(Load<void* (*)()>(dll,"GetRenderEventFunc")());
        auto set=Load<void (*)(void*,void*)>(dll,"SetEyeTextures");
        auto topDown=Load<void (*)(int)>(dll,"SetEyeTextureTopDown");
        auto setBounds=Load<void (*)(float,float)>(dll,"SetEyeTextureBounds");
        auto hud=Load<void (*)(uint64_t,void*)>(dll,"SetHudOverlayTexture");
        auto hudError=Load<int (*)()>(dll,"GetLastHudOverlayError");
        auto submitted=Load<int (*)(unsigned,void*,int)>(dll,"TestSubmittedEye");
        auto submittedBounds=Load<int (*)(unsigned,void*,float,float,float,float)>(dll,"TestSubmittedEyeBounds");
        auto stageUpscale=Load<int (__cdecl*)(int,void*,void*,float,int)>(dll,"UgevrStageSpatialUpscaleD3D11");
        auto upscaleEvent=static_cast<void (__stdcall*)(int)>(Load<void* (__cdecl*)()>(dll,"UgevrGetSpatialUpscalerEventFunc")());
        auto upscaleStatus=Load<int (__cdecl*)()>(dll,"UgevrGetSpatialUpscalerStatus");
        auto readbacks=Load<uint64_t (*)()>(dll,"TestReadbacks");
        auto frame=Load<void (*)(uint64_t,uint64_t)>(dll,"SetFrameState");
        auto configure=Load<void (*)(int,int,int,int,int)>(dll,"TestConfigureRuntime");
        auto calls=Load<uint64_t (*)(int)>(dll,"TestGetRuntimeCalls");
        auto status=Load<int (*)()>(dll,"GetBridgeStatus"); auto waitError=Load<int (*)()>(dll,"GetPoseWaitError");
        auto diagnostics=Load<int (*)(NativeFrameDiagnostics*,uint32_t)>(dll,"GetNativeFrameDiagnostics");
        auto block=Load<void (*)()>(dll,"TestBlockNextWait");
        auto blocked=Load<int (*)(int)>(dll,"TestWaitForBlockedWait"); auto unblock=Load<void (*)()>(dll,"TestUnblockWait");
        NativeFrameDiagnostics diag{};
        Check(!diagnostics(&diag,sizeof(diag)-1),"reject undersized diagnostics");
        frame(1,1); event(3); diagnostics(&diag,sizeof(diag)); Check(diag.completedDrainGeneration==1,"empty drain acknowledged");
        frame(1,1); event(0); Check(status()==BridgeStaleFrame,"drained generation cannot be resurrected");
        frame(0,1); event(0); Check(status()==BridgeStaleFrame,"zero generation rejected");
        frame(2,0); event(0); Check(status()==BridgeStaleFrame,"zero frame rejected");
        frame(2,1); event(0); Check(status()==BridgeInvalidTextures && calls(0)==0,"null textures rejected before runtime wait");
        ID3D11Device* device=nullptr; ID3D11DeviceContext* context=nullptr;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&context)),"create D3D11 WARP device");
        CheckBitmap(dll,device,DXGI_FORMAT_R8G8B8A8_UNORM);
        CheckBitmap(dll,device,DXGI_FORMAT_B8G8R8A8_UNORM);
        const auto captured=readbacks();
        Check(captured>=2,"explicit capture stages pixels");
        auto* left=Texture(device); auto* right=Texture(device); set(left,right);
        frame(2,2); event(1); Check(calls(1)==0 && status()==BridgeStaleFrame,"submit without wait rejected");
        configure(1,101,1,0,0); frame(2,3); event(0);
        Check(waitPose(2,3,0)==1 && waitError()==101,"wait failure still completes the exact pose callback");
        event(1);
        Check(waitError()==101 && calls(1)==0,"pose wait error prevents submit");
        configure(1,0,0,0,0); frame(2,4); event(0); Check(status()==BridgeInvalidPose,"invalid pose rejected"); event(1); Check(calls(1)==0,"invalid pose never submitted");
        configure(1,0,1,0,0); frame(2,5); event(0);
        Check(waitPose(2,5,0)==1 && waitPose(2,5,15)==1,"poll and maximum budget observe completed pose");
        Check(!waitPose(2,5,-1) && !waitPose(2,5,16),"invalid budgets rejected even for a completed pose");
        Check(!waitPose(1,5,0) && !waitPose(2,4,0),"completion requires matching generation and frame");
        event(1); Check(calls(1)==2,"one eye pair submitted");
        Check(submitted(0,left,0) && submitted(1,right,0),"original eye pointers and inverted UV bounds");
        diagnostics(&diag,sizeof(diag)); Check(diag.submittedPairs==1 && diag.completedSubmitFrame==5 && diag.version==1,"submission diagnostics");
        event(1); Check(calls(1)==2,"duplicate submit rejected"); event(0); Check(status()==BridgeDuplicateFrame,"duplicate wait rejected");
        frame(2,6); event(0); frame(2,7); event(1); Check(calls(1)==2,"frame changed after wait rejected");
        frame(1,99); event(0); Check(status()==BridgeStaleFrame,"older generation rejected");
        configure(0,0,1,0,0); frame(3,1); event(0); Check(waitError()==BridgeRuntimeUnavailable,"missing runtime reported");
        topDown(1);
        configure(1,0,1,0,104); frame(3,2); event(0); set(left,right); event(1); diagnostics(&diag,sizeof(diag));
        Check(submitted(0,left,1) && submitted(1,right,1) && readbacks()==captured,
              "unchanged top-down pair goes directly to Submit without staging");
        Check(calls(1)==4 && diag.submittedPairs==1 && diag.rightSubmitError==104,"partial submit not counted as pair"); event(1); Check(calls(1)==4,"partial pair cannot be retried");

        // Verify fractional SetEyeTextureBounds, invalid clamping/fallback, orientation transitions, and reset.
        setBounds(0.75f, 0.65f);
        configure(1,0,1,0,0); frame(3,20); event(0); event(1);
        Check(submittedBounds(0,left,0.f,0.f,0.75f,0.65f) && submittedBounds(1,right,0.f,0.f,0.75f,0.65f),
              "top-down fractional bounds submitted accurately");
        topDown(0);
        frame(3,21); event(0); event(1);
        Check(submittedBounds(0,left,0.f,0.65f,0.75f,0.f) && submittedBounds(1,right,0.f,0.65f,0.75f,0.f),
              "bottom-up fractional bounds invert V accurately");
        setBounds(0.f, -0.5f);
        frame(3,22); event(0); event(1);
        Check(submittedBounds(0,left,0.f,1.f,1.f,0.f) && submittedBounds(1,right,0.f,1.f,1.f,0.f),
              "non-positive bounds fail closed to full 1.0");
        setBounds(1.f, 1.f);
        topDown(1);

        // Verify failed CAS upscale pair rejects OpenVR submission rather than submitting stale base eyes.
        D3D11_TEXTURE2D_DESC srvOnlyDesc{};
        srvOnlyDesc.Width=8; srvOnlyDesc.Height=8; srvOnlyDesc.MipLevels=1; srvOnlyDesc.ArraySize=1;
        srvOnlyDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM; srvOnlyDesc.SampleDesc.Count=1;
        srvOnlyDesc.Usage=D3D11_USAGE_DEFAULT; srvOnlyDesc.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        ID3D11Texture2D* nonRtvDst=nullptr;
        Check(SUCCEEDED(device->CreateTexture2D(&srvOnlyDesc,nullptr,&nonRtvDst)),"create non-RTV texture");
        frame(3,23); event(0);
        Check(stageUpscale(0,left,nonRtvDst,0.6f,0)==1 && stageUpscale(1,right,left,0.6f,0)==1,"stage failing CAS pair");
        upscaleEvent(0); upscaleEvent(1);
        const uint64_t submitsBeforeFailedCas=calls(1);
        event(1);
        diagnostics(&diag,sizeof(diag));
        Check(calls(1)==submitsBeforeFailedCas && status()==BridgeSpatialUpscaleFailed &&
              diag.leftSubmitError==0 && diag.rightSubmitError==0 && upscaleStatus()<0,
              "failed CAS pair blocks stale OpenVR submit with recoverable BridgeSpatialUpscaleFailed");
        // Verify subsequent Bilinear pair in the SAME session submits cleanly without draining OpenVR!
        frame(3,24); event(0); event(1);
        diagnostics(&diag,sizeof(diag));
        Check(calls(1)==submitsBeforeFailedCas+2 && status()==BridgeOk && diag.completedSubmitFrame==24,
              "OpenVR session recovers seamlessly on next Bilinear pair after BridgeSpatialUpscaleFailed");
        nonRtvDst->Release();
        const uint64_t submitsAfterCasGate=calls(1);
        configure(1,0,1,0,0); frame(3,25); event(0); auto* replacement=Texture(device); set(left,replacement);
        right->Release(); left->Release(); replacement->Release(); Check(destroyed==0,"queued and active references survive caller release");
        event(1); Check(calls(1)==submitsAfterCasGate,"replaced textures invalidate pose association"); Check(destroyed==1,"retired texture released by render callback");
        event(3); context->ClearState(); context->Flush(); Check(destroyed==3,"drain releases active and retired textures on render callback");
        auto* firstHud=Texture(device); auto* nextHud=Texture(device);
        hud(1,firstHud); hud(1,firstHud); hud(2,nextHud);
        firstHud->Release(); nextHud->Release();
        Check(destroyed==3 && !hudError(),"HUD replacement defers release");
        auto* mismatchLeft=Texture(device); auto* mismatchRight=Texture(device,8); set(mismatchLeft,mismatchRight); frame(4,1); event(0); Check(status()==BridgeInvalidTextures,"mismatched dimensions rejected");
        Check(destroyed==4,"render callback releases only retired HUD");
        mismatchLeft->Release(); mismatchRight->Release(); event(3);
        Check(destroyed==7 && !hudError(),"drain releases current HUD and clears overlay status");
        ID3D11Device* otherDevice=nullptr; ID3D11DeviceContext* otherContext=nullptr;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&otherDevice,nullptr,&otherContext)),"create second WARP device");
        left=Texture(device); right=Texture(otherDevice); set(left,right); frame(5,1); event(0); Check(status()==BridgeInvalidTextures,"different devices rejected");
        left->Release(); right->Release(); event(3); otherContext->Release(); otherDevice->Release();
        left=Texture(device); set(left,left); frame(6,1); event(0); Check(status()==BridgeInvalidTextures,"same texture for both eyes rejected"); left->Release(); event(3);
        left=Texture(device); right=Texture(device); set(left,right); frame(7,1); block();
        std::atomic<bool> waitEntered{false};
        bool timedOut=false;
        std::thread update([&] {
            waitEntered=blocked(2000)!=0;
            timedOut=!waitPose(7,1,1);
            frame(8,1); set(nullptr,nullptr); unblock();
        });
        event(0); update.join(); Check(waitEntered,"wait entered"); Check(status()==BridgeStaleFrame,"update during wait invalidates completed result");
        Check(timedOut,"blocked runtime wait cannot acknowledge a pending pose");
        Check(!waitPose(7,1,0) && !waitPose(8,1,0),"superseded callback cannot authorize old or new identity");
        diagnostics(&diag,sizeof(diag)); Check(diag.completedPoseGeneration==7 && diag.completedPoseFrame==1,"completed wait keeps original identity");
        left->Release(); right->Release(); event(3); diagnostics(&diag,sizeof(diag)); Check(diag.completedDrainGeneration==8,"updated generation drain acknowledged");
        uint64_t before=calls(1); event(1); Check(calls(1)==before,"queued submit after drain rejected"); event(3);
        // Startup/standby recovery keeps the same runtime, generation and owned
        // textures. Only a fresh, acknowledged valid pose can reach submission.
        left=Texture(device); right=Texture(device); set(left,right);
        configure(1,0,0,0,0); frame(9,1); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeInvalidPose && diag.poseWaitError==0 && diag.completedPoseGeneration==9 && diag.completedPoseFrame==1,"recoverable invalid pose has an exact successful wait acknowledgment");
        Check(waitPose(9,1,1)==1 && status()==BridgeInvalidPose,"callback completion preserves invalid pose status");
        event(1); Check(calls(1)==before,"first invalid recovery sample cannot submit");
        frame(9,2); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeInvalidPose && diag.completedPoseFrame==2,"fresh invalid pose acknowledgment advances without resetting runtime or textures");
        event(1); Check(calls(1)==before,"repeated invalid recovery sample cannot submit");
        const uint64_t pairsBeforeRecovery=diag.submittedPairs;
        configure(1,0,1,0,0); frame(9,3); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeOk && diag.poseWaitError==0 && diag.completedPoseFrame==3,"fresh valid pose reacquired within the same generation");
        event(1); diagnostics(&diag,sizeof(diag));
        Check(calls(1)==before+2 && diag.submittedPairs==pairsBeforeRecovery+1 && diag.completedSubmitGeneration==9 && diag.completedSubmitFrame==3,"only the valid reacquired sample submits one complete pair");
        auto mark=static_cast<void (__stdcall*)(int)>(Load<void* (*)()>(dll,"GetEyeTimingEventFunc")());
        auto read=Load<uint64_t (*)(uint64_t,double*,unsigned)>(dll,"ReadEyeGpuTiming");
        double ms[4]{};
        frame(9,4); event(0); mark(0); mark(2); event(1);
        frame(9,5); event(0);
        Check(!read(9,ms,4),"incomplete eye timing discarded");
        for(int i=0;i<6;++i) mark(i);
        event(1);
        context->Flush();
        uint64_t measured=0;
        for(uint64_t n=6;!measured && n<106;++n) {
            Sleep(1);
            frame(9,n); event(0);
            Check(!read(8,ms,4) && !read(9,ms,3),"GPU sample requires correct generation and buffer");
            measured=read(9,ms,4);
            event(1);
        }
        Check(measured==5 && !read(9,ms,4),"GPU timing belongs to a single submitted pair");
        for(double value:ms) Check(value>=0 && value<10000,"finite GPU timing");
        configure(1,0,1,0,104); frame(9,106); event(0);
        for(int i=0;i<6;++i) mark(i);
        event(1);
        configure(1,0,1,0,0); frame(9,107); event(0);
        Check(!read(9,ms,4),"failed submission cannot publish timing");
        double span[7]{};
        mark(8); mark(9); mark(2); event(1);
        frame(9,108); event(0);
        Check(!read(9,span,7),"mixed timing protocols discarded");
        for(int i=8;i<16;++i) mark(i);
        event(1); context->Flush();
        measured=0;
        for(uint64_t n=109;!measured && n<209;++n) {
            Sleep(1);
            frame(9,n); event(0);
            Check(!read(9,ms,4) && !read(8,span,7),"extended timing requires full buffer and generation");
            measured=read(9,span,7);
            event(1);
        }
        Check(measured==108 && !read(9,span,7),"one extended GPU result per submitted pair");
        for(double value:span) Check(value>=0 && value<10000,"finite extended GPU interval");
        frame(9,209); event(0); mark(8);
        left->Release(); right->Release(); event(3);
        Check(!waitPose(9,209,0),"drain invalidates matching pose completion");
        Check(!read(9,ms,4) && !read(9,span,7),"drain cancels incomplete query set");
        // Keep the producer's old pair alive across the drain, as Unity does.
        left=Texture(device); right=Texture(device);
        frame(10,1); set(left,right); event(0);
        Check(status()==BridgeOk,"pose ready before target loss");
        before=calls(1);
        frame(11,2); event(3); diagnostics(&diag,sizeof(diag));
        Check(diag.completedDrainGeneration==11,"resize drain acknowledged");
        auto* largerLeft=Texture(device,32); auto* largerRight=Texture(device,32);
        frame(12,1); set(largerLeft,largerRight); event(1);
        Check(calls(1)==before,"old pose cannot submit the larger pair");
        event(0); event(1); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeOk && diag.completedSubmitGeneration==12 && diag.completedSubmitFrame==1 &&
              calls(1)==before+2,"fresh wait submits exactly one resized pair");
        frame(13,2); event(3);
        auto claim=Load<WaitPose>(dll,"ClaimNextPose");
        frame(14,1); set(left,right); event(0);
        auto waits=calls(0);
        before=calls(1);
        for(uint64_t n=1;n<=8;++n) {
            event(SubmitAndWaitForNextPose);
            diagnostics(&diag,sizeof(diag));
            Check(diag.status==BridgeOk && diag.completedSubmitGeneration==14 && diag.completedSubmitFrame==n &&
                  calls(0)==waits+n && calls(1)==before+2*n,"one wait and one pair per handoff");
            Check(claim(13,n+1,0)<0 && claim(14,n+2,0)<0 && claim(14,n+1,16)<0,"reject unrelated claims");
            Check(claim(14,n+1,0)==1 && waitPose(14,n+1,0) && claim(14,n+1,0)<0,"claim exact next pose once");
        }
        configure(1,0,1,0,104); event(SubmitAndWaitForNextPose);
        Check(status()==104 && calls(0)==waits+8 && claim(14,10,0)<0,"partial pair never starts another wait");
        configure(1,0,1,0,0); frame(14,10); event(0);
        configure(1,0,0,0,0); event(SubmitAndWaitForNextPose);
        Check(status()==BridgeOk && claim(14,11,0)==1 && status()==BridgeInvalidPose,"tracking loss belongs to next pose");
        before=calls(1); event(1); Check(calls(1)==before,"invalid handoff cannot submit");
        configure(1,0,1,0,0); frame(14,12); event(0);
        configure(1,101,1,0,0); event(SubmitAndWaitForNextPose);
        Check(status()==BridgeOk && claim(14,13,0)==1 && waitError()==101 && status()==101,"wait failure separate from submit");
        configure(1,0,1,0,0); frame(14,14); event(0); event(SubmitAndWaitForNextPose);
        set(largerLeft,largerRight); set(left,right);
        Check(claim(14,15,0)<0,"texture revision change invalidates even after pointer restoration");
        frame(14,16); event(0); event(SubmitAndWaitForNextPose); event(3);
        Check(claim(14,17,0)<0,"drain discards completed unclaimed pose");
        frame(15,1); set(left,right); event(0); block();
        bool pending=false;
        std::thread invalidate([&] {
            waitEntered=blocked(2000)!=0;
            pending=claim(15,2,1)==0;
            frame(16,1); unblock();
        });
        event(SubmitAndWaitForNextPose); invalidate.join(); event(3);
        Check(waitEntered && pending && claim(15,2,0)<0 && !waitPose(16,1,0),"blocked handoff yields mutex and cannot cross drain");
        frame(17,1); set(left,right); event(0); event(SubmitAndWaitForNextPose);
        before=calls(1); event(1);
        Check(calls(1)==before && status()==BridgeStaleFrame,"duplicate submit cannot consume an unclaimed pose");
        frame(17,3); event(0); event(SubmitAndWaitForNextPose);
        frame(17,4);
        Check(claim(17,4,0)<0,"ordinary frame advance cannot adopt a reserved pose");
        event(0); Check(status()==BridgeDuplicateFrame,"discarded handoff cannot be waited twice");
        frame(17,5); event(0); event(SubmitAndWaitForNextPose);
        Check(claim(17,6,0)==1,"resume handoff before mirror");
        waits=calls(0); event(1);
        Load<void (*)(const char*)>(dll,"RequestMirrorCapture")("mirror-test.bmp");
        event(2);
        Check(Load<int (*)()>(dll,"GetMirrorStatus")()==BridgeRuntimeUnavailable &&
              calls(0)==waits && claim(17,7,0)<0,"ordinary submit retains mirror identity without prefetch");
        event(3);
        CheckD3D11PresentHook(dll, device);

        // Drain GPU completion fence, deferred-mirror drain wakeup, and OpenVR detach contract.
        {
            auto getDrainFences = Load<uint64_t (*)()>(dll, "TestGetDrainFenceCalls");
            auto resetDrainFences = Load<void (*)()>(dll, "TestResetDrainFenceCalls");
            auto getDetachCalls = Load<uint64_t (*)()>(dll, "TestGetOpenVrDetachCalls");
            auto resetDetachCalls = Load<void (*)()>(dll, "TestResetOpenVrDetachCalls");
            auto setTerminating = Load<void (*)(int)>(dll, "TestSetProcessTerminating");
            auto detachOpenVr = Load<int (__cdecl*)()>(dll, "UgevrDetachOpenVrRuntime");
            auto beginDeferred = Load<uint64_t (*)(const char*, const char*, uint64_t, uint64_t)>(dll, "BeginDeferredMirrorCapture");
            auto writeDeferred = Load<int (*)(uint64_t)>(dll, "WriteDeferredMirrorCapture");

            configure(1, 0, 1, 0, 0);
            resetDrainFences();
            resetDetachCalls();
            frame(25, 1); set(left, right); event(0); event(1);
            Check(detachOpenVr() == BridgeNotReady, "OpenVR detach refuses while eye textures are still bound");
            Check(getDetachCalls() == 0, "refused OpenVR detach does not call VR_Shutdown");

            // Drain (event 3) must wake a waiting deferred mirror worker promptly and execute a GPU fence.
            const uint64_t ticket = beginDeferred("drain-left.bmp", nullptr, 25, 99);
            Check(ticket != 0, "queue deferred mirror capture before drain");
            int deferredResult = 0;
            std::thread mirrorWaiter([&] { deferredResult = writeDeferred(ticket); });
            Sleep(25);
            event(3);
            mirrorWaiter.join();
            Check(deferredResult == BridgeDrained, "drain wakes waiting deferred mirror capture with BridgeDrained");
            auto fencedGeneration = Load<uint64_t (*)()>(dll, "GetFencedDrainGeneration");
            Check(fencedGeneration() == 25, "drain reports the exact GPU-fenced generation");
            Check(getDrainFences() == 1, "drain executes D3D11 GPU completion fence before releasing eye textures");

            // Process-termination guard refuses OpenVR detach under DLL_PROCESS_DETACH.
            setTerminating(1);
            Check(detachOpenVr() == BridgeProcessTerminating, "OpenVR detach refuses during process termination");
            Check(getDetachCalls() == 0, "process-terminating detach does not call VR_Shutdown");
            setTerminating(0);

            // Clean post-drain OpenVR detach succeeds once and is idempotent on repeat calls.
            Check(detachOpenVr() == BridgeOk, "post-drain OpenVR detach succeeds");
            Check(getDetachCalls() == 1, "post-drain OpenVR detach invokes shutdown once");
            Check(detachOpenVr() == BridgeOk && getDetachCalls() == 1, "repeated OpenVR detach is idempotent");
            configure(1, 0, 1, 0, 0);
        }

        largerLeft->Release(); largerRight->Release(); left->Release(); right->Release();
        std::thread wrongThread([&] { event(0); }); wrongThread.join(); Check(status()==BridgeWrongRenderThread,"wrong render thread rejected");
        context->ClearState(); context->Flush(); context->Release(); device->Release();
        FreeLibrary(dll); std::puts("PASS native external ABI: steady-state handoff, pose errors, invalid-to-valid reacquisition, invalid/null/replaced textures, generation/frame association, duplicate/partial pairs, concurrent update, COM ownership, empty/repeated drain, render thread, versioned diagnostics, D3D11 Present hook"); return 0;
    } catch(const std::exception& error) { std::fprintf(stderr,"FAIL: %s\n",error.what()); return 1; }
}
