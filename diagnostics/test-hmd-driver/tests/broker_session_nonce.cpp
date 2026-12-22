#include "broker_session_nonce.h"
#include "../../../src/OpenVRBrokerSessionNonce.h"
#include <cstdio>
#include <cstring>
#include <string>
#include <string_view>

namespace {

constexpr char kValidLower[] = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
constexpr char kValidUpper[] = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
constexpr char kValidMixed[] = "0123456789AbCdEf0123456789aBcDeF0123456789ABCDEF0123456789abcdef";
constexpr char kAllZero[]    = "0000000000000000000000000000000000000000000000000000000000000000";
constexpr char kAllMax[]     = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";

int TestNonceParsing() {
    ugevr::test_hmd::BrokerSessionNonce out{};

    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidLower, out)) return 1;
    if (!out.valid || std::strcmp(out.text.data(), kValidLower) != 0) return 2;

    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidUpper, out)) return 3;
    if (!out.valid || std::strcmp(out.text.data(), kValidLower) != 0) return 4;

    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidMixed, out)) return 5;
    if (!out.valid || std::strcmp(out.text.data(), kValidLower) != 0) return 6;

    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kAllZero, out) || !out.valid) return 7;
    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kAllMax, out) || !out.valid) return 8;

    // Missing / wrong-length inputs must fail closed and clear previous valid state.
    if (ugevr::test_hmd::ParseBrokerSessionNonce("", out) || out.valid || out.text[0] != '\0') return 9;
    if (ugevr::test_hmd::ParseBrokerSessionNonce(std::string_view(kValidLower, 63), out) || out.valid) return 10;
    const std::string tooLong = std::string(kValidLower) + "a";
    if (ugevr::test_hmd::ParseBrokerSessionNonce(tooLong, out) || out.valid) return 11;

    // Leading/trailing whitespace, 0x prefix, hyphens, and non-hex ASCII boundaries must be rejected.
    std::string withLeadingSpace = std::string(" ") + std::string(kValidLower, 63);
    if (ugevr::test_hmd::ParseBrokerSessionNonce(withLeadingSpace, out) || out.valid) return 12;

    std::string withTrailingSpace = std::string(kValidLower, 63) + " ";
    if (ugevr::test_hmd::ParseBrokerSessionNonce(withTrailingSpace, out) || out.valid) return 13;

    std::string withPrefix = std::string("0x") + std::string(kValidLower, 62);
    if (ugevr::test_hmd::ParseBrokerSessionNonce(withPrefix, out) || out.valid) return 14;

    constexpr unsigned char kBadChars[] = {'/', ':', '@', 'G', '[', '`', 'g', 'z', '-', '\n', '\0', 0x80u, 0xFFu};
    for (unsigned char bad : kBadChars) {
        std::string mutated(kValidLower, 64);
        mutated[17] = static_cast<char>(bad);
        if (ugevr::test_hmd::ParseBrokerSessionNonce(mutated, out) || out.valid) return 15;
    }

    // ScrubNonce must zero all characters and clear valid.
    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidLower, out)) return 16;
    ugevr::test_hmd::ScrubNonce(out);
    if (out.valid) return 17;
    for (char c : out.text) {
        if (c != '\0') return 18;
    }
    return 0;
}

int TestConstantTimeCompare() {
    if (!ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(kValidLower, kValidLower)) return 20;
    if (!ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(kValidLower, kValidUpper)) return 21;
    if (!ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(kValidUpper, kValidMixed)) return 22;

    // Single-character differences at start, middle, and end must all fail.
    for (std::size_t pos : {std::size_t{0}, std::size_t{1}, std::size_t{31}, std::size_t{32}, std::size_t{63}}) {
        std::string diff(kValidLower, 64);
        diff[pos] = (diff[pos] == '0') ? '1' : '0';
        if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(kValidLower, diff)) return 23;
        if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(diff, kValidLower)) return 24;
    }

    // Malformed strings must NEVER compare equal, even to themselves.
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce("", "")) return 25;
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce("not-a-nonce", "not-a-nonce")) return 26;
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(kValidLower, "")) return 27;
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce("", kValidLower)) return 28;

    // Invalid struct operands must fail closed even if text bytes match.
    ugevr::test_hmd::BrokerSessionNonce a{};
    ugevr::test_hmd::BrokerSessionNonce b{};
    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidLower, a)) return 29;
    if (!ugevr::test_hmd::ParseBrokerSessionNonce(kValidLower, b)) return 30;
    if (!ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(a, b)) return 31;
    a.valid = false;
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(a, b)) return 32;
    a.valid = true;
    b.valid = false;
    if (ugevr::test_hmd::ConstantTimeEqualsBrokerSessionNonce(a, b)) return 33;
    return 0;
}

