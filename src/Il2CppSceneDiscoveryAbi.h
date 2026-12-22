#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppSceneDiscoveryAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#define UGEVR_IL2CPP_SCENE_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_SCENE_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION = 1u;
constexpr uint32_t UGEVR_IL2CPP_SCENE_MAX_ENUMERATED = 32u;

enum UgevrIl2CppSceneStatus : int32_t {
    UgevrIl2CppScene_Ok = 0,
    UgevrIl2CppScene_NotInitialized = 1,
    UgevrIl2CppScene_AlreadyInitialized = 2,
    UgevrIl2CppScene_WrongThread = 3,
    UgevrIl2CppScene_InvalidArgument = 4,
    UgevrIl2CppScene_InvalidValue = 5,
    UgevrIl2CppScene_AbiVersionMismatch = 6,
    UgevrIl2CppScene_StructSizeMismatch = 7,
    UgevrIl2CppScene_MissingCapabilities = 8,
    UgevrIl2CppScene_Fault = 9,
    UgevrIl2CppScene_OutOfMemory = 10,
    UgevrIl2CppScene_InternalError = 11,
    UgevrIl2CppScene_Busy = 12,
};

struct UgevrIl2CppSceneInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
};
static_assert(sizeof(UgevrIl2CppSceneInitParams) == 16u, "UgevrIl2CppSceneInitParams layout mismatch");

struct UgevrIl2CppSceneEntryC {
    int32_t handle;
    int32_t rootCount;
    uint8_t isLoaded;
    uint8_t reserved[3];
    char name[64];
};
static_assert(sizeof(UgevrIl2CppSceneEntryC) == 76u, "UgevrIl2CppSceneEntryC layout mismatch");

struct UgevrIl2CppSceneSnapshotC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t sceneGeneration;
    int32_t activeSceneHandle;
    int32_t activeSceneRootCount;
    int32_t sceneCount;
    uint32_t enumeratedCount;
    uint8_t changed;
    uint8_t activeSceneLoaded;
    uint8_t truncated;
    uint8_t reserved;
    uint64_t loadedScenesHash;
    char activeSceneName[64];
    char activeScenePath[128];
    UgevrIl2CppSceneEntryC scenes[UGEVR_IL2CPP_SCENE_MAX_ENUMERATED];
};
static_assert(sizeof(UgevrIl2CppSceneSnapshotC) == 2664u, "UgevrIl2CppSceneSnapshotC layout mismatch");

struct UgevrIl2CppSceneDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t abiMode;
    uint32_t resolvedIcallCount;
    uint32_t currentGeneration;
    uint8_t initialized;
    uint8_t hasGetActiveScene;
    uint8_t hasGetSceneCount;
    uint8_t hasGetSceneAt;
    uint8_t hasGetName;
    uint8_t hasGetPath;
    uint8_t hasGetIsLoaded;
    uint8_t hasGetRootCount;
    uint64_t totalPolls;
    uint64_t transitionCount;
    uint64_t sehFaults;
};
static_assert(sizeof(UgevrIl2CppSceneDiagnosticsC) == 56u, "UgevrIl2CppSceneDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP SceneManager/Scene transition detection.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_SCENE_API uint32_t __cdecl UgevrIl2CppScene_GetAbiVersion() noexcept;

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_Initialize(
    const UgevrIl2CppSceneInitParams* params) noexcept;

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_PollScene(
    UgevrIl2CppSceneSnapshotC* outSnapshot) noexcept;

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_ReadDiagnostics(
    UgevrIl2CppSceneDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_Shutdown() noexcept;
