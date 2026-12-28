#pragma once
#include "OpenXRActions.h"

namespace ugevr::openxr {
// Part of one host. Written by the serial render owner while busy, read under
// the host gate only while idle. Never call managed code from a render event.
struct ActionMailbox {
    bool enabled{}, motion{}, haptics{};
    ActionFeedback feedback;
    ActionBindings bindings{};
    uint64_t revocations{};
    Frame taken{};
    ActionPair active{};
    static void Receive(void* context, const ActionPair* pair, InputState) noexcept {
        auto& box = *static_cast<ActionMailbox*>(context);
        if (!pair) ++box.revocations;
        box.active = pair ? *pair : ActionPair{};
    }
    static bool Same(const Frame& a, const Frame& b) noexcept {
        return a.generation && a.generation == b.generation && a.number == b.number && a.displayTime == b.displayTime;
    }
    // Mono ticks may outnumber predictions while a copy is in flight.
    bool Snapshot(const Frame& expected, ActionPair& pair) const noexcept {
        if (!enabled || !Same(active.frame, expected)) return false;
        pair = active;
        return true;
    }
    int Read(const Frame& expected, ActionPair& pair, uint64_t& epoch) noexcept {
        if (!enabled || !Same(taken, expected)) return 0;
        taken = {};
        epoch = revocations;
        if (!active.frame.generation) return 2;
        return Snapshot(expected, pair) ? 1 : 0;
    }
};
static_assert(sizeof(ActionPair) == 184);
}