int TestSettingsReader() {
    ugevr::test_hmd::BrokerSessionNonce nonce{};
    int32_t errOut = -1;

    // 1. Missing setting (VRSettingsError_UnsetSettingHasNoDefault = 5).
    auto state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char* section, const char* key, char* buf, uint32_t len, int32_t* err) noexcept {
            if (std::strcmp(section, "driver_unityvrtest") != 0 || std::strcmp(key, "brokerSessionNonce") != 0) {
                *err = 3;
                return;
            }
            if (buf && len) buf[0] = '\0';
            *err = 5;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Missing || errOut != 5 || nonce.valid) return 40;

    // 2. Empty string value treated as missing.
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
            if (buf && len) buf[0] = '\0';
            *err = 0;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Missing || errOut != 0 || nonce.valid) return 41;

    // 3. Settings read failure (VRSettingsError_ReadFailed = 3).
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char*, uint32_t, int32_t* err) noexcept {
            *err = 3;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::SettingsError || errOut != 3 || nonce.valid) return 42;

    // 4. Valid uppercase value is parsed and canonicalized to lowercase.
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
            const std::size_t n = std::strlen(kValidUpper);
            if (len > n) {
                std::memcpy(buf, kValidUpper, n + 1);
            }
            *err = 0;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Valid || errOut != 0 || !nonce.valid ||
        std::strcmp(nonce.text.data(), kValidLower) != 0) return 43;

    // 5. Malformed 65-char value is NOT truncated into a valid 64-char nonce.
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
            const std::string overlong = std::string(kValidLower) + "f";
            if (len > overlong.size()) {
                std::memcpy(buf, overlong.c_str(), overlong.size() + 1);
            }
            *err = 0;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Malformed || nonce.valid) return 44;

    // 6. Overlong >= 127-char value filling entire buffer is rejected as malformed.
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
            std::memset(buf, 'a', len - 1);
            buf[len - 1] = '\0';
            *err = 0;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Malformed || nonce.valid) return 45;

    // 7. Unterminated buffer returned by buggy settings backend is rejected fail-closed.
    state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
        [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
            std::memset(buf, 'a', len);
            *err = 0;
        },
        nonce, &errOut);
    if (state != ugevr::test_hmd::BrokerNonceSettingState::Malformed || nonce.valid) return 46;

    return 0;
}

struct FakeOpenVRSystem {
    int stringCalls = 0;
    int int32Calls = 0;
    uint32_t lastDevice = 999;
    vr::ETrackedDeviceProperty lastStringProp = vr::Prop_Invalid;
    vr::ETrackedDeviceProperty lastInt32Prop = vr::Prop_Invalid;

    std::string noncePayload = kValidLower;
    uint32_t overrideReturnedLen = 0;
    bool skipTrailingNul = false;
    vr::ETrackedPropertyError nonceErr = vr::TrackedProp_Success;

    int32_t pidPayload = 4242;
    vr::ETrackedPropertyError pidErr = vr::TrackedProp_Success;

