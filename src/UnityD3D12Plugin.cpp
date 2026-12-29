#define UGEVR_BUILD_UNITY_PLUGIN
#include "UnityD3D12Plugin.h"
#include "UnityD3D12OpenXRState.h"
#include "UnityD3D12Producer.h"
#include "UnityD3D12Mono.h"
#include "D3D12FoveatedVrsBridge.h"
#include "D3D12HiddenAreaDepth.h"
#include "D3D12SpatialUpscaler.h"
#include "OpenVRD3D12Pattern.h"
#include "UnityD3D12FixtureAllocation.h"
#include <delayimp.h>
#include <new>
#include <mutex>
#include <wrl/client.h>

// MonoWarp also uses D3DCompile. Its import must not prevent the plugin
// from loading when shader compilation is unavailable.
#pragma comment(lib, "delayimp.lib")

using namespace ugevr::d3d12;
#ifdef UGEVR_FIXTURE_SCENE
bool SceneUsesExplicitTiming(vr::IVRCompositor*) noexcept;
void SceneRecordTiming(OpenVRFrame, int) noexcept;
void SceneCompleteExplicitPair(vr::IVRCompositor*, OpenVRFrame) noexcept;
bool SceneAuthenticated() noexcept;
#endif

namespace {
std::mutex mutex;
IUnityInterfaces* registry;
IUnityGraphics* graphics;
HMODULE module;
bool stopped = true;
std::optional<UnityAdapter> adapter;
PluginStatus status{0, -1, Result::InvalidBinding};
uint64_t lastGeneration;
uintptr_t lastToken;
uint64_t xrGeneration;
std::optional<XRState> xr;
OpenVRLease runtimeLease;
std::optional<MonoSession> mono;
#ifdef UGEVR_FIXTURE_SCENE
// Bounded process-lifetime custody; no retirement or reuse is inferred.
std::array<OpenVRLease*, SceneWarmupCap + 4> parkedWarmups{};
unsigned warmupsParked;
uint64_t lastParkedSceneFrame;
std::array<AppQueueCopyReceipt, 2> scoredCopies{};
#endif
UnityD3D12Producer producer;
bool producing;
std::optional<OpenVRFrame> probeFrame;
std::optional<OpenVRSubmission> submission;
OpenVROwner owner{};
vr::IVRCompositor* queuedRuntime; // Identity only, never dereferenced across events.
OpenVROutcome outcome{};

struct Ticket {
    uint64_t generation;
    Stereo pair;
    bool pattern = false;
    Microsoft::WRL::ComPtr<ID3D12Resource> resources[4];
};
std::optional<Ticket> ticket;

// Only the render callback touches Unity's command list. The issuer copies
// eye data into a bounded table and sends opaque integers, never GC pointers.
struct VrsTicket {
    uintptr_t token{};
    uint64_t generation{};
    VrsEye eye{};
    ugevr::vrs::GazeSample gaze{};
    bool eyeGazeActive{};
};
VrsTicket vrsTickets[32]{};
uintptr_t lastVrsToken{};
UnityRecording recording;
bool vrsSupported{};
ugevr::vrs::D3D12VrsCapabilities vrsCapabilities{};
struct VrsSession {
    Microsoft::WRL::ComPtr<ID3D12Fence> fence;
    ugevr::vrs::D3D12VrsScene scene;
    explicit VrsSession(const UnityRecording& binding)
        : fence(binding.fence), scene(binding.device.Get()) {}
};
// Keep custody across reset until the original Unity fence proves completion.
VrsSession* vrsSession{};
bool retiringVrs{};
bool vrsRestorePending{};

bool CollectVrs() {
    if (!vrsSession) return true;
    if (!vrsSession->scene.Drained(vrsSession->fence->GetCompletedValue())) return false;
    if (retiringVrs) {
        delete vrsSession;
        vrsSession = nullptr;
        retiringVrs = false;
        vrsRestorePending = false;
    }
    return true;
}

struct PassSession {
    D3D12HiddenAreaDepth ham;
    D3D12SpatialUpscaler cas;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12Fence> fence;
    struct CasCommandSlot {
        Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
        Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> list;
        uint64_t fenceValue{};
    } casSlots[8]{};
    bool casFailed{};
    bool casFrameFailed{};
    explicit PassSession(const UnityRecording& binding)
        : ham(binding.device.Get(), binding.fence.Get()),
          cas(binding.device.Get(), binding.fence.Get()),
          device(binding.device),
          fence(binding.fence) {}
};
constexpr unsigned kCasUnityStateTracked = 4u;
PassSession* passes{};
bool retiringPasses{};
uintptr_t lastPassToken{};
struct PassTicket {
    uintptr_t token{};
    uint64_t generation{}, mesh{};
    unsigned eye{}, leftFlags{}, rightFlags{};
    bool reversed{};
    float sharpness{};
    Stereo pair{};
    Microsoft::WRL::ComPtr<ID3D12Resource> resources[4];
};
PassTicket passTickets[32]{};

unsigned QueuedPasses(bool depth) {
    unsigned count = 0;
    for (const auto& slot : passTickets)
        if (slot.generation == lastGeneration && (slot.mesh != 0) == depth) ++count;
    return count;
}

bool CollectPasses() {
    if (!passes) return true;
    const bool depthDone = passes->ham.Drained();
    const uint64_t completed = passes->fence ? passes->fence->GetCompletedValue() : 0;
    bool casListsDone = completed != UINT64_MAX;
    for (const auto& slot : passes->casSlots)
        if (slot.fenceValue && slot.fenceValue > completed) casListsDone = false;
    if (!passes->cas.Drained() || !depthDone || !casListsDone) return false;
    if (retiringPasses) {
        delete passes;
        passes = nullptr;
        retiringPasses = false;
    }
    return true;
}

bool EnsurePasses() {
    if (stopped || !recording.registry || !recording.device || !recording.fence ||
        FAILED(recording.device->GetDeviceRemovedReason()) || recording.fence->GetCompletedValue() == UINT64_MAX ||
        (retiringPasses && !CollectPasses())) return false;
    if (!passes) passes = new (std::nothrow) PassSession(recording);
    return passes != nullptr;
}

bool RecordingIdle() {
    for (const auto& slot : vrsTickets) if (slot.token) return false;
    for (const auto& slot : passTickets) if (slot.token) return false;
    return CollectVrs() && CollectPasses();
}

void UNITY_INTERFACE_API RenderPass(int id, void* data) {
    std::lock_guard lock(mutex);
    const auto token = reinterpret_cast<uintptr_t>(data);
    auto& slot = passTickets[token % std::size(passTickets)];
    if (!token || slot.token != token || id != status.eventId + 1) return;
    const PassTicket job = std::move(slot);
    slot = {};
    if (stopped || job.generation != lastGeneration || !passes || retiringPasses) return;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList5> list;
    uint64_t next{};
    // Avoid applying a scene shading-rate image to a full-resolution pass.
    const bool current = !vrsRestorePending && (!vrsSession || !vrsSession->scene.BoundTicket()) &&
        recording.Current(list, next);
    if (job.mesh) {
        if (current && job.mesh == passes->ham.Generation(job.eye))
            passes->ham.Record(list.Get(), job.eye, job.resources[0].Get(), job.reversed, next);
    } else if (job.leftFlags & kCasUnityStateTracked) {
        auto* gfx = recording.registry ? recording.registry->Get<IUnityGraphics>() : nullptr;
        const bool rendererOk = gfx && gfx->GetRenderer && gfx->GetRenderer() == kUnityGfxRendererD3D12;
        const bool apiOk = rendererOk && (recording.v7
            ? recording.registry->Get<IUnityGraphicsD3D12v7>() == recording.v7
            : (recording.v6 && recording.registry->Get<IUnityGraphicsD3D12v6>() == recording.v6));
        const auto exec = recording.v7 ? recording.v7->ExecuteCommandList
                                       : (recording.v6 ? recording.v6->ExecuteCommandList : nullptr);
        const auto getNext = recording.v7 ? recording.v7->GetNextFrameFenceValue
                                          : (recording.v6 ? recording.v6->GetNextFrameFenceValue : nullptr);
        const auto getFence = recording.v7 ? recording.v7->GetFrameFence
                                           : (recording.v6 ? recording.v6->GetFrameFence : nullptr);
        const auto getDevice = recording.v7 ? recording.v7->GetDevice
                                            : (recording.v6 ? recording.v6->GetDevice : nullptr);
        const bool identityOk = apiOk && getDevice && getFence && passes->device && passes->fence &&
            getDevice() == passes->device.Get() && getFence() == passes->fence.Get() &&
            SUCCEEDED(passes->device->GetDeviceRemovedReason());
        const bool vrsIdle = !vrsRestorePending && (!vrsSession || !vrsSession->scene.BoundTicket());
        const uint64_t completed = identityOk ? passes->fence->GetCompletedValue() : UINT64_MAX;
        const uint64_t nextFence = (identityOk && getNext) ? getNext() : 0;
        PassSession::CasCommandSlot* cmd = nullptr;
        if (identityOk && vrsIdle && exec && nextFence && completed != UINT64_MAX) {
            for (auto& candidate : passes->casSlots) {
                if (candidate.fenceValue <= completed) { cmd = &candidate; break; }
            }
        }
        bool ok = false;
        if (cmd) {
            if (!cmd->allocator || !cmd->list) {
                cmd->list.Reset();
                cmd->allocator.Reset();
                ok = SUCCEEDED(passes->device->CreateCommandAllocator(
                         D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&cmd->allocator))) &&
                     SUCCEEDED(passes->device->CreateCommandList(
                         0, D3D12_COMMAND_LIST_TYPE_DIRECT, cmd->allocator.Get(), nullptr, IID_PPV_ARGS(&cmd->list)));
                if (!ok) {
                    cmd->list.Reset();
                    cmd->allocator.Reset();
                }
            } else {
                ok = SUCCEEDED(cmd->allocator->Reset()) && SUCCEEDED(cmd->list->Reset(cmd->allocator.Get(), nullptr));
            }
            if (ok) {
                Stereo tracked = job.pair;
                tracked.left.state = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
                tracked.right.state = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
                tracked.target.state = D3D12_RESOURCE_STATE_RENDER_TARGET;
                tracked.secondTarget.state = D3D12_RESOURCE_STATE_RENDER_TARGET;
                const uint64_t tagBefore = passes->cas.LastTag();
                ok = passes->cas.RecordPair(cmd->list.Get(), tracked, job.sharpness,
                                            job.leftFlags & 3u, job.rightFlags & 3u, nextFence) &&
                     SUCCEEDED(cmd->list->Close());
                if (ok) {
                    UnityGraphicsD3D12ResourceState states[4]{
                        {tracked.left.resource, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE},
                        {tracked.right.resource, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE},
                        {tracked.target.resource, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET},
                        {tracked.secondTarget.resource, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET}
                    };
                    const uint64_t receipt = exec(cmd->list.Get(), 4, states);
                    ok = receipt >= nextFence && receipt != UINT64_MAX;
                    if (ok) {
                        cmd->fenceValue = receipt;
                        passes->cas.AdvanceSince(tagBefore, receipt);
                    } else {
                        // ExecuteCommandList was already invoked; Unity may have accepted the work.
                        // Retain both slot and this recording's CAS flights rather than freeing them.
                        cmd->fenceValue = UINT64_MAX;
                        passes->cas.AdvanceSince(tagBefore, UINT64_MAX);
                    }
                } else {
                    cmd->list->Close();
                    passes->cas.DiscardSince(tagBefore);
                }
            }
        }
        if (!ok) {
            passes->casFailed = true;
            passes->casFrameFailed = true;
        }
    } else if (!current || !passes->cas.RecordPair(list.Get(), job.pair, job.sharpness,
                                                   job.leftFlags, job.rightFlags, next)) {
        passes->casFailed = true;
        passes->casFrameFailed = true;
    }
}

