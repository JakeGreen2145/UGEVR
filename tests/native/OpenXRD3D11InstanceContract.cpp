#include "OpenXRScriptedInstance.h"

int main() {
    uint64_t counter = 7;
    for (auto path : {L"", L"openxr_loader.dll", L"C:openxr_loader.dll", L"C:\\wrong.dll"}) {
        D3D11Instance owner(counter);
        Check(!owner.Load(path) && owner.Status().loaderError == ERROR_INVALID_NAME, "reject before load");
    }
    for (missing = 1; missing <= 26; ++missing) {
        trace.clear();
        lookups = 0;
        D3D11Instance owner(counter);
        Check(!owner.Open(Get, Fallback) && owner.Status().failure == XR_ERROR_FUNCTION_UNSUPPORTED &&
            owner.Status().failedCall && !owner.Status().ready && owner.Status().stopped, "missing dispatch");
        Check(trace == (missing <= 2 ? "" : missing == 3 ? "CFI" : "CI"), "lookup rollback");
    }
    missing = 0;
    for (auto name : {"extension", "growth", "create", "system", "mono", "count", "limits", "blend"}) {
        trace.clear();
        fault = name;
        D3D11Instance owner(counter);
        Check(!owner.Open(Get, Fallback) && owner.Status().failure && !owner.Open(Get, Fallback), name);
        Check(trace == (fault == "extension" || fault == "growth" ? "" : fault == "create" ? "C" : "CI"),
            "negotiation rollback");
    }
    Warp warp;
    auto texture = warp.Make(Color(2), 0);
    image = texture.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    for (auto name : {"color", "cleanup", ""}) {
        trace.clear();
        fault = name;
        {
            D3D11Instance owner(counter);
            Check(owner.Open(Get, Fallback) && owner.Status().ready && !owner.Open(Get, Fallback), "open once");
            Check(owner.CreateSession(warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) == (fault != "color"), "session");
            Check(!owner.CreateSession(warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) &&
                owner.Poll() == fault.empty(), "single owner");
            if (fault.empty()) {
                Source source;
                Check(owner.Session()->generation == 8 &&
                    owner.Run(8, 1, source).protocol.outcome == Outcome::Skipped, "frame dispatch");
            }
            if (fault == "color") Check(owner.Session()->reason == Stage::Color, "partial session");
            if (!fault.empty()) {
                owner.Stop();
                owner.Stop();
                Check(!owner.Poll() && owner.Session()->stopped && !owner.Status().ready &&
                    owner.Status().destroyInstance == (fault == "cleanup" ? XR_ERROR_INSTANCE_LOST : XR_SUCCESS),
                    "terminal status");
            }
        }
        Check(trace == (fault == "color" ? "CBSI" : "CPABSI") &&
            counter == (fault.empty() ? 8u : 7u), "child before parent");
    }
    puts("Offline D3D11 instance contract passed.");
}
