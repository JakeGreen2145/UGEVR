#include "../../src/OpenVRD3D12SceneInteraction.h"
#include <cassert>
#include <limits>

int main() {
    using ugevr::d3d12::SceneInteraction;
    SceneInteraction scene;
    assert(!scene.Sample(0, true));
    assert(scene.Sample(0, false));
    assert(scene.Visual() == 13);
    assert(!scene.Sample(.01f, true));
    assert(scene.Sample(.15f, false) && scene.moved && scene.Visual() > 13);
    assert(scene.Sample(.15f, true) && scene.recentered && scene.relative == 0);
    assert(scene.Sample(.15f, true) && !scene.released);
    assert(scene.Sample(.15f, false) && scene.released && scene.Visual() == 45);
    assert(scene.Sample(.25f, false) && scene.relative > .05f);
    assert(!scene.Sample(std::numeric_limits<float>::quiet_NaN(), false));
}
