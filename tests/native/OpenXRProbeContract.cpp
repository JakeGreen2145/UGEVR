#include "OpenXRWarp.h"
#include "../../src/OpenXRD3D11Handoff.h"

using namespace ugevr::openxr;
using Event = void (__stdcall *)(int, void*);
extern "C" {
__declspec(dllimport) Event UgevrXr11Event();
__declspec(dllimport) void* UgevrXr11Create(const wchar_t*, Texture*, DXGI_FORMAT);
__declspec(dllimport) void* UgevrXr11CreateLinearScene(const wchar_t*, Texture*);
__declspec(dllimport) void* UgevrXr11CreateWithDepth(const wchar_t*, Texture*, int);
__declspec(dllimport) const char* UgevrXr11DepthWrite(void*, int*, int*);
__declspec(dllimport) int UgevrXr11DepthState(void*, int*);
__declspec(dllimport) int UgevrXr11QueueWithDepth(void*, const Frame*, Texture*, Texture*,
    Texture*, Texture*, float, float, uint32_t);
__declspec(dllimport) int UgevrXr11QueueLinearRGBA8(void*, const Frame*, Texture*, Texture*);
__declspec(dllimport) int UgevrXr11Tick(void*);
__declspec(dllimport) int UgevrXr11Take(void*, Prediction*);
__declspec(dllimport) int UgevrXr11Queue(void*, const Frame*, Texture*, Texture*);
struct LossStatus {
    uint64_t generation, finished, abandoned;
    int phase, tick, state, restart, reason, outcome;
    DWORD loaderError;
    int failure, color, space, session, instance;
    const char* failedCall;
};
static_assert(sizeof(LossStatus) == 80);
__declspec(dllimport) int UgevrXr11Read(void*, LossStatus*);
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

#include "OpenXRProbePixels.h"

ComPtr<Texture> DepthSquare(Warp& warp, int center, bool wide, double distance = .395) {
    auto desc = Color(1, wide ? DXGI_FORMAT_R32G8X24_TYPELESS : DXGI_FORMAT_R24G8_TYPELESS);
    desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    desc.Width = desc.Height = 256;
    const UINT stride = wide ? 2 : 1;
    std::vector<uint32_t> pixels(256 * 256 * stride);
    const float sample = static_cast<float>(.05 * (10 - distance) / (distance * (10 - .05)));
    uint32_t raw = static_cast<uint32_t>(sample * 16777215 + .5);
    if (wide) memcpy(&raw, &sample, sizeof(raw));
    for (int y = 115; y < 141; ++y)
        for (int x = center - 12; x <= center + 13; ++x)
            pixels[(y * 256 + x) * stride] = raw;
    ComPtr<Texture> texture;
    D3D11_SUBRESOURCE_DATA data{pixels.data(), 256 * stride * 4, 0};
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, &data, &texture)), "depth marker");
    return texture;
}