RenderRequest QueuePass(PassTicket&& job) {
    if (lastPassToken == UINTPTR_MAX) return {};
    const auto token = lastPassToken + 1;
    auto& slot = passTickets[token % std::size(passTickets)];
    if (slot.token) return {};
    job.token = ++lastPassToken;
    job.generation = lastGeneration;
    slot = std::move(job);
    return {RenderPass, status.eventId + 1, reinterpret_cast<void*>(token)};
}

void UNITY_INTERFACE_API RenderVrs(int id, void* data) {
    std::lock_guard lock(mutex);
    const auto value = reinterpret_cast<uintptr_t>(data);
    const auto token = value & ~uintptr_t{3};
    const auto op = value & 3;
    if (!token || op == 3 || id != status.eventId + 1) return;
    auto& slot = vrsTickets[(token >> 2) % std::size(vrsTickets)];
    if (slot.token != token) return;
    if (op == 2) slot.token = 0;
    if (stopped || !vrsSupported || slot.generation != lastGeneration || !vrsSession || retiringVrs) return;

    auto& scene = vrsSession->scene;
    if (op && scene.BoundTicket() != token) return;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList5> list;
    uint64_t next{};
    if (!recording.Current(list, next)) {
        if (op && scene.BoundTicket() == token) vrsRestorePending = true;
        return;
    }
    if (op) {
        vrsRestorePending = !scene.Restore(list.Get(), token);
        return;
    }
    if (scene.BoundTicket() || vrsRestorePending) {
        // A missing or failed restoration must never let a new eye inherit the old shading image.
        if (scene.BoundTicket()) vrsRestorePending = !scene.Restore(list.Get(), scene.BoundTicket());
        else vrsRestorePending = false;
        return;
    }
    const auto& eye = slot.eye;
    scene.Begin(list.Get(), token, eye.eye, eye.width, eye.height,
                static_cast<ugevr::vrs::FoveationPreset>(eye.preset),
                {eye.left, eye.right, eye.up, eye.down}, recording.fence->GetCompletedValue(), next,
                nullptr, slot.gaze, slot.eyeGazeActive);
}

