#pragma once
#include <d3d12.h>
#include <IUnityGraphics.h>

namespace v5copy {
struct Ticket {
    UnityRenderingEventAndData callback;
    int eventId;
    void* token;
};
struct Eyes {
    ID3D12Resource* left;
    ID3D12Resource* right;
};
enum class Result { Unknown, Scheduled, Pending, Ready, Canceled, Failed, Uncertain };
#ifdef UGEVR_V5_MONO
// Internal to the Mono DLL. Only the opted-in instance may supply Unity's
// exact linear RGBA8 view contract for typeless backing textures.
bool AcceptsUnity4x(UINT64 generation, Eyes inputs, DXGI_FORMAT format);
Ticket StageUnity4x(UINT64 generation, Eyes inputs, DXGI_FORMAT format);
#endif
}

// Native MSVC x64 ABI. Ready transfers one reference per eye to the caller.
extern "C" {
UNITY_INTERFACE_EXPORT UINT64 V5Generation();
UNITY_INTERFACE_EXPORT v5copy::Ticket V5Stage(UINT64 generation, v5copy::Eyes inputs, DXGI_FORMAT format);
#ifndef UGEVR_V5_PLAYER
// Standalone native host only. Both 4x sources must match the typed linear RGBA8 or BGRA8 format.
UNITY_INTERFACE_EXPORT v5copy::Ticket V5Resolve4x(UINT64 generation, v5copy::Eyes inputs, DXGI_FORMAT format);
#endif
UNITY_INTERFACE_EXPORT v5copy::Result V5Take(void* token, v5copy::Eyes* output);
UNITY_INTERFACE_EXPORT bool V5Cancel(void* token, bool provenDiscard);
UNITY_INTERFACE_EXPORT bool V5Drain(bool shutdown);
}
