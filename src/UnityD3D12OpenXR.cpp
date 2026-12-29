#include "UnityD3D12OpenXRState.h"
#include "UnityD3D12SpaceWarp.h"

namespace ugevr::d3d12 {
namespace {
constexpr int32_t absent = INT32_MIN;
struct Source final : openxr::D3D12StereoSource {
    openxr::D3D12Eyes eyes;
    openxr::D3D12ProjectionExtensions extensions{};
    bool FillProjectionExtensions(const openxr::Frame& frame, openxr::D3D12ProjectionExtensions& out) noexcept override {
        if (!extensions.enableSpaceWarp || extensions.frameDisplayTime != frame.displayTime) return false;
        out = extensions;
        return true;
    }
    openxr::D3D12Eyes Render(const openxr::Frame&, const std::array<XrView, 2>&) noexcept override {
        return eyes;
    }
};
}

static_assert(sizeof(XRSpaceWarpFrame) == (sizeof(void*) == 8 ? 120 : 104));

bool XRState::StageWarp(const XRSpaceWarpFrame& input, const Texture* eyes) noexcept {
    const auto& id = report.frame;
    if (!warp || !eyes || input.frame.generation != id.generation || input.frame.number != id.number ||
        input.frame.displayTime != id.displayTime || input.verifiedHistory != 1 || input.reversed > 1 ||
        input.encoding != depth::MotionVectorEncoding::SpaceWarpRgba16F ||
        !(input.nearMeters > 0 && input.nearMeters < input.farMeters && std::isfinite(input.farMeters)) ||
        input.sceneDraws[0] < 2 || input.sceneDraws[1] < 2) return false;
    const auto& d = input.delta;
    const auto norm = d.qx*d.qx + d.qy*d.qy + d.qz*d.qz + d.qw*d.qw;
    if (!(norm > 1e-6f && std::isfinite(norm)) || d.frameSkip ||
        !std::isfinite(d.px) || !std::isfinite(d.py) || !std::isfinite(d.pz)) return false;
    ID3D12Resource* resources[]{input.depth[0], input.depth[1], input.motion[0], input.motion[1]};
    for (unsigned i = 0; i < 4; ++i) {
        if (!resources[i] || resources[i] == eyes[0].resource || resources[i] == eyes[1].resource) return false;
        for (unsigned j = 0; j < i; ++j) if (resources[i] == resources[j]) return false;
    }
    snapshots = input;
    for (unsigned i = 0; i < 4; ++i) held[i] = resources[i];
    return true;
}

bool XRState::Prepare(XRStep next, const openxr::Frame* frame, const Texture* eyes) noexcept {
    const auto& f = report.frame;
    if (steam && steam->receipt.pending && next != XRStep::Stop) return false;
    switch (next) {
    case XRStep::StartSteamSrp:
    case XRStep::StartSteam:
    case XRStep::Start:
        if (report.phase != XRPhase::Idle) return false;
        if (next == XRStep::StartSteam || next == XRStep::StartSteamSrp) {
            steam.emplace();
            steam->srp = next == XRStep::StartSteamSrp;
        }
        report.failure = report.release = report.end = report.destroyColor = report.destroySpace =
            report.destroySession = report.destroyInstance = absent;
        break;
    case XRStep::PredictSteamSrpAhead:
    case XRStep::Predict:
        if ((report.phase != XRPhase::Waiting && report.phase != XRPhase::Ready) ||
            !frame || !frame->number || frame->number <= f.number || frame->generation != f.generation)
            return false;
        if (next == XRStep::PredictSteamSrpAhead) {
            if (!steam || !steam->srp || !steam->focused || !steam->status.released ||
                !steam->status.submitted || steam->status.submitted >= 90 ||
                report.phase != XRPhase::Ready || report.outcome != openxr::Outcome::Submitted ||
                frame->number != f.number + 1) return false;
            steam->predictAhead = true;
        }
        number = frame->number;
        break;
    case XRStep::Skip:
        // A resize or focus transition may invalidate the producer after
        // prediction. End exactly this frame without acquiring an image.
        if (steam || report.phase != XRPhase::Predicted || !frame ||
            frame->generation != f.generation || frame->number != f.number ||
            frame->displayTime != f.displayTime) return false;
        break;
    case XRStep::Finish:
        if (report.phase != XRPhase::Predicted || !frame || frame->generation != f.generation ||
            frame->number != f.number || frame->displayTime != f.displayTime ||
            !eyes || !eyes[0].resource || !eyes[1].resource ||
            eyes[0].resource == eyes[1].resource) return false;
        break;
    case XRStep::Fence:
        if (report.phase != XRPhase::Copying) return false;
        break;
    case XRStep::PrepareSteamSrp:
        if (!steam || !steam->srp || report.phase != XRPhase::Predicted) return false;
        break;
    case XRStep::AdoptSteamSrp:
        if (!steam || !steam->srp || report.phase != XRPhase::RenderingSrp || steam->producer ||
            !frame || frame->generation != f.generation || frame->number != f.number || frame->displayTime != f.displayTime ||
            !eyes || !eyes[0].resource || !eyes[1].resource ||
            eyes[0].resource == eyes[1].resource) return false;
        break;
    case XRStep::ProduceSteam:
        if (!steam || steam->srp || report.phase != XRPhase::Predicted || steam->producer) return false;
        break;
    case XRStep::SubmitSteam:
        if (!steam || report.phase != XRPhase::Producing || !steam->producer) return false;
        break;
    case XRStep::ExitSteam:
        if (!steam || report.phase != XRPhase::Ready || steam->status.submitted != 90) return false;
        break;
    case XRStep::PollSteamExit:
        if (!steam || report.phase != XRPhase::Exiting) return false;
        break;
    case XRStep::Stop:
        if (report.phase == XRPhase::Closed) return false;
        Close();
        break;
    default: return false;
    }
    step = next;
    return true;
}

void XRState::Stop() noexcept {
    Close();
    if (steam) steam->cache.Reset();
    if (instance) {
        // A failed destroy can leave live dispatch. Never retry it or release its lease.
        if (report.destroyInstance != absent && report.destroyInstance != XR_SUCCESS) {
            replacing = false;
            return;
        }
        // Fence retirement can retry Signal even after a Unity reset.
        if (!host.access(host.context, sessionQueue.Get(), report.frame, nullptr)) return;
        if (steam && steam->producer && !steam->producer->Releasable()) {
            steam->producer->Poll(false);
            if (!steam->producer->Releasable()) return;
        }
        if (report.outcome == openxr::Outcome::Predicted) {
            const auto skipped = instance->Finish(report.frame, nullptr);
            report.outcome = skipped.protocol.outcome;
            report.end = skipped.protocol.end.value_or(absent);
        }
        if (!instance->Stop()) return;
        if (report.failure == absent) report.failure = instance->Status().failure.value_or(static_cast<XrResult>(absent));
        if (auto* s = instance->Session()) {
            if (s->failure) report.failure = *s->failure;
            report.destroyColor = s->destroyColor.value_or(static_cast<XrResult>(absent));
            report.destroySpace = s->destroySpace.value_or(static_cast<XrResult>(absent));
            report.destroySession = s->destroySession.value_or(static_cast<XrResult>(absent));
            if (steam) {
                steam->status.destroyInput = s->destroyInput.value_or(static_cast<XrResult>(absent));
                steam->status.endSession = s->endSession.value_or(static_cast<XrResult>(absent));
            }
        }
        report.destroyInstance = instance->Status().destroyInstance.value_or(static_cast<XrResult>(absent));
        if (report.destroyInstance != absent && report.destroyInstance != XR_SUCCESS) {
            replacing = false;
            return;
        }
        if (steam) {
            const auto clean = [](int32_t code) { return code == absent || code == XR_SUCCESS; };
            if (!clean(steam->status.destroyInput) || !clean(report.destroyColor) ||
                !clean(report.destroySpace) || !clean(report.destroySession)) return;
            steam->producer.reset();
        }
        if (replacing) {
            auto* final = instance->Session();
            if (!final || !final->CleanForReplacement() || report.destroyInstance != XR_SUCCESS ||
                instance->Status().failure || instance->Status().loaderError ||
                (resize ? final->restart != openxr::Restart::None || final->failure.has_value() : !final->SessionLost())) {
                replacing = false;
                return;
            }
        }
        if (auto* final = instance->Session()) {
            if (final->projectionCleanup != XR_SUCCESS ||
                final->destroyColor.value_or(XR_SUCCESS) != XR_SUCCESS ||
                final->destroySpace.value_or(XR_SUCCESS) != XR_SUCCESS ||
                final->destroySession.value_or(XR_SUCCESS) != XR_SUCCESS) return;
        }
        warp.reset();
        held = {};
        snapshots = {};
        instance.reset();
    }
    sessionQueue.Reset();
    report.phase = XRPhase::Closed;
}

void XRState::Render(UnityAdapter* adapter, int id, const Stereo& pair, uint64_t& counter) noexcept {
    // Keep the Unity lease and the monotonically increasing XR generation.
    // Only the serialized render callback can replace the underlying session.
    if (replacing && (step == XRStep::Stop || report.phase == XRPhase::Closing ||
        thread != GetCurrentThreadId() || !adapter || adapter->Check(id, generation) != Result::Ready ||
        adapter->Queue() != sessionQueue.Get())) {
        replacing = false;
        Close();
    }
    if (replacing) Stop();
    else RenderStep(adapter, id, pair, counter);
    if (!replacing) return;
    if (report.phase != XRPhase::Closed) {
        // Reuse the ordinary fence pump while the old queue is retiring.
        if (++drainTicks >= 120) { replacing = false; return; }
        report.phase = XRPhase::Copying;
        report.transfer = Result::Pending;
        return;
    }
    replacing = false;
    if (!adapter || adapter->Check(id, generation) != Result::Ready) return;
    report = {};
    number = 0;
    if (Prepare(XRStep::Start, nullptr, nullptr)) RenderStep(adapter, id, {}, counter);
}

void XRState::RenderStep(UnityAdapter* adapter, int id, const Stereo& pair, uint64_t& counter) noexcept {
    if (!thread) thread = GetCurrentThreadId();
    if (thread != GetCurrentThreadId()) return Close();
    if (report.phase == XRPhase::Closing) return Stop();
    auto valid = adapter ? adapter->Check(id, generation) : Result::InvalidBinding;
    if (valid != Result::Ready) {
        report.transfer = valid;
        return Stop();
    }
    auto* queue = adapter->Queue();
    const Texture eyes[]{pair.left, pair.right};
    if (!host.access(host.context, queue, report.frame, (step == XRStep::Finish || step == XRStep::AdoptSteamSrp) ? eyes : nullptr)) {
        report.transfer = Result::InvalidState;
        return Stop();
    }

    if (step == XRStep::Start || step == XRStep::StartSteam || step == XRStep::StartSteamSrp) {
        try {
            sessionQueue = queue;
            instance.emplace(counter, monoWarp.value_or(openxr::D3D12Instance::IsDepthHandoffEnvEnabled()),
                             requestEyeGaze, monoWarp.value_or(false));
            if (!instance->Open(host.get, host.destroy) ||
                !instance->CreateSession(adapter->Device(), queue, steam ? DXGI_FORMAT_UNKNOWN : DXGI_FORMAT_R8G8B8A8_UNORM,
                                         steam ? 2u : 1u, monoColorFormat != nullptr))
                return Stop();
            if (monoColorFormat && instance->Session() && instance->Session()->format != DXGI_FORMAT_UNKNOWN)
                *monoColorFormat = instance->Session()->format;
            if (!steam && instance->Status().depthEnabled && instance->Status().spaceWarpEnabled &&
                monoWarp.value_or(ResolveDepthMotionSubmitEnabledFromEnv())) {
                try {
                    auto candidate = std::make_shared<LiveSpaceWarp>(adapter->Device(), queue,
                        instance->Status().width, instance->Status().height);
                    if (instance->AttachProjection(candidate)) warp = std::move(candidate);
                } catch (const std::bad_alloc&) { warp.reset(); }
            }
            std::unique_ptr<openxr::EyeGaze> gaze;
            if (instance->Status().eyeGazeSupported) gaze.reset(new (std::nothrow) openxr::EyeGaze(host.get));
            if (steam) {
                auto hands = std::make_unique<openxr::Actions>(host.get, openxr::ActionMailbox::Receive,
                    &steam->actions, openxr::ActionBindings{}, openxr::ActionScope::RightTrigger);
                hands->gaze = std::move(gaze);
                if (!instance->AttachInput(std::move(hands))) return Stop();
            } else if (motion.enabled) {
                auto hands = std::make_unique<openxr::Actions>(host.get, openxr::ActionMailbox::Receive,
                    &motion, motion.bindings, openxr::ActionScope::FullPair, &motion.feedback);
                hands->gaze = std::move(gaze);
                if (!instance->AttachInput(std::move(hands))) return Stop();
            } else if (gaze && !instance->AttachInput(std::move(gaze))) return Stop();
        } catch (const std::bad_alloc&) { return Stop(); }
        report.width = instance->Status().width;
        report.height = instance->Status().height;
        report.phase = XRPhase::Waiting;
    }
    const auto priorSubmitted = steam ? steam->status.submitted : 0;
    auto finishSteamFence = [&]() noexcept {
        if (steam) {
            if (steam->producer) steam->cache.StoreFrom(steam->producer->driver);
            steam->producer.reset();
            if (steam->focused) {
                ++steam->status.submitted;
                steam->status.displayTime = report.frame.displayTime;
            }
        }
        report.phase = XRPhase::Ready;
    };
    auto submitSteamFrame = [&]() noexcept {
        auto& recorder = steam->producer->driver;
        const auto state = steam->producer->Poll(recorder.api == adapter->V7() && recorder.Current());
        if (state == ProducerState::Pending) {
            report.phase = XRPhase::Producing;
            return;
        }
        if (state != ProducerState::Ready) return Stop();
        constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
        Source source;
        source.eyes = {queue, {recorder.eyes[0].Get(), rt}, {recorder.eyes[1].Get(), rt}};
        auto result = instance->Finish(report.frame, &source);
        report.outcome = result.protocol.outcome;
        report.release = result.protocol.release.value_or(absent);
        report.end = result.protocol.end.value_or(absent);
        report.transfer = result.transfer.value_or(Result::Ready);
        if (result.protocol.teardownRequired || report.outcome != openxr::Outcome::Submitted) return Stop();
        if (report.transfer == Result::Queued) {
            const auto fence = instance->Fence();
            if (fence == Result::Complete) {
                report.transfer = Result::Complete;
                finishSteamFence();
            } else if (fence == Result::Pending) {
                // 2-slot double-buffered pipelining: on frames 1..89 advance straight to
                // Ready when the alternate Transfer slot is retired, while preserving
                // report.transfer == Result::Queued (never claiming Complete until Fence()
                // proves completion). On the final (90th) frame wait in Copying for full drain.
                const bool finalFrame = steam->focused && steam->status.submitted + 1 >= 90;
                if (!finalFrame) {
                    const auto slot = instance->SlotReady();
                    if (slot == Result::Ready || slot == Result::Complete) {
                        finishSteamFence();
                    } else if (slot == Result::Pending) {
                        report.phase = XRPhase::Copying;
                    } else {
                        report.transfer = slot;
                        return Stop();
                    }
                } else {
                    report.phase = XRPhase::Copying;
                }
            } else {
                report.transfer = fence;
                return Stop();
            }
        } else {
            report.phase = XRPhase::Ready;
        }
    };
    auto startSteamProducer = [&](bool externalEyes) noexcept {
        auto* api = adapter->V7();
        if (!api || !api->GetFrameFence || !api->GetNextFrameFenceValue || !api->ExecuteCommandList) return Stop();
        steam->producer.emplace();
        auto& recorder = steam->producer->driver;
        recorder.api = api;
        recorder.device = adapter->Device();
        recorder.queue = queue;
        recorder.fence = api->GetFrameFence();
        recorder.frame = report;
        recorder.format = static_cast<DXGI_FORMAT>(steam->status.format);
        recorder.origin = {steam->status.originX, steam->status.originY, steam->status.originZ};
        if (externalEyes) {
            recorder.external = true;
            recorder.eyes[0] = pair.left.resource;
            recorder.eyes[1] = pair.right.resource;
        }
        steam->cache.TakeInto(recorder);
        recorder.green = steam->status.recentered && steam->status.released;
        if (steam->producer->Start() != ProducerState::Pending) return Stop();
        // Single-tick fast path: if Unity's ExecuteCommandList fence already retired,
        // submit and advance to Ready in this same tick instead of waiting a full tick.
        submitSteamFrame();
    };
    auto prepareSteam = [&]() noexcept {
        if (steam->focused) {
            const auto result = instance->SampleInput(report.frame);
            if (result != XR_SUCCESS && result != XR_SESSION_NOT_FOCUSED) {
                report.outcome = openxr::Outcome::LossPending;
                report.failure = result;
                return false;
            }
        }
        const auto origin = steam->Locate(report);
        steam->status.originX = origin.x;
        steam->status.originY = origin.y;
        steam->status.originZ = origin.z;
        return true;
    };
    auto recover = [&](bool changed = false) noexcept {
        if (!steam && !replaced && (changed || instance->Session()->SessionLost()) &&
            report.transfer != Result::DeviceLost && report.transfer != Result::SignalFailed) {
            resize = changed;
            replacing = replaced = true;
        }
        Stop();
    };
    auto predict = [&](bool requestPrediction) noexcept {
        // Never predict across an unobserved LOCAL change or loss event.
        unsigned budget = 16;
        while (budget && instance->Poll()) --budget;
        if (!budget) return;
        const auto* session = instance->Session();
        if (session->stopped || session->draining ||
            (report.frame.generation && report.frame.generation != session->generation)) return recover();
        if (steam) {
            steam->status.state = session->state;
            steam->status.format = session->format;
            steam->focused = session->state == XR_SESSION_STATE_FOCUSED;
        }
        if (!session->generation) return;
        report.frame.generation = session->generation;
        report.phase = XRPhase::Ready;
        if (!requestPrediction) return;
        if (!steam) {
            bool changed;
            if (!instance->CheckExtent(changed)) return Stop();
            if (changed) return recover(true);
        }
        std::array<XrView, 2> views{};
        bool tracked = false;
        auto p = instance->Predict(session->generation, number, views, steam ? &tracked : nullptr);
        if (steam) steam->status.positionTracked = tracked;
        report.frame = p.frame;
        report.outcome = p.outcome;
        report.release = absent;
        report.end = p.end.value_or(absent);
        report.transfer = Result::Ready;
        for (int i = 0; i < 2; ++i) report.views[i] = {views[i].pose, views[i].fov};
        if (p.teardownRequired) return recover();
        if (p.outcome == openxr::Outcome::Predicted) {
            if (steam && session->state < XR_SESSION_STATE_VISIBLE) {
                const auto empty = instance->Finish(p.frame, nullptr);
                report.outcome = empty.protocol.outcome;
                report.end = empty.protocol.end.value_or(absent);
                if (empty.protocol.teardownRequired) return Stop();
            } else if (steam) {
                // Fold SteamXR input sampling, origin localization, and (in Built-in
                // mode) producer start directly into Predict so each stereo pair saves
                // a full Predicted -> Prepare/Produce Unity-frame round-trip.
                if (!prepareSteam()) return Stop();
                if (steam->srp) report.phase = XRPhase::RenderingSrp;
                else startSteamProducer(false);
            } else {
                if (motion.enabled || instance->Status().eyeGazeSupported) (void)instance->SampleInput(report.frame);
                report.phase = XRPhase::Predicted;
            }
        }
    };
    if (step == XRStep::Start || step == XRStep::StartSteam || step == XRStep::StartSteamSrp) {
        predict(false);
    } else if (step == XRStep::Predict || step == XRStep::PredictSteamSrpAhead) {
        predict(true);
    } else if (step == XRStep::ProduceSteam || step == XRStep::PrepareSteamSrp || step == XRStep::AdoptSteamSrp) {
        if (step != XRStep::AdoptSteamSrp && !prepareSteam()) return Stop();
        if (step == XRStep::PrepareSteamSrp) {
            report.phase = XRPhase::RenderingSrp;
            return;
        }
        startSteamProducer(step == XRStep::AdoptSteamSrp);
    } else if (step == XRStep::SubmitSteam) {
        submitSteamFrame();
    } else if (step == XRStep::Finish || step == XRStep::Skip) {
        Source source;
        source.eyes = {queue, pair.left, pair.right};
        if (snapshots.frame.generation) {
            if (!warp || !warp->Submit(snapshots, source.extensions)) {
                if (warp && warp->AllocationFailed()) {
                    // Lazy auxiliary swapchain creation failed on first engagement:
                    // drop SpaceWarp and preserve ordinary color-only stereo submission.
                    source.extensions = {};
                    warp.reset();
                } else {
                    report.transfer = Result::InvalidTexture;
                    return Stop();
                }
            }
            held = {};
            snapshots = {};
        }
        auto result = instance->Finish(report.frame, step == XRStep::Skip ? nullptr : &source);
        report.outcome = result.protocol.outcome;
        report.release = result.protocol.release.value_or(absent);
        report.end = result.protocol.end.value_or(absent);
        report.transfer = result.transfer.value_or(Result::Ready);
        if (result.protocol.teardownRequired) return recover();
        // The color fence is ordered after the auxiliary copies. Without
        // that fence, never expose Ready while snapshots might still be read.
        if (source.extensions.enableSpaceWarp && report.transfer != Result::Queued) return Stop();
        report.phase = report.transfer == Result::Queued ? XRPhase::Copying : XRPhase::Ready;
    } else if (step == XRStep::ExitSteam) {
        if (!instance->RequestExit()) return Stop();
        report.phase = XRPhase::Exiting;
    } else if (step == XRStep::PollSteamExit) {
        unsigned budget = 16;
        while (budget && instance->Poll()) --budget;
        const auto* session = instance->Session();
        if (session->stopped && !session->draining) return Stop();
    } else {
        const auto fence = instance->Fence();
        report.transfer = fence;
        if (fence == Result::Complete) {
            finishSteamFence();
        } else if (fence == Result::Pending) {
            const bool nonFinalSteam = steam && !(steam->focused && steam->status.submitted + 1 >= 90);
            if (nonFinalSteam) {
                const auto slot = instance->SlotReady();
                if (slot == Result::Ready || slot == Result::Complete) {
                    finishSteamFence();
                } else if (slot != Result::Pending) {
                    report.transfer = slot;
                    Stop();
                }
            }
        } else {
            Stop();
        }
    }

    // Only fold a prediction after this callback ended and fully retired a focused pair.
    // Preserve the receipt before prediction can replace its frame, views or action sample.
    if (!steam || !steam->predictAhead || steam->status.submitted == priorSubmitted ||
        steam->status.submitted >= 90 || !steam->status.released ||
        report.phase != XRPhase::Ready || report.transfer != Result::Complete) return;
    if (adapter->Check(id, generation) != Result::Ready || adapter->Queue() != queue ||
        !host.access(host.context, queue, report.frame, nullptr) ||
        !steam->receipt.Save(report, steam->status)) return Stop();
    number = report.frame.number + 1;
    predict(true);
}
}
