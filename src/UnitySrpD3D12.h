#pragma once
#include <IUnityGraphics.h>
#include <d3d12.h>
#include <cstdint>

enum class SrpStep : int { Boot = 1, Bind, Stage, Abort, Direct, Close };
enum class SrpStatus : int { Pending, Ready, FramePending, Pixels, Aborted, Failed, Closed };
struct SrpRequest {
    UnityRenderingEventAndData callback;
    int id;
    void* token;
};
struct SrpProof {
    UINT64 device, queue, luid, unityFence, unityValue, directFence, directValue;
    UINT64 offer, operation, unityCompleted, directCompleted;
};
#ifdef UGEVR_SRP_BUILD
#define SRP_API extern "C" UNITY_INTERFACE_EXPORT
#else
#define SRP_API extern "C"
#endif
SRP_API SrpRequest UNITY_INTERFACE_API SrpPost(SrpStep step);
SRP_API bool UNITY_INTERFACE_API SrpOffer(ID3D12Resource* left, ID3D12Resource* right, UINT width, UINT height);
SRP_API bool UNITY_INTERFACE_API SrpConfirmOffer();
SRP_API bool UNITY_INTERFACE_API SrpCancelOffer();
SRP_API SrpStatus UNITY_INTERFACE_API SrpRead(SrpProof* proof);
SRP_API bool UNITY_INTERFACE_API SrpPixels(UINT eye, void* packed, UINT bytes);
SRP_API bool UNITY_INTERFACE_API SrpRelease();
SRP_API uint32_t UNITY_INTERFACE_API SrpImage(wchar_t* path, uint32_t length);
SRP_API bool UNITY_INTERFACE_API SrpCanBind();
