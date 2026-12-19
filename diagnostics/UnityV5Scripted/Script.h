#pragma once
#include "../UnityV5Copy/Copy.h"

namespace scripted {
struct Identity {
    UINT64 generation, number;
    INT64 time;
    UINT64 revision, epoch;
};
v5copy::Ticket Stage(UINT64 epoch, v5copy::Eyes pair);
int Finish(v5copy::Result& state);
bool Stop();
const char* Evidence();
bool Read(ID3D12CommandQueue*, ID3D12Resource*);
}

extern "C" {
UNITY_INTERFACE_EXPORT int ProbePredict(ID3D12Resource* left, ID3D12Resource* right, UINT64 revision, scripted::Identity* identity);
UNITY_INTERFACE_EXPORT int ProbeValidate(const scripted::Identity* identity, UINT64 revision);
}