    uint32_t GetStringTrackedDeviceProperty(vr::TrackedDeviceIndex_t device,
                                            vr::ETrackedDeviceProperty prop,
                                            char* pchValue,
                                            uint32_t unBufferSize,
                                            vr::ETrackedPropertyError* pError) noexcept {
        ++stringCalls;
        lastDevice = device;
        lastStringProp = prop;
        if (pError) *pError = nonceErr;
        if (nonceErr != vr::TrackedProp_Success) {
            return 0;
        }
        const std::size_t copyLen = noncePayload.size() < unBufferSize ? noncePayload.size() : unBufferSize;
        if (pchValue && copyLen > 0) {
            std::memcpy(pchValue, noncePayload.data(), copyLen);
        }
        if (pchValue && unBufferSize > copyLen && !skipTrailingNul) {
            pchValue[copyLen] = '\0';
        } else if (pchValue && skipTrailingNul && copyLen < unBufferSize) {
            pchValue[copyLen] = 'X';
        }
        return overrideReturnedLen ? overrideReturnedLen : static_cast<uint32_t>(noncePayload.size() + 1);
    }

    int32_t GetInt32TrackedDeviceProperty(vr::TrackedDeviceIndex_t device,
                                          vr::ETrackedDeviceProperty prop,
                                          vr::ETrackedPropertyError* pError) noexcept {
        ++int32Calls;
        lastDevice = device;
        lastInt32Prop = prop;
        if (pError) *pError = pidErr;
        return pidErr == vr::TrackedProp_Success ? pidPayload : 0;
    }
};

// Compile-time verification that VerifyHmdBrokerSessionNonce binds cleanly to real vr::IVRSystem&.
using RealVerifySignature = ugevr::d3d12::BrokerSessionVerification (*)(vr::IVRSystem&, std::string_view, uint32_t) noexcept;
constexpr RealVerifySignature kRealVerifyFn = &ugevr::d3d12::VerifyHmdBrokerSessionNonce;

int TestOpenVRReaderHelper() {
    if (!kRealVerifyFn) return 59;

    // 1. Exact match with nonce + expected server PID.
    {
        FakeOpenVRSystem sys{};
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidUpper, 4242);
        if (!res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::Matched) return 60;
        if (res.observedServerPid != 4242) return 61;
        if (sys.stringCalls != 1 || sys.int32Calls != 1) return 62;
        if (sys.lastDevice != vr::k_unTrackedDeviceIndex_Hmd) return 63;
        if (sys.lastStringProp != ugevr::d3d12::kBrokerSessionNonceProperty) return 64;
        if (sys.lastInt32Prop != ugevr::d3d12::kBrokerServerPidProperty) return 65;
    }

    // 2. Nonce-only check (expectedServerPid == 0) succeeds even if PID property is absent.
    {
        FakeOpenVRSystem sys{};
        sys.pidErr = vr::TrackedProp_UnknownProperty;
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (!res.ok() || res.observedServerPid != 0 || res.pidPropertyError != vr::TrackedProp_UnknownProperty) return 66;
    }

    // 3. Invalid expected nonce fails closed without calling OpenVR.
    {
        FakeOpenVRSystem sys{};
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, "short", 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::InvalidExpectedNonce) return 67;
        if (sys.stringCalls != 0 || sys.int32Calls != 0) return 68;
    }

    // 4. Missing nonce property (UnknownProperty and ValueNotProvidedByDevice).
    for (auto err : {vr::TrackedProp_UnknownProperty, vr::TrackedProp_ValueNotProvidedByDevice}) {
        FakeOpenVRSystem sys{};
        sys.nonceErr = err;
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NoncePropertyMissing ||
            res.noncePropertyError != static_cast<int32_t>(err)) return 69;
    }

    // 5. Other OpenVR property errors map to NoncePropertyError.
    {
        FakeOpenVRSystem sys{};
        sys.nonceErr = vr::TrackedProp_WrongDataType;
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NoncePropertyError ||
            res.noncePropertyError != vr::TrackedProp_WrongDataType) return 70;
    }

    // 6. Malformed property payloads (wrong length, missing trailing NUL, embedded NUL, non-hex).
    {
        FakeOpenVRSystem sys{};
        sys.noncePayload = "abcd";
        auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMalformed) return 71;

        sys = {};
        sys.overrideReturnedLen = 64; // Missing NUL count
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMalformed) return 72;

        sys = {};
        sys.skipTrailingNul = true;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMalformed) return 73;

        sys = {};
        sys.noncePayload = std::string(kValidLower, 64);
        sys.noncePayload[10] = '\0';
        sys.overrideReturnedLen = 65;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMalformed) return 74;

        sys = {};
        sys.noncePayload = std::string(kValidLower, 64);
        sys.noncePayload[63] = 'z';
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMalformed) return 75;
    }

    // 7. Nonce mismatch fails closed and does not proceed to PID match.
    {
        FakeOpenVRSystem sys{};
        sys.noncePayload = kAllMax;
        const auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::NonceMismatch) return 76;
        if (sys.int32Calls != 0) return 77;
    }

    // 8. Required server PID checks: missing, error, invalid (<= 0), mismatch.
    {
        FakeOpenVRSystem sys{};
        sys.pidErr = vr::TrackedProp_UnknownProperty;
        auto res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::ServerPidMissing) return 78;

        sys = {};
        sys.pidErr = vr::TrackedProp_WrongDataType;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::ServerPidError) return 79;

        sys = {};
        sys.pidPayload = 0;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::ServerPidInvalid) return 80;

        sys = {};
        sys.pidPayload = -5;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::ServerPidInvalid) return 81;

        sys = {};
        sys.pidPayload = 9999;
        res = ugevr::d3d12::VerifyHmdBrokerSessionNonceWithSystem(sys, kValidLower, 4242);
        if (res.ok() || res.status != ugevr::d3d12::BrokerSessionStatus::ServerPidMismatch ||
            res.observedServerPid != 9999) return 82;
    }

    return 0;
}

