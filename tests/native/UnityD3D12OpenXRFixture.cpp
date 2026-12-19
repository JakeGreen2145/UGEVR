#include "OpenXRD3D12SessionScript.h"
#include "../../src/UnityD3D12OpenXR.h"

void GetXRBinding(ID3D12Device*&, ID3D12CommandQueue*&, ID3D12Resource*&, ID3D12Resource*&);
static_assert(sizeof(XRStatus) == 160 && offsetof(XRStatus, phase) == 120 && offsetof(XRStatus, failure) == 156);

namespace {
Resource images[2];
ID3D12Resource *leftEye, *rightEye;
void* joined;
bool denyQueue;

bool Access(void*, ID3D12CommandQueue* queue, const Frame& frame, const Texture* pair) {
    CHECK(queue == expectedQueue);
    if (!pair) return !denyQueue;
    CHECK(frame.displayTime == script.time && frame.number && frame.generation);
    return pair[0].resource == leftEye && pair[1].resource == rightEye &&
        pair[0].state == rt && pair[1].state == rt;
}

XROwner owner{Get, Fallback, nullptr, Access, [](void*, void* token) { return joined && joined == token; }};
}

#define FIXTURE extern "C" __declspec(dllexport)
FIXTURE XROwner* PrepareXR() {
    GetXRBinding(expectedDevice, expectedQueue, leftEye, rightEye);
    for (int i = 0; i < 2; ++i) {
        images[i] = Texture2D(expectedDevice, 2);
        script.images[i] = images[i].Get();
        Paint(expectedDevice, expectedQueue, script.images[i], 2);
    }
    nextState = XR_SESSION_STATE_READY;
    script.time = 500;
    script.release = XR_SUCCESS;
    trace.clear();
    joined = nullptr;
    return &owner;
}

FIXTURE void FailDestroyXR() { fault = "cleanup"; }
FIXTURE void DenyQueueXR(int deny) { denyQueue = deny != 0; }
FIXTURE void FailReleaseXR() { script.release = XR_ERROR_RUNTIME_FAILURE; }

FIXTURE void DrawXR(int delayed) {
    CHECK(script.calls == "WBL");
    script.index = delayed ? 0 : 1;
    script.verifyDevice = delayed ? nullptr : expectedDevice;
    script.verifyQueue = expectedQueue;
    Paint(expectedDevice, expectedQueue, leftEye, 0);
    Paint(expectedDevice, expectedQueue, rightEye, 1);
}

FIXTURE void TraceXR(const char* calls, void* token) {
    CHECK(script.calls == calls);
    script.calls.clear();
    if (token) {
        CHECK(trace == "CSI");
        joined = token;
    }
}

FIXTURE void PixelsXR(int index) {
    for (UINT eye = 0; eye < 2; ++eye) {
        Verify(expectedDevice, expectedQueue, script.images[index], eye, eye);
        if (index == 1) Verify(expectedDevice, expectedQueue, script.images[0], eye, 2);
    }
    script.time += 100;
}