int wmain(int argc, wchar_t** argv) {
    Check(argc == 3, "absolute loader path and case");
    auto dll = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    Check(dll != nullptr, "load local probe");
    auto bind = Load<int (__cdecl *)(Texture*)>(dll, "ProbeBind");
    auto read = Load<int (__cdecl *)(uint64_t*, uint64_t*, uint64_t*, int*)>(dll, "ProbeRead");
    const bool cancelRestart = !wcscmp(argv[2], L"restart-stop");
    const bool restart = cancelRestart || !wcscmp(argv[2], L"restart");
    const bool stopEarly = cancelRestart || !wcscmp(argv[2], L"focus-stop");
    const bool staleEye = !wcscmp(argv[2], L"focus-stale");
    const bool focus = restart || stopEarly || staleEye || !wcscmp(argv[2], L"focus");
    auto enable = Load<int (__cdecl *)()>(dll, "ProbeEnableFocusCycle");
    auto counts = Load<int (__cdecl *)(unsigned*, unsigned*, unsigned*)>(dll, "ProbeReadFocus");
    auto enableRestart = Load<int (__cdecl *)()>(dll, "ProbeEnableRestartCycle");
    auto sessions = Load<int (__cdecl *)(unsigned*, unsigned*)>(dll, "ProbeReadRestart");
    if (restart) Check(enableRestart() && !enable() && !enableRestart(), "exclusive restart cycle");
    else if (focus) Check(enable() && !enable() && !enableRestart(), "enable cycle once");
    const bool loss = !wcscmp(argv[2], L"session-loss");
    const bool overlap = !wcscmp(argv[2], L"local-overlap");
    const bool local = overlap || !wcscmp(argv[2], L"local-change");
    if (local) {
        auto arm = Load<int (__cdecl *)(unsigned)>(dll, "ProbeEnableLocal");
        Check(!arm(3) && arm(overlap ? 2u : 1u) && !arm(1), "bounded LOCAL scenario");
    }
    if (loss) {
        auto arm = Load<int (__cdecl *)()>(dll, "ProbeEnableLossCycle");
        Check(arm() && !arm() && !enable() && !enableRestart(), "exclusive loss cycle");
    }
    const bool color = !wcsncmp(argv[2], L"color-", 6);
    const bool gamma = color && wcsstr(argv[2], L"gamma");
    const bool alpha = color && wcsstr(argv[2], L"alpha");
    const bool wrongEye = color && wcsstr(argv[2], L"eye");
    const unsigned offer = color ? static_cast<unsigned>(_wtoi(argv[2] + 6)) : 0;
    auto armColor = Load<int (__cdecl *)(unsigned)>(dll, "ProbeEnableColor");
    if (color) Check(!armColor(10) && armColor(offer) && !armColor(offer) && !enable() && !enableRestart(),
        "exclusive color setup");
    Warp warp;
    auto left = Square(warp, 124), right = Square(warp, 103);
    Check(!bind(nullptr) && bind(left.Get()) == 1 && !bind(right.Get()), "bind once");
    const bool depth = !wcsncmp(argv[2], L"depth-", 6);
    auto host = depth ? UgevrXr11CreateWithDepth(argv[1], left.Get(), 0) :
        color && !gamma ? UgevrXr11CreateLinearScene(argv[1], left.Get()) :
        UgevrXr11Create(argv[1], left.Get(), DXGI_FORMAT_R8G8B8A8_UNORM);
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
    if (depth) {
        auto verified = Load<int (__cdecl *)()>(dll, "ProbeDepthVerified");
        const bool swapped = !wcscmp(argv[2], L"depth-swapped");
        const bool forward = !wcscmp(argv[2], L"depth-forward");
        const bool expired = !wcscmp(argv[2], L"depth-expired");
        const bool wide = !wcscmp(argv[2], L"depth-float");
        const bool refused = !wcscmp(argv[2], L"depth-refused");
        const bool scaled = !wcsncmp(argv[2], L"depth-scale-", 12);
        const bool identity = !wcscmp(argv[2], L"depth-scale-identity");
        const bool baked = !wcscmp(argv[2], L"depth-scale-baked");
        const bool omitSkip = !wcscmp(argv[2], L"depth-scale-no-skip");
        const bool mismatch = swapped || forward || expired || refused || identity || baked;
        for (int i = 0; i < 8; ++i) {
            predict();
            left = Square(warp, 124 + 4*i);
            right = Square(warp, 103 + 4*i);
            auto dl = DepthSquare(warp, 124 + 4*i, wide, baked ? .49375 : .395);
            auto dr = DepthSquare(warp, 103 + 4*i - (expired && i == 1 ? 4 : 0), wide || refused);
            if (swapped) dl.Swap(dr);
            int ticket = UgevrXr11QueueWithDepth(host, &p.frame, left.Get(), right.Get(),
                dl.Get(), dr.Get(), scaled && !identity ? .0625f : .05f,
                scaled && !identity ? 12.5f : 10.f, forward ? 0u : 1u);
            Check(ticket > 0, "depth ticket");
            render(ticket, host);
            LossStatus state{};
            Check(UgevrXr11Read(host, &state), "depth write state");
            int lf{}, rf{};
            auto reason = UgevrXr11DepthWrite(host, &lf, &rf);
            Check(reason && !strcmp(reason, refused ? "depth-format" : "none") &&
                lf == (wide ? 19 : 44) && rf == (wide || refused ? 19 : 44), "source formats and refusal");
            Check((state.outcome == static_cast<int>(Outcome::WriteFailed)) == refused, "write outcome");
            if (refused) Check(!state.failedCall && state.failure == INT_MIN &&
                state.restart == static_cast<int>(Restart::Session), "empty end after released write refusal");
            if (mismatch && i == (expired ? 1 : 0)) break;
        }
        if (scaled && !mismatch) {
            predict();
            if (!omitSkip) {
                int skip = UgevrXr11Queue(host, &p.frame, nullptr, nullptr);
                Check(skip > 0, "stale calibration skip");
                render(skip, host);
                tick();
            }
        }
        Check(!verified() && UgevrXr11Stop(host), "depth stop");
        render(0, host);
        LossStatus final{};
        int destroyed{};
        Check(UgevrXr11Read(host, &final) && final.phase == 5 && !final.color && !final.space &&
            !final.session && !final.instance && UgevrXr11DepthState(host, &destroyed) == 1 &&
            !destroyed, "depth and color cleanup independent of observation");
        uint64_t submitted{}, valid{}, time{};
        int error{};
        Check(UgevrXr11Release(host) && read(&submitted, &valid, &time, &error), "depth drain and read");
        Check(verified() == !mismatch && error == (refused ? 4 : swapped || baked ? 5 : forward || identity ? 3 : expired ? 6 : 0) &&
            valid == (expired ? 1u : mismatch ? 0u : 8u), "depth receipt");
        if (scaled) {
            auto observed = Load<int (__cdecl *)(float*,float*,unsigned*,unsigned*)>(dll, "ProbeScaledDepth");
            float n{}, f{};
            unsigned raw{}, samples{};
            Check(observed(&n, &f, &raw, &samples) == (!mismatch && !omitSkip), "scale receipt");
            if (!mismatch && !omitSkip) {
                Check(n == .0625f && f == 12.5f && samples == 7056 && raw &&
                      final.tick == 11 && final.finished == 11 && final.outcome == static_cast<int>(Outcome::Skipped),
                      "scaled endpoints, coverage and final skip");
                std::printf("scaled raw=%u samples=%u\n", raw, samples);
            }
        }
        std::printf("%ls: valid=%llu error=%d\n", argv[2], valid, error);
        FreeLibrary(dll);
        return 0;
    }
    if (local) {
        submit();
        const auto old = p.frame;
        tick();
        LossStatus s{};
        Check(!UgevrXr11Take(host, &p) && UgevrXr11Read(host, &s), "no prediction at boundary");
        Check(overlap ? s.phase == 3 && s.generation == 0 && s.reason == 13 && s.restart == 1 :
            s.phase == 2 && s.generation == 2 && s.outcome == 4, "LOCAL boundary status");
        if (!overlap) {
            for (int i = 1; i < 8; ++i) {
                tick();
                Check(UgevrXr11Take(host, &p) && p.frame.generation == 2 &&
                    p.frame.displayTime == (i + 2) * 11111111LL &&
                    p.left.pose.position.x == -.032f + .125f && p.right.pose.position.x == .032f + .125f,
                    "changed pose and generation");
                auto stale = p.frame;
                stale.generation = old.generation;
                Check(!UgevrXr11Queue(host, &stale, left.Get(), right.Get()), "old generation refusal");
                left = Square(warp, 124 + 4*i);
                right = Square(warp, 103 + 4*i);
                const int ticket = UgevrXr11Queue(host, &p.frame, left.Get(), right.Get());
                Check(ticket > 0, "queue recalibrated pair");
                render(ticket, host);
            }
        }
        Check(UgevrXr11Stop(host), "stop LOCAL");
        render(0, host);
        Check(UgevrXr11Read(host, &s) && s.phase == 5 && !s.color && !s.space && !s.session &&
            !s.instance && UgevrXr11Release(host), "clean LOCAL drain");
        auto receipt = Load<int (__cdecl *)(unsigned*, unsigned*)>(dll, "ProbeReadLocal");
        unsigned events{}, empty{};
        uint64_t total{}, valid{}, time{};
        int error{};
        Check(receipt(&events, &empty) && events == (overlap ? 2u : 1u) && empty == (overlap ? 0u : 1u) &&
            read(&total, &valid, &time, &error) && total == (overlap ? 1u : 8u) && valid == total &&
            time == (overlap ? 11111111ULL : 99999999ULL) && !error, "LOCAL oracle");
        std::printf("LOCAL events=%u empty=%u pairs=%llu\n", events, empty, valid);
        FreeLibrary(dll);
        return 0;
    }
    if (color) {
        auto receipt = Load<int (__cdecl *)(unsigned*, unsigned*, unsigned*)>(dll, "ProbeReadColor");
        unsigned actual{}, a{}, b{};
        Check(!receipt(&actual, &a, &b), "no early color result");
        const bool refuse = offer == 87 || (gamma && offer != 28);
        LossStatus s{};
        if (refuse) {
            Check(UgevrXr11Read(host, &s) && s.phase == 3 && s.reason == 15 && s.failure == -26 &&
                !s.generation && !s.finished && s.tick == 1 && s.outcome == 0 && s.restart == 1 &&
                !s.loaderError && !s.failedCall, "refused before prediction");
        } else {
            for (int i = 0; i < 8; ++i) {
                predict();
                left = Square(warp, 124 + 4*i, 256, 0x49c08020);
                right = Square(warp, 103 + 4*i, 256, i == 3 && alpha ? 0xff6040a0 :
                    i == 3 && wrongEye ? 0x49c08020 : 0xb56040a0);
                int ticket = UgevrXr11QueueLinearRGBA8(host, &p.frame, left.Get(), right.Get());
                Check(ticket > 0, "queue color");
                render(ticket, host);
            }
        }
        Check(UgevrXr11Stop(host), "stop color");
        render(0, host);
        Check(UgevrXr11Read(host, &s) && s.phase == 5 && !s.session && !s.instance &&
            s.color == (refuse ? INT_MIN : 0) && s.space == s.color && UgevrXr11Release(host), "color drain");
        uint64_t total{}, valid{}, time{};
        int error{};
        Check(receipt(&actual, &a, &b) && actual == (refuse ? 0 : offer) &&
            read(&total, &valid, &time, &error) && total == (refuse ? 0u : 8u) &&
            valid == total - (alpha || wrongEye ? 1u : 0u) && error == (alpha || wrongEye ? 6 : 0) &&
            time == total * 11111111ULL, "color oracle");
        std::printf("offer=%u selected=%u left=%08X right=%08X valid=%llu error=%d\n",
            offer, actual, a, b, valid, error);
        FreeLibrary(dll);
        return 0;
    }
    if (loss) {
        auto receipt = Load<int (__cdecl *)(unsigned*, unsigned*, unsigned*)>(dll, "ProbeReadLoss");
        unsigned created{}, lost{}, drained{};
        uint64_t total{}, valid{}, time{};
        int error{};
        for (unsigned i = 1; i <= 2; ++i) {
            if (i == 2) {
                left = Square(warp, 128);
                right = Square(warp, 107);
                host = UgevrXr11Create(argv[1], left.Get(), DXGI_FORMAT_R8G8B8A8_UNORM);
                Check(host != nullptr, "loss replacement");
                tick();
            }
            submit();
            Check(p.frame.generation == i && p.frame.number == 2 && p.frame.displayTime == i * 11111111LL,
                  "loss frame identity");
            tick();
            LossStatus s{};
            Check(UgevrXr11Read(host, &s) && s.phase == 3 && !s.generation && s.tick == 3 &&
                  s.state == 7 && s.restart == 1 && s.reason == 9 && s.outcome == 13 && s.finished == 2 &&
                  !s.loaderError && !s.failedCall && s.failure == INT_MIN, "post-submit loss");
            Check(!receipt(&created, &lost, &drained) && UgevrXr11Stop(host), "no early receipt");
            render(0, host);
            Check(UgevrXr11Read(host, &s) && s.phase == 5 && !s.color && !s.space && !s.session &&
                  !s.instance && s.restart == 1 && s.reason == 9 && s.outcome == 13 &&
                  UgevrXr11Release(host), "full loss cleanup");
            Check(receipt(&created, &lost, &drained) && created == i && lost == i && drained == i &&
                  read(&total, &valid, &time, &error) && !error && total == i && valid == i &&
                  time == i * 11111111ULL, "loss pixels and teardown");
        }
        std::puts("session loss: two valid owners, generation change and two complete drains");
        FreeLibrary(dll);
        return 0;
    }
    if (!wcscmp(argv[2], L"resize")) {
        auto resize = Load<int (__cdecl *)()>(dll, "ProbePrepareResize");
        Check(!resize(), "reject live resize");
        void* retired = host;
        Frame first{};
        for (int i = 0; i < 8; ++i) {
            if (i == 4) {
                predict(); // last unused prediction belongs to the first owner
                Check(UgevrXr11Stop(host) && !UgevrXr11Release(host) && !resize(), "require drain");
                render(0, host);
                Check(!UgevrXr11Create(argv[1], left.Get(), DXGI_FORMAT_R8G8B8A8_UNORM),
                    "unreleased slot excludes replacement");
                Check(UgevrXr11Release(host) && resize() && !resize(), "prepare replacement once");
                host = UgevrXr11Create(argv[1], left.Get(), DXGI_FORMAT_R8G8B8A8_UNORM);
                Check(host && host != retired, "replacement token");
                tick();
                Check(!UgevrXr11Take(host, &p), "replacement idle");
            }
            const unsigned height = i < 4 ? 256 : 320;
            tick();
            Check(UgevrXr11Take(host, &p) && p.width == 256 && p.height == height &&
                p.frame.generation == (i < 4 ? 1u : 2u) && p.frame.number == static_cast<unsigned>(i%4 + 2) &&
                p.frame.displayTime == (i + (i < 4 ? 1 : 2)) * 11111111LL, "replacement prediction");
            if (i == 0) first = p.frame;
            if (i == 4) {
                first.displayTime = p.frame.displayTime;
                Check(!UgevrXr11Queue(host, &first, left.Get(), right.Get()), "stale resize generation");
            }
            left = Square(warp, 124 + i*4, height);
            right = Square(warp, 103 + i*4, height);
            int ticket = UgevrXr11Queue(host, &p.frame, left.Get(), right.Get());
            Check(ticket == i%4 + 1, "owner-local completion ticket");
            if (i == 4) {
                const auto retained = References(left.Get());
                render(ticket, retired);
                render(0, retired);
                Check(References(left.Get()) == retained && !UgevrXr11Tick(retired), "late owner callback");
            }
            render(ticket, host);
        }
        tick();
        Check(UgevrXr11Stop(host), "replacement stop");
        render(0, host);
        uint64_t total{}, valid{}, time{};
        int error{};
        Check(UgevrXr11Release(host) && read(&total, &valid, &time, &error) && !error &&
            total == 8 && valid == 8 && time == 99999999, "resized readback");
        std::puts("resize: 256x256 to 256x320, 8 valid pairs, retired token refused");
        FreeLibrary(dll);
        return 0;
    }
    if (focus) {
        Frame prior{};
        for (int i = 0; i < 8; ++i) {
            if (i == 5) {
                tick();
                Check(!UgevrXr11Take(host, &p), "no prediction during non-rendering interval");
                if (restart) {
                    tick(); // STOPPING
                    Check(!UgevrXr11Take(host, &p), "no prediction after end session");
                    tick(); // IDLE
                    Check(!UgevrXr11Take(host, &p), "no prediction during restart");
                    if (!cancelRestart) {
                        tick(); // READY
                        Check(!UgevrXr11Take(host, &p), "no projection on restart begin");
                        tick(); // SYNCHRONIZED
                        Check(!UgevrXr11Take(host, &p), "no projection before visibility");
                    }
                }
                if (stopEarly) break;
            }
            predict();
            const bool replaced = restart && i >= 5;
            const auto period = i + 1 + (replaced ? 3 : i >= 5 ? 1 : 0);
            Check(p.frame.number == static_cast<uint64_t>(period + (replaced ? 3 : 1)) &&
                p.frame.displayTime == period * 11111111LL && p.frame.generation == (replaced ? 2u : 1u),
                "cycle identity");
            if (restart && i == 5) {
                Frame staleGeneration = p.frame;
                staleGeneration.generation = prior.generation;
                Check(!UgevrXr11Queue(host, &staleGeneration, left.Get(), right.Get()),
                    "old generation with current frame number and time");
            }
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
        if (restart) {
            unsigned begins{}, ends{};
            Check(sessions(&begins, &ends) && begins == (stopEarly ? 1u : 2u) && ends == 1,
                "restart begin and end counts");
        }
        Check(visible == (stopEarly ? 1u : 2u) && empty == (restart && !stopEarly ? 3u : 1u) &&
            resumed == (stopEarly ? 0u : 2u),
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