void Invalidate(Result reason) {
    retiringPasses = passes != nullptr;
    CollectPasses();
    // Keep callback identities through delivery, but discard unrecorded inputs.
    for (auto& slot : passTickets) if (slot.token) slot = PassTicket{slot.token};
    vrsSupported = false;
    vrsCapabilities = {};
    recording = {};
    retiringVrs = vrsSession != nullptr;
    CollectVrs();
#ifdef UGEVR_FIXTURE_SCENE
    scoredCopies = {};
#endif
    if (xr) xr->Close();
    else if (status.ownerPending && !runtimeLease.Held() &&
        (status.inFlight || ticket) && outcome.transfer != Result::SignalFailed &&
        outcome.transfer != Result::DeviceLost)
        outcome.transfer = reason;
    probeFrame.reset();
    producer.Invalidate();
    producing = false;
    submission.reset();
    ticket.reset();
    // A cancelled callback can still be in Unity's command stream.
    status.retirementRequired |= status.inFlight || !producer.Collect();
    status.inFlight = false;
    status.generation = 0;
    status.result = reason;
    adapter.reset();
}

void UNITY_INTERFACE_API DeviceEvent(UnityGfxDeviceEventType event) {
    std::lock_guard lock(mutex);
    if (stopped) return;
    Invalidate(Result::InvalidBinding);
    if (event != kUnityGfxDeviceEventInitialize && event != kUnityGfxDeviceEventAfterReset) return;
    if (lastGeneration == UINT64_MAX) return;
    adapter.emplace(status.eventId);
    status.result = adapter->DeviceEvent(event, registry, ++lastGeneration);
    if (status.result == Result::Ready) status.generation = lastGeneration;
    if (recording.Configure(registry, status.eventId + 1)) {
        vrsCapabilities = ugevr::vrs::D3D12ShadingRateImageUploader::QueryCapabilities(recording.device.Get());
        vrsSupported = vrsCapabilities.tier2Supported && vrsCapabilities.tileSize >= 4;
    }
}

Result RenderOpenVR(int id) {
    const auto frame = outcome.frame;
    const auto valid = adapter->Check(id, frame.generation);
    if (valid != Result::Ready) return valid;
    auto* queue = adapter->Queue();
    auto* runtime = owner.current(owner.context, frame, queue);
    if (!runtime || (status.inFlight && runtime != queuedRuntime)) {
        outcome.status = SubmissionStatus::Unavailable;
        return Result::InvalidBinding;
    }
    if (!status.inFlight) queuedRuntime = runtime;
    if (!submission) submission.emplace(adapter->Device(), queue, frame.generation, runtimeLease);
    Stereo ready{};
    if (!status.inFlight && ticket->pattern) {
#ifdef UGEVR_FIXTURE_SCENE
        int timing = -1;
        const bool explicitTiming = SceneUsesExplicitTiming(runtime);
        const auto result = producer.Start(adapter->V7(), adapter->Device(), queue, frame, ticket->pair,
                                           false, explicitTiming ? runtime : nullptr, &timing);
        if (explicitTiming) SceneRecordTiming(frame, timing);
#else
        const auto result = producer.Start(adapter->V7(), adapter->Device(), queue, frame, ticket->pair);
#endif
        producing = result == ProducerState::Pending;
        if (producing) return Result::Queued;
        return result == ProducerState::Uncertain ? Result::SignalFailed : Result::RecordingFailed;
    }
    if (producing) {
        const auto result = producer.Poll(adapter->V7(), adapter->Device(), queue, frame, &ready);
        if (result == ProducerState::Pending) return Result::Pending;
        if (result != ProducerState::Ready)
            return result == ProducerState::Uncertain ? Result::SignalFailed : Result::InvalidBinding;
    }
    const auto report = producing ? submission->Queue(queue, frame, ready, OpenVRSubmission::Destination::ShaderRead) :
                        status.inFlight ? submission->Submit(frame, runtime) :
                        submission->Queue(queue, frame, ticket->pair,
                            ticket->pair.target.state == D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE &&
                            ticket->pair.secondTarget.state == D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE
                                ? OpenVRSubmission::Destination::ShaderRead : OpenVRSubmission::Destination::CopySource);
    if (producing) {
        producing = false;
        (void)producer.Collect();
        // No pending stage may advance to Submit when the copy was refused.
        if (report.transfer != Result::Queued) {
            outcome.status = report.status;
            return report.transfer == Result::SignalFailed || report.transfer == Result::DeviceLost
                ? *report.transfer : Result::InvalidBinding;
        }
    }
#ifdef UGEVR_FIXTURE_SCENE
    if (report.status == SubmissionStatus::Submitted) {
        if (frame.number == SceneScoredFrame)
            scoredCopies = {report.leftReceipt, report.rightReceipt};
        SceneCompleteExplicitPair(runtime, frame);
    }
#endif
    if (mono && owner.context == &*mono && report.left) {
        mono->submitted = true;
        runtime->PostPresentHandoff();
        // Also cover terminal shutdown where focus may never return for
        // another successful WaitGetPoses.
        if (!mono->Signal()) return Result::SignalFailed;
    }
    outcome.status = report.status;
    if (report.left) outcome.left = static_cast<int>(*report.left);
    if (report.right) outcome.right = static_cast<int>(*report.right);
    return report.transfer.value_or(Result::InvalidBinding);
}

Result RenderProbe(int id) {
    const auto frame = *probeFrame;
    const auto valid = adapter->Check(id, frame.generation);
    if (valid != Result::Ready) return valid;
    if (!status.inFlight) {
        const auto result = producer.Start(adapter->V7(), adapter->Device(), adapter->Queue(), frame,
                                           ticket->pair, true);
        if (result == ProducerState::Pending) return Result::Queued;
        return result == ProducerState::Uncertain ? Result::SignalFailed : Result::RecordingFailed;
    }
    Stereo matching{};
    const auto result = producer.Poll(adapter->V7(), adapter->Device(), adapter->Queue(), frame, &matching);
    if (result == ProducerState::Pending) return Result::Pending;
    if (result == ProducerState::Ready) return Result::Complete;
    return result == ProducerState::Uncertain ? Result::SignalFailed : Result::InvalidBinding;
}

