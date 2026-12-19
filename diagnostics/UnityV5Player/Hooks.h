#pragma once
#include "../UnityV5Copy/Copy.h"

namespace probe {
void Initialize(IUnityInterfaces*);
bool Shutdown();
bool Accepts(UINT64 generation, v5copy::Eyes, DXGI_FORMAT);
bool Delivered();
void Submitted(UINT64 before, UINT64 value);
void Observed(UINT64 completed);
}
