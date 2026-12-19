// Compiled only in the three-pair player. Reuse the same session and swapchain.
#include "Camera.h"

extern "C" int CameraPredict(ID3D12Resource* left, ID3D12Resource* right, UINT64 revision,
                             scripted::Identity* identity, CameraPrediction* prediction) {
    using namespace scripted;
    if (!prediction || !identity) return 0;
    if (!owner) {
        if (!ProbePredict(left, right, revision, identity)) return 0;
    } else {
        if (owner != GetCurrentThreadId() || !route || rejected || !submitted || phase != 7 ||
            tag.number >= 3 || left != original.left || right != original.right ||
            revision != tag.revision || tag.epoch != V5Generation() || !CameraAdvance(tag.number)) return 0;
        validated = submitted = ready = false;
        phase = 0;
        display += 11111111;
        std::array<XrView, 2> located{};
        auto next = route->Predict(counter, tag.number + 1, revision, located);
        if (next.outcome != Outcome::Predicted || next.frame.displayTime != display) return 0;
        predictedViews = located;
        tag = {next.frame.generation, next.frame.number, next.frame.displayTime, revision, tag.epoch};
        *identity = tag;
    }
    prediction->frame = {tag.generation, tag.number, tag.time};
    prediction->width = imageWidth;
    prediction->height = imageHeight;
    for (unsigned i = 0; i < 2; ++i) prediction->eyes[i] = {predictedViews[i].pose, predictedViews[i].fov};
    return 1;
}