struct FakePropertyContainer {
    bool hasNonce = false;
    std::string nonce;
    bool hasPid = false;
    int32_t pid = 0;

    int setStringCalls = 0;
    int setInt32Calls = 0;
    int32_t failSetStringWith = 0;
    int32_t failSetInt32With = 0;
    std::string lastLog;

    int32_t SetString(uint32_t propKey, const char* value) noexcept {
        ++setStringCalls;
        if (failSetStringWith != 0) return failSetStringWith;
        if (propKey == ugevr::test_hmd::kPropBrokerSessionNonceString && value) {
            nonce = value;
            hasNonce = true;
            return 0;
        }
        return vr::TrackedProp_InvalidOperation;
    }

    int32_t SetInt32(uint32_t propKey, int32_t value) noexcept {
        ++setInt32Calls;
        if (failSetInt32With != 0) return failSetInt32With;
        if (propKey == ugevr::test_hmd::kPropBrokerServerPidInt32) {
            pid = value;
            hasPid = true;
            return 0;
        }
        return vr::TrackedProp_InvalidOperation;
    }

    void Erase(uint32_t propKey) noexcept {
        if (propKey == ugevr::test_hmd::kPropBrokerSessionNonceString) {
            hasNonce = false;
            nonce.clear();
        } else if (propKey == ugevr::test_hmd::kPropBrokerServerPidInt32) {
            hasPid = false;
            pid = 0;
        }
    }
};

