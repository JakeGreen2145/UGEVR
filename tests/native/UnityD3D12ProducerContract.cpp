#include "../../src/UnityD3D12Producer.h"
#include "../../src/UnityD3D12FixtureAllocation.h"
#include "../../src/UnityD3D12SteamXRFixture.h"
#include <cstdio>
#include <cstdlib>

using namespace ugevr::d3d12;

#define CHECK(ok) do { if (!(ok)) { std::fprintf(stderr, "Producer check failed at %d: %s\n", __LINE__, #ok); std::abort(); } } while (false)

struct InertRecorder {
    uint64_t completed = 4, next = 5, returned = 5;
    bool current = true, closed = true, replacedOnRecord = false;
    unsigned records = 0, executions = 0;

    uint64_t Completed() const noexcept { return completed; }
    uint64_t Next() const noexcept { return next; }
    bool Current() const noexcept { return current; }
    bool Record() noexcept {
        ++records;
        if (replacedOnRecord) current = false;
        return closed;
    }
    uint64_t Execute() noexcept {
        CHECK(closed && current && records == 1);
        ++executions;
        return returned;
    }
};

static void AllocationContract() {
    for (unsigned limit = 0; limit <= 4; ++limit) {
        unsigned attempts{}, disposed{};
        struct Token {
            unsigned* disposed;
            ~Token() { ++*disposed; }
        };
        std::unique_ptr<Token> slots[4];
        const auto result = AllocateFixtureTextures(slots, [&](auto& slot, const auto& desc, auto state) {
            const auto i = attempts++;
            CHECK(desc.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D && desc.Width == 64 && desc.Height == 64);
            CHECK(desc.Format == DXGI_FORMAT_R8G8B8A8_UNORM && desc.DepthOrArraySize == 1 &&
                  desc.MipLevels == 1 && desc.SampleDesc.Count == 1 && desc.SampleDesc.Quality == 0);
            CHECK(desc.Flags == D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET &&
                  state == (i < 2 ? D3D12_RESOURCE_STATE_RENDER_TARGET : D3D12_RESOURCE_STATE_COPY_SOURCE));
            if (i == limit) return false;
            slot.reset(new Token{&disposed});
            return true;
        });
        CHECK(result == (limit == 4));
        for (const auto& slot : slots) CHECK(static_cast<bool>(slot) == result);
        CHECK(disposed == (result ? 0u : limit));
    }
}

static void PredictAheadReceiptContract() {
    SteamXRReceiptSlot slot;
    XRStatus report{};
    SteamXRStatus stream{};
    report.phase = XRPhase::Ready;
    report.outcome = ugevr::openxr::Outcome::Submitted;
    report.frame.generation = 7;
    report.frame.number = 11;
    report.frame.displayTime = 42;
    stream.submitted = 9;
    stream.displayTime = 42;
    stream.trigger = .5f;
    report.transfer = Result::Queued;
    CHECK(!slot.Save(report, stream));
    report.transfer = Result::Complete;
    CHECK(!slot.Save(report, stream)); // Action release still pending.
    stream.released = 1;
    report.end = XR_ERROR_RUNTIME_FAILURE;
    CHECK(!slot.Save(report, stream));
    report.end = XR_SUCCESS;
    CHECK(slot.Save(report, stream));
    report.frame.number++;
    report.views[0].pose.position.x = 3.f;
    stream.trigger = 0.f;
    CHECK(!slot.Save(report, stream)); // The next prediction cannot overwrite the previous receipt.
    XRStatus previous{};
    SteamXRStatus previousStream{};
    CHECK(!slot.Take(8, 9, &previous, &previousStream));
    CHECK(!slot.Take(7, 10, &previous, &previousStream));
    CHECK(!slot.Take(7, 9, nullptr, &previousStream));
    CHECK(slot.Take(7, 9, &previous, &previousStream));
    CHECK(previous.frame.number == 11 && previous.views[0].pose.position.x == 0.f &&
        previousStream.trigger == .5f && previousStream.released == 1);
    CHECK(!slot.Take(7, 9, &previous, &previousStream));
    stream.submitted = 90;
    CHECK(!slot.Save(report, stream));
}

int main() {
    AllocationContract();
    PredictAheadReceiptContract();
    ProducerFlight<InertRecorder> explicitTiming;
    unsigned called = 0;
    const auto beforeExecute = [&] {
        CHECK(explicitTiming.driver.records == 1 && explicitTiming.driver.executions == 0);
        ++called;
        return true;
    };
    CHECK(explicitTiming.Start(beforeExecute) == ProducerState::Pending && called == 1);
    CHECK(explicitTiming.Start(beforeExecute) == ProducerState::Pending && called == 1);
    ProducerFlight<InertRecorder> refusedTiming;
    CHECK(refusedTiming.Start([] { return false; }) == ProducerState::Refused);
    CHECK(refusedTiming.driver.executions == 0 && refusedTiming.Releasable());
    ProducerFlight<InertRecorder> flight;
    CHECK(flight.Poll(true) == ProducerState::Empty);
    flight.driver.returned = 7;
    CHECK(flight.Start() == ProducerState::Pending && flight.driver.executions == 1);
    CHECK(flight.Start() == ProducerState::Pending && flight.driver.executions == 1);
    CHECK(!flight.Releasable() && flight.Poll(true) == ProducerState::Pending);
    flight.driver.completed = 6;
    CHECK(flight.Poll(true) == ProducerState::Pending);
    flight.driver.completed = 7;
    CHECK(flight.Poll(true) == ProducerState::Ready && flight.Releasable());

    ProducerFlight<InertRecorder> changed;
    CHECK(changed.Start() == ProducerState::Pending);
    CHECK(changed.Poll(false) == ProducerState::Pending && !changed.Releasable());
    changed.driver.completed = 5;
    CHECK(changed.Poll(true) == ProducerState::Stale && changed.Releasable());

    for (unsigned i = 0; i < 5; ++i) {
        ProducerFlight<InertRecorder> invalid;
        if (i == 0) invalid.driver.closed = false;
        if (i == 1) invalid.driver.replacedOnRecord = true;
        if (i == 2) invalid.driver.next = invalid.driver.completed;
        if (i == 3) invalid.driver.completed = UINT64_MAX;
        if (i == 4) invalid.driver.current = false;
        CHECK(invalid.Start() == ProducerState::Refused && !invalid.driver.executions && invalid.Releasable());
    }
    for (const auto receipt : {uint64_t{0}, uint64_t{4}, UINT64_MAX}) {
        ProducerFlight<InertRecorder> ambiguous;
        ambiguous.driver.returned = receipt;
        CHECK(ambiguous.Start() == ProducerState::Uncertain && ambiguous.driver.executions == 1);
        ambiguous.driver.completed = 9;
        CHECK(ambiguous.Poll(true) == ProducerState::Uncertain && !ambiguous.Releasable());
    }
    ProducerFlight<InertRecorder> lost;
    CHECK(lost.Start() == ProducerState::Pending);
    lost.driver.completed = UINT64_MAX;
    CHECK(lost.Poll(false) == ProducerState::Uncertain && !lost.Releasable());
    std::puts("V7 allocation and fence contract: no execute after partial record, receipt validation, pending, stale and sticky uncertainty pass.");
}