void UNITY_INTERFACE_API Render(int id, void* data) {
    std::lock_guard lock(mutex);
    if (id != status.eventId || !status.callbackOutstanding ||
        reinterpret_cast<uintptr_t>(data) != lastToken) return;
    status.callbackOutstanding = false;
    if (xr) {
        const auto previousSession = xr->report.frame.generation;
        xr->Render(adapter ? &*adapter : nullptr, id, ticket ? ticket->pair : Stereo{}, xrGeneration);
        if (passes && (xr->report.frame.generation != previousSession ||
            xr->report.phase == XRPhase::Closing || xr->report.phase == XRPhase::Closed))
            passes->ham.Clear();
        const auto result = xr->report.transfer;
        if (status.generation == xr->generation &&
            (result == Result::WrongQueue || result == Result::WrongDevice || result == Result::InvalidBinding ||
             result == Result::DeviceLost || result == Result::SignalFailed)) Invalidate(result);
        ticket.reset();
        return;
    }
    if (stopped || !ticket || ticket->generation != status.generation) return;

    const auto result = probeFrame ? RenderProbe(id) : status.ownerPending ? RenderOpenVR(id) :
        status.inFlight ? adapter->Poll(id, status.generation) :
                          adapter->Copy(id, status.generation, ticket->pair);
    if (status.ownerPending) outcome.transfer = result;
    ticket.reset();
    status.result = result;
    switch (result) {
    case Result::Queued:
    case Result::Pending:
        status.inFlight = true;
        break;
    case Result::Complete:
        status.inFlight = false;
        break;
    case Result::SignalFailed:
        status.retirementRequired = true; // Execute may have succeeded.
        Invalidate(result);
        break;
    case Result::InvalidTexture:
    case Result::InvalidState:
    case Result::RecordingFailed:
        break;
    default:
        Invalidate(result);
    }
}

RenderRequest Request(uint64_t generation, const Stereo* pair, const OpenVRFrame* frame = nullptr,
                      const OpenVROwner* host = nullptr, bool pattern = false, bool probe = false) {
    std::lock_guard lock(mutex);
    if (xr || stopped || !generation || generation != status.generation || status.callbackOutstanding ||
        status.retirementRequired || status.inFlight != (pair == nullptr) || lastToken == UINTPTR_MAX)
        return {};
    if (pair && (status.ownerPending || probeFrame)) return {};
    if (mono && pair) {
        const auto& m = *mono;
        const auto& staged = m.output.eyes;
        const auto same = [](Texture a, Texture b) { return a.resource == b.resource && a.state == b.state; };
        if (!m.compositor || host != &m.vrHost || !frame || pattern || probe || !m.staged ||
            !same(pair->left, staged.left) || !same(pair->right, staged.right) ||
            !same(pair->target, staged.target) || !same(pair->secondTarget, staged.secondTarget)) return {};
    }
    if (probe) {
        if (!frame || !frame->number || !frame->revision || !pair) return {};
        probeFrame = *frame;
    } else if (frame) {
        if (!host || !host->current || !host->joined || !host->retired ||
            !frame->number || !frame->revision ||
            (generation == outcome.frame.generation && frame->number <= outcome.frame.number)) return {};
        owner = *host;
        status.ownerPending = true;
        outcome = {*frame, SubmissionStatus::Copy, Result::Ready, -1, -1};
    }
    auto& next = ticket.emplace();
    next.generation = generation;
    next.pattern = pattern;
    if (pair) {
        next.pair = *pair;
        next.resources[0] = pair->left.resource;
        next.resources[1] = pair->right.resource;
        next.resources[2] = pair->target.resource;
        next.resources[3] = pair->secondTarget.resource;
    }
    status.callbackOutstanding = true;
    return {Render, status.eventId, reinterpret_cast<void*>(++lastToken)};
}
}

// Use the same ticket sequence and configured queue access as Copy and XR.
// A separate flush event orders a private signal after Unity reconciles the
// resource states. An interrupted event retains the Unity fence as fallback.
namespace {
void UNITY_INTERFACE_API MonoEvent(int id, void* data) {
    std::lock_guard lock(mutex);
    if (!mono || id != status.eventId || !status.callbackOutstanding || mono->unityValue ||
        reinterpret_cast<uintptr_t>(data) != lastToken) return;
    auto& m = *mono;
    status.callbackOutstanding = false;
    if (!adapter || m.generation != status.generation ||
        adapter->Check(id, m.generation) != Result::Ready || adapter->Queue() != m.queue.Get()) {
        m.failed = true;
        return;
    }
    if (m.waiting) m.failed = !m.Pose(outcome.frame);
    else {
        m.failed = !m.Stage(*adapter);
        status.callbackOutstanding = !m.failed;
    }
}

void UNITY_INTERFACE_API MonoFlush(int id, void* data) {
    std::lock_guard lock(mutex);
    if (!mono || id != status.eventId || !status.callbackOutstanding ||
        reinterpret_cast<uintptr_t>(data) != lastToken || !mono->unityValue) return;
    status.callbackOutstanding = false;
    if (!adapter || adapter->Check(id, mono->generation) != Result::Ready ||
        adapter->Queue() != mono->queue.Get() ||
        (adapter->Commands().ConfigureEvent && !mono->Signal())) mono->failed = true;
    else mono->staged = true;
}
}

static bool WarpCompilerReady() noexcept {
    auto compiler = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!compiler) return false;
    const bool ready = GetProcAddress(compiler, "D3DCompile") &&
        SUCCEEDED(__HrLoadAllImportsForDll("D3DCOMPILER_47.dll"));
    FreeLibrary(compiler);
    return ready;
}

extern "C" UNITY_INTERFACE_EXPORT void* UNITY_INTERFACE_API UgevrD3D12MonoOpen(
    uint64_t generation, ID3D12CommandQueue* queue, vr::IVRCompositor* compositor,
    PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance destroy, int warp) {
    std::lock_guard lock(mutex);
    if (mono || !adapter || !generation || status.generation != generation || status.ownerPending ||
        status.callbackOutstanding || status.inFlight || status.retirementRequired || stopped ||
        queue != adapter->Queue() || (!compositor && (!get || !destroy))) return nullptr;
    auto& m = mono.emplace();
    if (FAILED(adapter->Device()->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&m.fence)))) {
        mono.reset();
        return nullptr;
    }
    m.generation = generation;
    m.queue = queue;
    m.compositor = compositor;
    m.warp = warp != 0 && WarpCompilerReady();
    m.vrHost = {&m, MonoSession::Current, MonoSession::Joined, MonoSession::Retired};
    m.xrHost = {get, destroy, &m, MonoSession::Access, MonoSession::Joined};
    return compositor ? static_cast<void*>(&m.vrHost) : static_cast<void*>(&m.xrHost);
}

