#include "OpenXRWarp.h"
#include "../../src/OpenXRD3D11Handoff.h"

using namespace ugevr::openxr;
using Event = void (__stdcall *)(int, void*);
extern "C" {
__declspec(dllimport) Event UgevrXr11Event();
__declspec(dllimport) void* UgevrXr11Create(const wchar_t*, Texture*, DXGI_FORMAT);
__declspec(dllimport) int UgevrXr11Tick(void*);
__declspec(dllimport) int UgevrXr11Take(void*, Prediction*);
__declspec(dllimport) int UgevrXr11Queue(void*, const Frame*, Texture*, Texture*);
__declspec(dllimport) int UgevrXr11Stop(void*);
__declspec(dllimport) int UgevrXr11Release(void*);
}

template<class T> T Load(HMODULE dll, const char* name) {
    auto fn = GetProcAddress(dll, name);
    Check(fn != nullptr, name);
    T result;
    memcpy(&result, &fn, sizeof(result));
    return result;
}

ComPtr<Texture> Square(Warp& warp, int center) {
    auto desc = Color(1);
    desc.Width = desc.Height = 256;
    std::vector<uint32_t> pixels(256 * 256, 0xff000000);
    if (center) {
        for (int y = 115; y < 141; ++y)
            for (int x = center - 12; x <= center + 13; ++x)
                pixels[y * 256 + x] = 0xffffffff;
    }
    ComPtr<Texture> texture;
    D3D11_SUBRESOURCE_DATA data{pixels.data(), 256 * 4};
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, &data, &texture)), "eye texture");
    return texture;
}

int wmain(int argc, wchar_t** argv) {
    Check(argc == 3, "absolute loader path and case");
    auto dll = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    Check(dll != nullptr, "load local probe");
    auto bind = Load<int (__cdecl *)(Texture*)>(dll, "ProbeBind");
    auto read = Load<int (__cdecl *)(uint64_t*, uint64_t*, uint64_t*, int*)>(dll, "ProbeRead");
    const bool stopEarly = !wcscmp(argv[2], L"focus-stop");
    const bool staleEye = !wcscmp(argv[2], L"focus-stale");
    const bool focus = stopEarly || staleEye || !wcscmp(argv[2], L"focus");
    auto enable = Load<int (__cdecl *)()>(dll, "ProbeEnableFocusCycle");
    auto counts = Load<int (__cdecl *)(unsigned*, unsigned*, unsigned*)>(dll, "ProbeReadFocus");
    if (focus) Check(enable() && !enable(), "enable cycle once");
    Warp warp;
    auto left = Square(warp, 124), right = Square(warp, 103);
    Check(!bind(nullptr) && bind(left.Get()) == 1 && !bind(right.Get()), "bind once");
    auto host = UgevrXr11Create(argv[1], left.Get(), DXGI_FORMAT_R8G8B8A8_UNORM);
    auto render = UgevrXr11Event();
    Check(host && render, "create host");
    Prediction p{};
    int64_t previous = 0;
    auto tick = [&] {
        int event = UgevrXr11Tick(host);
        Check(event < 0, "tick");
        render(event, host);
    };
    auto predict = [&] {
        tick();
        Check(UgevrXr11Take(host, &p) && p.width == 256 && p.height == 256 &&
            p.left.pose.position.x == -.032f && p.right.pose.position.x == .032f &&
            p.frame.displayTime > previous, "stereo prediction");
        previous = p.frame.displayTime;
    };
    auto submit = [&] {
        predict();
        int ticket = UgevrXr11Queue(host, &p.frame, left.Get(), right.Get());
        Check(ticket > 0, "queue");
        render(ticket, host);
    };
    tick();
    Check(!UgevrXr11Take(host, &p), "idle");
    if (focus) {
        Frame prior{};
        for (int i = 0; i < 8; ++i) {
            if (i == 5) {
                tick();
                Check(!UgevrXr11Take(host, &p), "no prediction during non-rendering interval");
                if (stopEarly) break;
            }
            predict();
            const auto period = i + 1 + (i >= 5 ? 1 : 0);
            Check(p.frame.number == static_cast<uint64_t>(period + 1) &&
                p.frame.displayTime == period * 11111111LL && p.frame.generation == 1, "focus identity");
            if (i == 5)
                Check(!UgevrXr11Queue(host, &prior, left.Get(), right.Get()), "expired pre-gap identity");
            if (!(staleEye && i == 5)) {
                left = Square(warp, 124 + 4*i);
                right = Square(warp, 103 + 4*i);
            }
            prior = p.frame;
            int ticket = UgevrXr11Queue(host, &p.frame, left.Get(), right.Get());
            Check(ticket > 0, "queue focus projection");
            render(ticket, host);
        }
        unsigned visible{}, empty{}, resumed{};
        Check(!counts(&visible, &empty, &resumed) && UgevrXr11Stop(host) && !UgevrXr11Tick(host),
            "stop prevents recovery");
        render(0, host);
        Check(UgevrXr11Release(host) && counts(&visible, &empty, &resumed), "drain cycle");
        uint64_t total{}, valid{}, time{};
        int error{};
        Check(read(&total, &valid, &time, &error) && total == (stopEarly ? 5u : 8u) &&
            valid == total - (staleEye ? 1u : 0u) && time == static_cast<uint64_t>(previous) &&
            error == (staleEye ? 5 : 0), "focus pixel evidence");
        Check(visible == (stopEarly ? 1u : 2u) && empty == 1 && resumed == (stopEarly ? 0u : 2u),
            "focus transitions");
        std::printf("%ls: visible=%u empty=%u resumed=%u valid=%llu error=%d\n",
            argv[2], visible, empty, resumed, valid, error);
        FreeLibrary(dll);
        return 0;
    }
    predict(); // abandoned at the next tick
    submit();
    int expected = 0;
    const bool stale = !wcscmp(argv[2], L"stale");
    if (!stale) {
        left = Square(warp, 128);
        right = Square(warp, 107);
    }
    if (stale) expected = 5;
    else if (!wcscmp(argv[2], L"swapped")) { left.Swap(right); expected = 5; }
    else if (!wcscmp(argv[2], L"blank")) { right = Square(warp, 0); expected = 6; }
    else if (!wcscmp(argv[2], L"duplicate")) { right = Square(warp, 128); expected = 6; }
    else Check(!wcscmp(argv[2], L"valid"), "known case");
    submit();
    left = Square(warp, 132);
    right = Square(warp, 111);
    submit(); // a later good frame must not mask the earlier failure
    auto last = static_cast<uint64_t>(previous);
    predict(); // abandoned by drain
    Check(UgevrXr11Stop(host) && !UgevrXr11Release(host), "pending drain");
    render(0, host);
    Check(UgevrXr11Release(host) == 1, "verified drain");
    uint64_t submitted{}, pairs{}, time{};
    int error = -1;
    Check(read(&submitted, &pairs, &time, &error) == 1, "read after host unload");
    std::printf("%ls: submitted=%llu pairs=%llu time=%llu failure=%d\n", argv[2], submitted, pairs, time, error);
    Check(submitted == 3 && pairs == (expected ? 2u : 3u) && time == last && error == expected, "probe result");
    FreeLibrary(dll);
}
