#pragma once
#include "Il2CppStereoRuntimeAbi.h"

namespace ugevr::il2cpp {
// Original v1 runtimes treat the extension bit as an invalid foveation mode.
// Current runtimes initialize the extension output before frame preflight.
// Only downgrade on that first, unconsumed request with no recorded work.
struct PlayerPerformance {
    bool negotiated{}, baseOnly{};

    template<class Render>
    int32_t Submit(UgevrIl2CppPerformanceOptionsC& options, UgevrIl2CppPerformanceExtensionC& ext,
                   UgevrIl2CppSubmissionC& result, Render render) {
        if (!baseOnly && ext.dynamicResolutionEnabled && ext.result) {
            options.foveatedRendering = UGEVR_IL2CPP_PERFORMANCE_EXTENDED;
            options.scheduleUser = &ext;
            ext.result->currentScale = -1;
            const auto status = render();
            if (negotiated) return status;
            negotiated = true;
            if (status != UgevrIl2CppAbi_InvalidArgument || ext.result->currentScale != -1 ||
                result.hasValidLease || result.leaseRetained || result.leaseToken || result.reallocatedTextures ||
                result.leftEyeRenderAttempted || result.rightEyeRenderAttempted) return status;
            baseOnly = true;
        }
        options.foveatedRendering = 0;
        options.scheduleUser = ext.scheduleUser;
        return render();
    }
};
}
