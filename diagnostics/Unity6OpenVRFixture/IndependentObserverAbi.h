#pragma once
#include "../../src/OpenVRIndependentPresenter.h"

using ugevr::d3d12::OpenVRFrame;
using ugevr::d3d12::OpenVRIndependentPresenter;
using ugevr::d3d12::OpenVRObserverAuthority;
using ugevr::d3d12::OpenVRSceneIdentity;
using ObserverResult = OpenVRIndependentPresenter::Result;

struct ObserverReceipt {
    uint32_t observerPid, scenePid, present, afterCopies, afterRead, priorPresent;
    uint64_t observerCreated, sceneCreated, generation, frame, revision;
    uint64_t queueBracketUs, fullBracketUs, armToScoreUs, openingQpc, closingQpc, qpcFrequency;
    uint32_t leftFormat, rightFormat;
    uint8_t submitSha256[32];
    uint8_t tagsRgba[2][3][4];
    uint32_t width, height;
    uint8_t eyeSha256[2][32]; // set by the worker when it exports full-eye bytes
};

enum class ArmStatus : uint32_t { Refused, Armed, Held };

#ifdef UGEVR_OBSERVER_EXPORTS
#define OBSERVER extern "C" __declspec(dllexport)
#else
#define OBSERVER extern "C"
#endif

OBSERVER uintptr_t UgevrObserverArm(const OpenVRSceneIdentity*, const OpenVRSceneIdentity*,
    const OpenVRFrame*, const LUID*, vr::IVRCompositor*, const OpenVRObserverAuthority*, ArmStatus*, bool fullEyes = false) noexcept;
OBSERVER ObserverResult UgevrObserverScore(uintptr_t, const uint8_t*, unsigned) noexcept;
OBSERVER ObserverResult UgevrObserverPoll(uintptr_t, ObserverReceipt*,
    std::array<std::vector<uint8_t>, 2>* eyes = nullptr) noexcept;
OBSERVER bool UgevrObserverReconcile(uintptr_t) noexcept;
OBSERVER bool UgevrObserverClose(uintptr_t*) noexcept;
#undef OBSERVER
