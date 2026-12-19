#pragma once
#include "OpenXRFrame.h"
#include "../vendor/openxr/openxr.h"

namespace ugevr::openxr {
// All calls are serialized on the existing session owner. No event polling,
// frame waits or ownership of the borrowed instance, session or LOCAL space.
struct SessionInput {
    virtual ~SessionInput() = default;
    virtual XrResult Attach(XrInstance, XrSession, XrSpace) noexcept = 0;
    virtual XrResult Sample(const Frame&) noexcept = 0;
    virtual void Cancel() noexcept = 0;
    virtual XrResult Close() noexcept = 0;
};
}