int TestBrokerIdentityPublisher() {
    auto validSetting = [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
        const std::size_t n = std::strlen(kValidUpper);
        if (len > n) std::memcpy(buf, kValidUpper, n + 1);
        *err = 0;
    };

    auto runPublish = [](FakePropertyContainer& container, uint32_t pid, auto settingReader) {
        return ugevr::test_hmd::PublishBrokerSessionIdentityWithCallbacks(
            pid,
            settingReader,
            [&container](uint32_t propKey, const char* value) noexcept { return container.SetString(propKey, value); },
            [&container](uint32_t propKey, int32_t value) noexcept { return container.SetInt32(propKey, value); },
            [&container](uint32_t propKey) noexcept { container.Erase(propKey); },
            [&container](const char* msg) noexcept { container.lastLog = msg ? msg : ""; });
    };

    // 1. Happy path publishes canonical lowercase nonce and PID together, never logging the nonce value.
    {
        FakePropertyContainer c{};
        const auto outcome = runPublish(c, 4242u, validSetting);
        if (outcome != ugevr::test_hmd::BrokerIdentityPublishOutcome::Published) return 90;
        if (!c.hasPid || c.pid != 4242 || !c.hasNonce || c.nonce != kValidLower) return 91;
        if (c.lastLog.find(kValidLower) != std::string::npos || c.lastLog.find(kValidUpper) != std::string::npos) return 92;
    }

    // 2. Regression: SetInt32Property failure against a container with prior PID and prior nonce
    //    must clear BOTH stale PID and stale nonce and must NOT publish the new nonce.
    {
        FakePropertyContainer c{};
        c.hasPid = true;
        c.pid = 1111;
        c.hasNonce = true;
        c.nonce = kAllZero;
        c.failSetInt32With = vr::TrackedProp_PermissionDenied;
        const auto outcome = runPublish(c, 4242u, validSetting);
        if (outcome != ugevr::test_hmd::BrokerIdentityPublishOutcome::PidPublishFailed) return 93;
        if (c.hasPid || c.pid != 0 || c.hasNonce || !c.nonce.empty()) return 94;
        if (c.setStringCalls != 0) return 95;
    }

    // 3. SetStringProperty failure after SetInt32Property succeeds must roll back and clear BOTH.
    {
        FakePropertyContainer c{};
        c.hasPid = true;
        c.pid = 1111;
        c.hasNonce = true;
        c.nonce = kAllZero;
        c.failSetStringWith = vr::TrackedProp_PermissionDenied;
        const auto outcome = runPublish(c, 4242u, validSetting);
        if (outcome != ugevr::test_hmd::BrokerIdentityPublishOutcome::NoncePublishFailed) return 96;
        if (c.hasPid || c.pid != 0 || c.hasNonce || !c.nonce.empty()) return 97;
        if (c.setInt32Calls != 1 || c.setStringCalls != 1) return 98;
    }

    // 4. Missing or malformed nonce against a container with prior values clears BOTH properties.
    {
        FakePropertyContainer c{};
        c.hasPid = true;
        c.pid = 1111;
        c.hasNonce = true;
        c.nonce = kAllZero;
        const auto outcome = runPublish(c, 4242u,
            [](const char*, const char*, char* buf, uint32_t len, int32_t* err) noexcept {
                if (buf && len) buf[0] = '\0';
                *err = 5;
            });
        if (outcome != ugevr::test_hmd::BrokerIdentityPublishOutcome::NonceMissing) return 99;
        if (c.hasPid || c.hasNonce || c.setInt32Calls != 0 || c.setStringCalls != 0) return 100;
    }

    // 5. Invalid PID (0 or > INT32_MAX) against a container with prior values clears BOTH properties.
    for (uint32_t badPid : {0u, 0x80000000u}) {
        FakePropertyContainer c{};
        c.hasPid = true;
        c.pid = 1111;
        c.hasNonce = true;
        c.nonce = kAllZero;
        const auto outcome = runPublish(c, badPid, validSetting);
        if (outcome != ugevr::test_hmd::BrokerIdentityPublishOutcome::InvalidPid) return 101;
        if (c.hasPid || c.hasNonce || c.setInt32Calls != 0 || c.setStringCalls != 0) return 102;
    }

    return 0;
}

} // namespace

int main() {
    if (const int rc = TestNonceParsing()) {
        std::fprintf(stderr, "TestNonceParsing failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestConstantTimeCompare()) {
        std::fprintf(stderr, "TestConstantTimeCompare failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestSettingsReader()) {
        std::fprintf(stderr, "TestSettingsReader failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestOpenVRReaderHelper()) {
        std::fprintf(stderr, "TestOpenVRReaderHelper failed: %d\n", rc);
        return rc;
    }
    if (const int rc = TestBrokerIdentityPublisher()) {
        std::fprintf(stderr, "TestBrokerIdentityPublisher failed: %d\n", rc);
        return rc;
    }
    std::printf("broker_session_nonce tests passed\n");
    return 0;
}
