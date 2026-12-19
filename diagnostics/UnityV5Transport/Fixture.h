#pragma once
#include "../../src/V5RenderTransport.h"

extern "C" {
UNITY_INTERFACE_EXPORT int FixtureOptics();
UNITY_INTERFACE_EXPORT int FixtureFocus();
UNITY_INTERFACE_EXPORT int FixtureFocusGate(int block);
UNITY_INTERFACE_EXPORT int FixtureBind(ID3D12Resource*, ID3D12Resource*, UINT64);
UNITY_INTERFACE_EXPORT int FixtureRead(const ugevr::v5::Identity*);
UNITY_INTERFACE_EXPORT const char* FixtureReport();
UNITY_INTERFACE_EXPORT int FixtureDrain();
UNITY_INTERFACE_EXPORT int FixtureSkip();
UNITY_INTERFACE_EXPORT void FixtureQueue(unsigned visible, XrStructureType terminal);
UNITY_INTERFACE_EXPORT unsigned FixtureEventsBeforeWait();
UNITY_INTERFACE_EXPORT int FixtureDelay(ID3D12Fence*);
}

struct Snapshot {
    ugevr::v5::Identity id;
    DWORD issuer, boot, render, marker;
    unsigned callbacks;
    UINT64 before, submitted, observed;
    bool idle, closed;
};
Snapshot Inspect();