extern "C" UNITY_INTERFACE_EXPORT RenderRequest UNITY_INTERFACE_API UgevrD3D12MonoPrepare(
    uint64_t generation, const MonoInput* input, UnityRenderingEventAndData* flush) {
    std::lock_guard lock(mutex);
    if (!mono || !flush || mono->failed || stopped || !generation || generation != status.generation ||
        generation != mono->generation || status.callbackOutstanding || status.inFlight ||
        status.retirementRequired || lastToken == UINTPTR_MAX || !mono->Idle()) return {};
    auto& m = *mono;
    if (!input) {
        if (!m.compositor) return {};
        *flush = nullptr;
    } else {
        if (input->depth[0] && (!m.warp || !xr || !xr->WarpAvailable())) return {};
        if (m.submitted || (m.compositor ? status.ownerPending :
            !xr || xr->report.phase != XRPhase::Predicted)) return {};
        m.input = *input;
        for (unsigned i = 0; i < 2; ++i) {
            m.sources[i] = input->color[i];
            m.sources[i+2] = input->depth[i];
            m.sources[i+4] = input->motion[i];
        }
        *flush = MonoFlush;
    }
    m.staged = false;
    m.waiting = !input;
    status.callbackOutstanding = true;
    return {MonoEvent, status.eventId, reinterpret_cast<void*>(++lastToken)};
}

// Called only after the issuer has shut down its OpenVR instance. No
// compositor pointer may be borrowed after this terminal acknowledgement.
extern "C" UNITY_INTERFACE_EXPORT int UNITY_INTERFACE_API UgevrD3D12MonoClosedVR(uint64_t generation) {
    std::lock_guard lock(mutex);
    if (!mono || mono->generation != generation || !mono->compositor || status.callbackOutstanding ||
        status.inFlight || !mono->Idle() || mono->failed) return 0;
    mono->compositor = nullptr;
    mono->consumed = outcome.frame;
    mono->submitted = false;
    mono->staged = false;
    return 1;
}

extern "C" UNITY_INTERFACE_EXPORT int UNITY_INTERFACE_API UgevrD3D12MonoRead(
    uint64_t generation, MonoOutput* output) {
    std::lock_guard lock(mutex);
    if (!mono || !output || mono->failed || !generation || generation != status.generation ||
        generation != mono->generation) return -1;
    if (status.callbackOutstanding || !mono->Idle()) return 0;
    for (auto& resource : mono->sources) resource.Reset();
    *output = mono->output;
    return 1 + (xr && xr->WarpAvailable() ? 1 : 0);
}

SteamXRStatus UNITY_INTERFACE_API UgevrD3D12SteamXRStatus() {
    std::lock_guard lock(mutex);
    return xr && xr->steam ? xr->steam->status : SteamXRStatus{};
}

bool UNITY_INTERFACE_API UgevrD3D12TakeSteamXRReceipt(
    uint64_t generation, uint64_t sequence, XRStatus* report, SteamXRStatus* stream) {
    std::lock_guard lock(mutex);
    return !status.callbackOutstanding && xr && xr->steam &&
        xr->steam->receipt.Take(generation, sequence, report, stream);
}

XRStatus UNITY_INTERFACE_API UgevrD3D12XRStatus() {
    std::lock_guard lock(mutex);
    return xr ? xr->report : XRStatus{};
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API UgevrD3D12ReadActions(
    const ugevr::openxr::Frame* frame, ugevr::openxr::ActionPair* pair) {
    std::lock_guard lock(mutex);
    return xr && !status.callbackOutstanding && frame && pair && xr->report.phase == XRPhase::Predicted &&
        xr->motion.Snapshot(*frame, *pair);
}

extern "C" UNITY_INTERFACE_EXPORT bool UNITY_INTERFACE_API UgevrD3D12Haptic(
    unsigned hand, float amplitude, int64_t time) {
    std::lock_guard lock(mutex);
    return xr && xr->motion.enabled && xr->motion.feedback.Queue(hand, amplitude, amplitude > 0 ? 30000000 : 0, 0, time);
}

static RenderRequest RequestXR(uint64_t generation, XRStep step,
    const ugevr::openxr::Frame* frame, const Texture* eyes, const XROwner* host, bool gaze,
    const XRSpaceWarpFrame* snapshots, bool motion = false) {
    std::lock_guard lock(mutex);
    if (mono) {
        if (mono->compositor || (host && (host != &mono->xrHost || step != XRStep::Start))) return {};
        if (step == XRStep::Finish) {
            if (!eyes || !MonoSession::Access(&*mono, mono->queue.Get(), {}, eyes)) return {};
            if (snapshots) {
                for (unsigned i = 0; i < 2; ++i)
                    if (snapshots->depth[i] != mono->output.depth[i] ||
                        snapshots->motion[i] != mono->output.motion[i]) return {};
            }
        }
    }
    if (probeFrame || status.eventId < 0 || status.callbackOutstanding || status.inFlight ||
        status.retirementRequired || lastToken == UINTPTR_MAX) return {};
    if (step == XRStep::Start || step == XRStep::StartSteam || step == XRStep::StartSteamSrp) {
        if (stopped || !generation || generation != status.generation || status.ownerPending ||
            !host || !host->get || !host->destroy || !host->access || !host->joined) return {};
        xr.emplace(generation, *host);
        xr->requestEyeGaze = gaze;
        if (mono && host == &mono->xrHost) {
            xr->monoWarp = mono->warp;
            xr->monoColorFormat = &mono->colorFormat;
        }
        xr->motion.enabled = motion;
        status.ownerPending = true;
    }
    if (!xr || xr->generation != generation || !xr->Prepare(step, frame, eyes)) return {};
    if (snapshots && !xr->StageWarp(*snapshots, eyes)) return {};
    if (mono && (step == XRStep::Skip || step == XRStep::Predict)) mono->staged = false;
    auto& next = ticket.emplace();
    next.generation = generation;
    if (step == XRStep::Finish || step == XRStep::AdoptSteamSrp) {
        next.pair.left = eyes[0];
        next.pair.right = eyes[1];
        next.resources[0] = eyes[0].resource;
        next.resources[1] = eyes[1].resource;
    }
    status.callbackOutstanding = true;
    return {Render, status.eventId, reinterpret_cast<void*>(++lastToken)};
}

extern "C" UNITY_INTERFACE_EXPORT RenderRequest UNITY_INTERFACE_API UgevrD3D12StartMotion(
    uint64_t generation, const XROwner* host) {
    return RequestXR(generation, XRStep::Start, nullptr, nullptr, host, true, nullptr, true);
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12XR(uint64_t generation, XRStep step,
    const ugevr::openxr::Frame* frame, const Texture* eyes, const XROwner* host) {
    return RequestXR(generation, step, frame, eyes, host, false, nullptr);
}

extern "C" UNITY_INTERFACE_EXPORT RenderRequest UNITY_INTERFACE_API UgevrD3D12StartXRWithGaze(
    uint64_t generation, XRStep step, const XROwner* host) {
    if (step != XRStep::Start && step != XRStep::StartSteam && step != XRStep::StartSteamSrp) return {};
    return RequestXR(generation, step, nullptr, nullptr, host, true, nullptr);
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12XRFinishWarp(uint64_t generation,
    const ugevr::openxr::Frame* frame, const Texture* eyes, const XRSpaceWarpFrame* snapshots) {
    if (!snapshots) return {};
    return RequestXR(generation, XRStep::Finish, frame, eyes, nullptr, false, snapshots);
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12OpenVR(const OpenVRFrame* frame, const Stereo* pair,
                                                  const OpenVROwner* host) {
    return frame && pair ? Request(frame->generation, pair, frame, host) : RenderRequest{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternOpenVR(const OpenVRFrame* frame, const Stereo* pair,
                                                         const OpenVROwner* host) {
    return frame && pair ? Request(frame->generation, pair, frame, host, true) : RenderRequest{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12PatternProbe(const OpenVRFrame* frame, const Stereo* pair) {
    return frame && pair ? Request(frame->generation, pair, frame, nullptr, false, true) : RenderRequest{};
}

bool UNITY_INTERFACE_API UgevrD3D12ReadPattern(const OpenVRFrame* frame, uint8_t* left, uint8_t* right,
    unsigned bytes, uint64_t* expected, uint64_t* observed) {
    std::lock_guard lock(mutex);
    if (!frame || !probeFrame || !(*frame == *probeFrame) || status.generation != frame->generation ||
        status.result != Result::Complete || status.inFlight || status.callbackOutstanding ||
        !expected || !observed || !producer.Read(*frame, left, right, bytes, *expected, *observed)) return false;
    probeFrame.reset();
    return producer.Collect();
}

OpenVRBinding UNITY_INTERFACE_API UgevrD3D12OpenVRBinding(uint64_t generation) {
    std::lock_guard lock(mutex);
    if (!generation || generation != status.generation || !adapter || stopped || xr ||
        status.retirementRequired || !adapter->Device() || !adapter->Queue()) return {};
    return {adapter->Device(), adapter->Queue()};
}

void* UNITY_INTERFACE_API UgevrD3D12PinTexture(uint64_t generation, ID3D12Resource* texture) {
    std::lock_guard lock(mutex);
    if (!texture || !generation || generation != status.generation || !adapter || stopped || xr ||
        !adapter->Device() || !adapter->Queue()) return nullptr;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<IUnknown> identity;
    if (FAILED(texture->GetDevice(IID_PPV_ARGS(&device))) || device.Get() != adapter->Device() ||
        FAILED(texture->QueryInterface(IID_PPV_ARGS(&identity)))) return nullptr;
    return identity.Detach();
}

void UNITY_INTERFACE_API UgevrD3D12UnpinTexture(void* identity) {
    if (identity) static_cast<IUnknown*>(identity)->Release();
}

namespace {
struct FixtureTextures {
    Microsoft::WRL::ComPtr<ID3D12Resource> resources[4];
};
}

bool UNITY_INTERFACE_API UgevrD3D12AllocateFixture(uint64_t generation, FixtureAllocation* output) {
    if (!output) return false;
    std::lock_guard lock(mutex);
    *output = {};
    if (!generation || generation != status.generation || !adapter || stopped || xr ||
        status.ownerPending || probeFrame || status.callbackOutstanding || status.inFlight || status.retirementRequired) return false;
    auto* api = adapter->V7();
    auto* device = adapter->Device();
    if (!api || !api->GetFrameFence || !api->GetNextFrameFenceValue || !api->ExecuteCommandList ||
        !device || !adapter->Queue() || FAILED(device->GetDeviceRemovedReason())) return false;
    std::unique_ptr<FixtureTextures> textures(new (std::nothrow) FixtureTextures);
    if (!textures) return false;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    heap.CreationNodeMask = heap.VisibleNodeMask = 1;
    if (!AllocateFixtureTextures(textures->resources, [&](auto& resource, const auto& desc, auto state) {
        return SUCCEEDED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, state,
                                                          nullptr, IID_PPV_ARGS(&resource)));
    }) || FAILED(device->GetDeviceRemovedReason())) return false;
    const auto texture = [&](unsigned i) { return Texture{textures->resources[i].Get(), FixtureTextureState(i)}; };
    output->generation = generation;
    output->pair = {texture(0), texture(1), texture(2), texture(3)};
    output->owner = textures.release();
    return true;
}

void UNITY_INTERFACE_API UgevrD3D12ReleaseFixture(void* allocation) {
    delete static_cast<FixtureTextures*>(allocation);
}

#ifdef UGEVR_FIXTURE_SCENE
bool UNITY_INTERFACE_API UgevrD3D12SceneQueueCopy(const OpenVRFrame* frame, SceneQueueCopy* output) {
    std::lock_guard lock(mutex);
    if (!frame || !output || frame->number != SceneScoredFrame || !(*frame == outcome.frame) ||
        stopped || !adapter || !submission || !runtimeLease.Held() || ticket || producing || status.inFlight ||
        status.callbackOutstanding || status.retirementRequired || outcome.status != SubmissionStatus::Submitted ||
        frame->generation != status.generation || FAILED(adapter->Device()->GetDeviceRemovedReason()))
        return false;
    const auto complete = [&](const AppQueueCopyReceipt& original) {
        const auto checked = submission->QueryAppQueueCopyRetirement(original.texture, adapter->Queue());
        return original.queueIdentity && original.textureToken && original.fenceValue && original.signalSucceeded &&
            checked.appQueueCopyRetired && checked.textureToken == original.textureToken &&
            checked.fenceValue == original.fenceValue && checked.frameIndex == frame->number &&
            original.frameIndex == frame->number && checked.queueIdentity == original.queueIdentity;
    };
    const auto& left = scoredCopies[0];
    const auto& right = scoredCopies[1];
    if (left.textureToken == right.textureToken || left.fenceValue >= right.fenceValue ||
        left.queueIdentity != right.queueIdentity || !complete(left) || !complete(right)) return false;
    const auto luid = adapter->Device()->GetAdapterLuid();
    *output = {(uint64_t{static_cast<uint32_t>(luid.HighPart)} << 32) | luid.LowPart,
               left.textureToken, right.textureToken, left.fenceValue, right.fenceValue};
    return true;
}

bool UNITY_INTERFACE_API UgevrD3D12ParkWarmup(const OpenVRFrame* frame, void* finalToken) {
    std::lock_guard lock(mutex);
    const bool expected = frame && (frame->number <= SceneWarmupCap
        ? frame->number == uint64_t{warmupsParked} + 1
        : frame->number < SceneScoredFrame + 4 && SceneAuthenticated() &&
            (lastParkedSceneFrame < SceneScoredFrame ? frame->number == SceneScoredFrame
                                                     : frame->number == lastParkedSceneFrame + 1));
    // All render events serialize here; requests are single-outstanding and
    // the last exact callback must have completed the successful warmup.
    if (!expected || warmupsParked >= parkedWarmups.size() ||
        frame->revision != 1 || !(*frame == outcome.frame) ||
        !finalToken || reinterpret_cast<uintptr_t>(finalToken) != lastToken ||
        stopped || !adapter || frame->generation != status.generation || xr || probeFrame ||
        ticket || producing || status.callbackOutstanding || status.inFlight || status.retirementRequired ||
        !status.ownerPending || status.result != Result::Complete || outcome.transfer != Result::Complete ||
        outcome.status != SubmissionStatus::Submitted || outcome.left || outcome.right) return false;
    std::unique_ptr<OpenVRLease> storage(new (std::nothrow) OpenVRLease);
    if (!storage || !runtimeLease.Park(*frame, *storage)) return false;
    parkedWarmups[warmupsParked++] = storage.release();
    lastParkedSceneFrame = frame->number;
    scoredCopies = {};
    submission.reset();
    queuedRuntime = nullptr;
    owner = {};
    status.ownerPending = false;
    status.result = Result::Ready;
    return true;
}
#endif

OpenVROutcome UNITY_INTERFACE_API UgevrD3D12Outcome() {
    std::lock_guard lock(mutex);
    return outcome;
}

int UNITY_INTERFACE_API UgevrD3D12ReadXRHam(int eye, float* pairs, int capacity, int* count, uint64_t* generation) {
    std::lock_guard lock(mutex);
    const auto* mesh = xr && !status.callbackOutstanding ? xr->Mask(static_cast<unsigned>(eye)) : nullptr;
    if (mesh) return mesh->Read(pairs, capacity, count, generation);
    if (count) *count = 0;
    if (generation) *generation = 0;
    return 0;
}

bool UNITY_INTERFACE_API UgevrD3D12SyncXRHam() {
    std::lock_guard lock(mutex);
    if (!xr || status.callbackOutstanding || !EnsurePasses()) return false;
    auto& ham = passes->ham;
    const auto* left = xr->Mask(0);
    const auto* right = xr->Mask(1);
    if (!left || !right || left->xy.empty() || right->xy.empty()) {
        if (ham.Generation(0) || ham.Generation(1)) ham.Clear();
        return false;
    }
    for (unsigned eye = 0; eye < 2; ++eye) {
        const auto* mesh = eye ? right : left;
        if (ham.Generation(eye) != mesh->generation && !ham.Upload(eye, *mesh)) {
            ham.Clear();
            return false;
        }
    }
    return true;
}

bool UNITY_INTERFACE_API UgevrD3D12HamUpload(unsigned eye, const float* xy, unsigned count, uint64_t generation) {
    std::lock_guard lock(mutex);
    return EnsurePasses() && passes->ham.Upload(eye, xy, count, generation);
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12HamQueue(unsigned eye, ID3D12Resource* depth, bool reversedZ) {
    std::lock_guard lock(mutex);
    if (!EnsurePasses() || !passes->ham.Ready(eye, depth, reversedZ, QueuedPasses(true))) return {};
    PassTicket job{};
    job.eye = eye;
    job.mesh = passes->ham.Generation(eye);
    job.reversed = reversedZ;
    job.resources[0] = depth;
    return QueuePass(std::move(job));
}

void UNITY_INTERFACE_API UgevrD3D12HamClear() {
    std::lock_guard lock(mutex);
    if (!passes) return;
    passes->ham.Clear();
    for (auto& slot : passTickets) if (slot.mesh) slot = PassTicket{slot.token};
}

bool UNITY_INTERFACE_API UgevrD3D12CasIsAvailable() {
    std::lock_guard lock(mutex);
    return EnsurePasses() && !passes->casFailed && passes->cas.Initialize();
}

bool UNITY_INTERFACE_API UgevrD3D12CasFailed() {
    std::lock_guard lock(mutex);
    if (!passes || !passes->casFrameFailed) return false;
    passes->casFrameFailed = false;
    return true;
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12CasQueuePair(const Stereo* pair, float sharpness,
                                                        unsigned leftFlags, unsigned rightFlags) {
    std::lock_guard lock(mutex);
    if (!pair || !EnsurePasses() || passes->casFailed) return {};
    if ((leftFlags & ~7u) || (rightFlags & ~3u)) return {};
    const unsigned queued = QueuedPasses(false);
    if (leftFlags & kCasUnityStateTracked) {
        if (!(recording.v7 && recording.v7->ExecuteCommandList) &&
            !(recording.v6 && recording.v6->ExecuteCommandList)) return {};
        const uint64_t completed = passes->fence ? passes->fence->GetCompletedValue() : UINT64_MAX;
        if (completed == UINT64_MAX) return {};
        unsigned freeSlots = 0;
        for (const auto& candidate : passes->casSlots)
            if (candidate.fenceValue <= completed) ++freeSlots;
        if (freeSlots <= queued) return {};
    }
    if (!passes->cas.PreparePair(*pair, leftFlags & 3u, rightFlags & 3u, queued)) return {};
    PassTicket job{};
    job.sharpness = sharpness;
    job.leftFlags = leftFlags;
    job.rightFlags = rightFlags;
    job.pair = *pair;
    job.resources[0] = pair->left.resource;
    job.resources[1] = pair->right.resource;
    job.resources[2] = pair->target.resource;
    job.resources[3] = pair->secondTarget.resource;
    return QueuePass(std::move(job));
}

bool UNITY_INTERFACE_API UgevrD3D12CancelPass(void* data) {
    std::lock_guard lock(mutex);
    const auto token = reinterpret_cast<uintptr_t>(data);
    auto& slot = passTickets[token % std::size(passTickets)];
    if (!token || slot.token != token) return false;
    slot = {};
    return true;
}

namespace {
RenderRequest QueueVrsLocked(const VrsEye& eye, const ugevr::vrs::GazeSample& gaze, bool eyeGazeActive) {
    if (stopped || !vrsSupported || (retiringVrs && !CollectVrs()) ||
        eye.eye > 1 || !eye.width || !eye.height ||
        eye.width > ugevr::vrs::kMaxRenderTargetDimension || eye.height > ugevr::vrs::kMaxRenderTargetDimension ||
        !eye.preset || eye.preset > 3 || lastVrsToken > UINTPTR_MAX - 7) return {};
    const auto token = lastVrsToken + 4;
    auto& slot = vrsTickets[(token >> 2) % std::size(vrsTickets)];
    if (slot.token) return {};
    if (!vrsSession) vrsSession = new (std::nothrow) VrsSession(recording);
    if (!vrsSession) return {};
    slot = {token, lastGeneration, eye, gaze, eyeGazeActive};
    lastVrsToken = token;
    return {RenderVrs, status.eventId + 1, reinterpret_cast<void*>(token)};
}
}

bool UNITY_INTERFACE_API UgevrD3D12VrsAvailable() {
    std::lock_guard lock(mutex);
    return !stopped && vrsSupported && (!retiringVrs || CollectVrs());
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12VrsQueue(const VrsEye* eye) {
    std::lock_guard lock(mutex);
    return eye ? QueueVrsLocked(*eye, {}, false) : RenderRequest{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12VrsQueueGaze(const VrsEyeGaze* eye) {
    std::lock_guard lock(mutex);
    if (!eye) return {};
    const bool active = eye->eyeGazeActive != 0;
    const auto gaze = active
        ? ugevr::vrs::GazeSample::FromCenter(eye->centerX, eye->centerY, eye->dirtyThreshold, eye->gazeValid != 0)
        : ugevr::vrs::GazeSample{};
    return QueueVrsLocked(eye->base, gaze, active);
}

int UNITY_INTERFACE_API UgevrD3D12VrsStatus(uint32_t* tileSize, uint32_t* etfrActive) {
    std::lock_guard lock(mutex);
    if (tileSize) *tileSize = 0;
    if (etfrActive) *etfrActive = 0;
    if (stopped || !vrsSupported || (retiringVrs && !CollectVrs())) return 0;
    if (tileSize) *tileSize = vrsCapabilities.tileSize;
    if (etfrActive && vrsSession) {
        const auto s = vrsSession->scene.Status();
        *etfrActive = (s.eyeUsedEtfr[0] || s.eyeUsedEtfr[1]) ? 1u : 0u;
    }
    return 1;
}

PluginStatus UNITY_INTERFACE_API UgevrD3D12Status() {
    std::lock_guard lock(mutex);
    return status;
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12Copy(uint64_t generation, const Stereo* pair) {
    return pair ? Request(generation, pair) : RenderRequest{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12Poll(uint64_t generation) {
    return Request(generation, nullptr);
}

bool UNITY_INTERFACE_API UgevrD3D12Cancel(void* token) {
    std::lock_guard lock(mutex);
    if (!status.callbackOutstanding || reinterpret_cast<uintptr_t>(token) != lastToken) return false;
    if (xr) xr->Close();
    ticket.reset();
    status.callbackOutstanding = false;
    return true;
}

bool UNITY_INTERFACE_API UgevrD3D12Drain(bool stop) {
    std::lock_guard lock(mutex);
    if (mono && (status.callbackOutstanding || !mono->Idle() || mono->submitted)) return false;
    if (probeFrame && !stop) return false;
    if (stop) {
        stopped = true;
        Invalidate(Result::InvalidBinding);
    }
    const bool producerDone = !producing && producer.Collect();
    status.retirementRequired = Transfer::Collect() != 0 || (!producing && !producerDone);
    if (status.callbackOutstanding || status.inFlight || status.retirementRequired || !RecordingIdle()) return false;
    if (xr) {
        if (xr->report.phase != XRPhase::Closed ||
            !xr->host.joined(xr->host.context, reinterpret_cast<void*>(lastToken))) return false;
        xr.reset();
        status.ownerPending = false;
    } else if (status.ownerPending) {
        if (!owner.joined(owner.context, reinterpret_cast<void*>(lastToken))) return false;
        if (runtimeLease.Held() && (!owner.retired(owner.context, outcome.frame) ||
                                    !runtimeLease.Retire(outcome.frame))) return false;
        queuedRuntime = nullptr;
        owner = {};
        status.ownerPending = false;
    }
    if (stop) mono.reset();
    return true;
}

// Unity serializes load/unload. Do not hold the state lock across registration.
static void RegisterGraphics(IUnityInterfaces* unity, bool late) {
    if (module || !unity || !unity->GetInterface) return;
    auto* gfx = unity->Get<IUnityGraphics>();
    if (!gfx || !gfx->ReserveEventIDRange || !gfx->RegisterDeviceEventCallback ||
        !gfx->UnregisterDeviceEventCallback) return;
    const int id = gfx->ReserveEventIDRange(2);
    if (id < 0 || id == INT_MAX) return;
    // Hold a loader reference before publishing any function pointer.
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                           reinterpret_cast<LPCWSTR>(&module), &module)) return;
    {
        std::lock_guard lock(mutex);
        registry = unity;
        graphics = gfx;
        status.eventId = id;
        stopped = false;
    }
    gfx->RegisterDeviceEventCallback(DeviceEvent);
    if (late) DeviceEvent(kUnityGfxDeviceEventInitialize);
}

void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    RegisterGraphics(unity, true);
}

// IL2CPP players open the XR pre-init library before creating the device.
// Unity supplies its real registry here, but may never call UnityPluginLoad.
// Subscribe only; querying the device must wait for Unity's initialize event.
extern "C" UNITY_INTERFACE_EXPORT void UNITY_INTERFACE_API XRSDKPreInit(IUnityInterfaces* unity) {
    RegisterGraphics(unity, false);
}

void UNITY_INTERFACE_API UnityPluginUnload() {
    if (!graphics) return;
    bool safe;
    {
        std::lock_guard lock(mutex);
        stopped = true;
        Invalidate(Result::InvalidBinding);
        safe = !mono && !status.ownerPending && !status.callbackOutstanding && !status.retirementRequired && RecordingIdle();
#ifdef UGEVR_FIXTURE_SCENE
        safe = safe && !warmupsParked;
#endif
        status.eventId = -1;
        registry = nullptr;
    }
    graphics->UnregisterDeviceEventCallback(DeviceEvent);
    graphics = nullptr;
    // Unity's void hook cannot veto FreeLibrary. On contract violation quarantine
    // this instance for process lifetime, keeping stale code pointers mapped.
    if (safe) {
        FreeLibrary(module); // Unity still owns its reference throughout this hook.
        module = nullptr;
    }
}
