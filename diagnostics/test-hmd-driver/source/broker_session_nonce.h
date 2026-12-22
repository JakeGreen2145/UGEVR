#pragma once
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <string_view>

namespace ugevr::test_hmd {

// Isolated SteamVR settings section and key read by driver_unityvrtest.
inline constexpr char kBrokerSettingsSection[] = "driver_unityvrtest";
inline constexpr char kBrokerSessionNonceSettingKey[] = "brokerSessionNonce";

// 256-bit per-run broker session nonce encoded as 64 ASCII hexadecimal characters.
inline constexpr std::size_t kBrokerSessionNonceHexLength = 64;

// OpenVR vendor-specific tracked-device property keys (Prop_VendorSpecific_Reserved_Start = 10000 .. 10999).
// Published on the simulated HMD (k_unTrackedDeviceIndex_Hmd) by driver_unityvrtest during Activate():
//   - kPropBrokerSessionNonceString (10401): canonical 64 lowercase hex chars ([0-9a-f]{64}), unset if missing/malformed.
//   - kPropBrokerServerPidInt32     (10402): vrserver.exe process ID from GetCurrentProcessId() as positive int32.
inline constexpr uint32_t kPropBrokerSessionNonceString = 10401u;
inline constexpr uint32_t kPropBrokerServerPidInt32 = 10402u;

static_assert(kPropBrokerSessionNonceString >= 10000u && kPropBrokerSessionNonceString <= 10999u,
              "kPropBrokerSessionNonceString must stay within OpenVR Prop_VendorSpecific_Reserved range.");
static_assert(kPropBrokerServerPidInt32 >= 10000u && kPropBrokerServerPidInt32 <= 10999u,
              "kPropBrokerServerPidInt32 must stay within OpenVR Prop_VendorSpecific_Reserved range.");
static_assert(kPropBrokerSessionNonceString != kPropBrokerServerPidInt32,
              "Broker session property keys must be distinct.");

struct BrokerSessionNonce {
    std::array<char, kBrokerSessionNonceHexLength + 1> text{};
    bool valid = false;
};

inline void ScrubBuffer(char* buffer, std::size_t length) noexcept {
    volatile char* p = buffer;
    for (std::size_t i = 0; i < length; ++i) {
        p[i] = 0;
    }
}

inline void ScrubNonce(BrokerSessionNonce& nonce) noexcept {
    ScrubBuffer(nonce.text.data(), nonce.text.size());
    nonce.valid = false;
}

// Strict parser for a 256-bit (64 ASCII hex char) broker session nonce.
// Rejects leading/trailing whitespace, prefixes, embedded NULs, wrong lengths, and non-hex characters.
// Normalizes A-F to lowercase a-f in out.text.
inline bool ParseBrokerSessionNonce(std::string_view raw, BrokerSessionNonce& out) noexcept {
    ScrubNonce(out);
    if (raw.size() != kBrokerSessionNonceHexLength) {
        return false;
    }
    for (std::size_t i = 0; i < kBrokerSessionNonceHexLength; ++i) {
        const unsigned char ch = static_cast<unsigned char>(raw[i]);
        if (ch >= '0' && ch <= '9') {
            out.text[i] = static_cast<char>(ch);
        } else if (ch >= 'a' && ch <= 'f') {
            out.text[i] = static_cast<char>(ch);
        } else if (ch >= 'A' && ch <= 'F') {
            out.text[i] = static_cast<char>(ch - 'A' + 'a');
        } else {
            ScrubNonce(out);
            return false;
        }
    }
    out.text[kBrokerSessionNonceHexLength] = '\0';
    out.valid = true;
    return true;
}

// Constant-time comparison of two validated canonical nonces.
// Fail-closed: returns false if either nonce is not valid.
inline bool ConstantTimeEqualsBrokerSessionNonce(const BrokerSessionNonce& expected,
                                                 const BrokerSessionNonce& actual) noexcept {
    if (!expected.valid || !actual.valid) {
        return false;
    }
    volatile uint8_t diff = 0;
    for (std::size_t i = 0; i < kBrokerSessionNonceHexLength; ++i) {
        const uint8_t a = static_cast<uint8_t>(expected.text[i]);
        const uint8_t b = static_cast<uint8_t>(actual.text[i]);
        diff = static_cast<uint8_t>(diff | static_cast<uint8_t>(a ^ b));
    }
    return diff == 0;
}

// Constant-time comparison of two raw hex nonce strings (both must strictly parse as 64 hex chars).
inline bool ConstantTimeEqualsBrokerSessionNonce(std::string_view expectedHex,
                                                 std::string_view actualHex) noexcept {
    BrokerSessionNonce expected{};
    BrokerSessionNonce actual{};
    const bool expectedOk = ParseBrokerSessionNonce(expectedHex, expected);
    const bool actualOk = ParseBrokerSessionNonce(actualHex, actual);
    const bool matched = expectedOk && actualOk && ConstantTimeEqualsBrokerSessionNonce(expected, actual);
    ScrubNonce(expected);
    ScrubNonce(actual);
    return matched;
}

enum class BrokerNonceSettingState : int32_t {
    Valid = 0,
    Missing = 1,
    Malformed = 2,
    SettingsError = 3,
};

// Reads and validates driver_unityvrtest.brokerSessionNonce using a callback matching
// IVRSettings::GetString(section, key, buffer, bufferLen, &error).
// OpenVR EVRSettingsError values: 0 = VRSettingsError_None, 5 = VRSettingsError_UnsetSettingHasNoDefault.
template<class GetStringFn>
inline BrokerNonceSettingState ReadBrokerSessionNonceFromSettings(GetStringFn getString,
                                                                  BrokerSessionNonce& out,
                                                                  int32_t* outSettingsError = nullptr) noexcept {
    ScrubNonce(out);
    // Use a buffer larger than 65 bytes so values > 64 chars are detected as malformed instead of silently truncated.
    std::array<char, 128> buffer{};
    int32_t settingsError = 0;
    getString(kBrokerSettingsSection, kBrokerSessionNonceSettingKey, buffer.data(),
              static_cast<uint32_t>(buffer.size()), &settingsError);
    if (outSettingsError) {
        *outSettingsError = settingsError;
    }

    constexpr int32_t kSettingsErrorNone = 0;
    constexpr int32_t kSettingsErrorUnsetHasNoDefault = 5;

    BrokerNonceSettingState state = BrokerNonceSettingState::Malformed;
    if (settingsError == kSettingsErrorUnsetHasNoDefault) {
        state = BrokerNonceSettingState::Missing;
    } else if (settingsError != kSettingsErrorNone) {
        state = BrokerNonceSettingState::SettingsError;
    } else {
        const void* nul = std::memchr(buffer.data(), '\0', buffer.size());
        if (!nul) {
            state = BrokerNonceSettingState::Malformed;
        } else {
            const std::size_t len = static_cast<const char*>(nul) - buffer.data();
            if (len == 0) {
                state = BrokerNonceSettingState::Missing;
            } else if (len >= buffer.size() - 1) {
                // Buffer filled to capacity; value length is >= 127 chars and cannot be a valid 64-char nonce.
                state = BrokerNonceSettingState::Malformed;
            } else if (ParseBrokerSessionNonce(std::string_view(buffer.data(), len), out)) {
                state = BrokerNonceSettingState::Valid;
            } else {
                state = BrokerNonceSettingState::Malformed;
            }
        }
    }

    ScrubBuffer(buffer.data(), buffer.size());
    return state;
}

enum class BrokerIdentityPublishOutcome : int32_t {
    Published = 0,
    InvalidPid = 1,
    NonceMissing = 2,
    NonceMalformed = 3,
    SettingsError = 4,
    PidPublishFailed = 5,
    NoncePublishFailed = 6,
};

// Publishes (kPropBrokerServerPidInt32, kPropBrokerSessionNonceString) atomically as a pair.
// On any missing/malformed setting or property-write failure, erases BOTH properties so no
// stale PID or stale nonce can remain in the container. Never logs raw nonce bytes.
template<class GetStringSettingFn, class SetStringPropFn, class SetInt32PropFn, class ErasePropFn, class LogFn>
inline BrokerIdentityPublishOutcome PublishBrokerSessionIdentityWithCallbacks(
    uint32_t currentPid,
    GetStringSettingFn getStringSetting,
    SetStringPropFn setStringProp,
    SetInt32PropFn setInt32Prop,
    ErasePropFn eraseProp,
    LogFn logMessage) noexcept {
    constexpr int32_t kPropSuccess = 0;
    constexpr uint32_t kMaxInt32Pid = 0x7FFFFFFFu;

    auto eraseBoth = [&]() noexcept {
        eraseProp(kPropBrokerSessionNonceString);
        eraseProp(kPropBrokerServerPidInt32);
    };

    if (currentPid == 0u || currentPid > kMaxInt32Pid) {
        eraseBoth();
        logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: invalid process ID.");
        return BrokerIdentityPublishOutcome::InvalidPid;
    }

    BrokerSessionNonce nonce{};
    const auto settingState = ReadBrokerSessionNonceFromSettings(getStringSetting, nonce);
    if (settingState != BrokerNonceSettingState::Valid) {
        eraseBoth();
        ScrubNonce(nonce);
        if (settingState == BrokerNonceSettingState::Missing) {
            logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: brokerSessionNonce is missing.");
            return BrokerIdentityPublishOutcome::NonceMissing;
        }
        if (settingState == BrokerNonceSettingState::Malformed) {
            logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: brokerSessionNonce is malformed (expected 64 hex chars).");
            return BrokerIdentityPublishOutcome::NonceMalformed;
        }
        logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: brokerSessionNonce settings read failed.");
        return BrokerIdentityPublishOutcome::SettingsError;
    }

    if (setInt32Prop(kPropBrokerServerPidInt32, static_cast<int32_t>(currentPid)) != kPropSuccess) {
        eraseBoth();
        ScrubNonce(nonce);
        logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: failed to publish brokerServerPid.");
        return BrokerIdentityPublishOutcome::PidPublishFailed;
    }

    if (setStringProp(kPropBrokerSessionNonceString, nonce.text.data()) != kPropSuccess) {
        eraseBoth();
        ScrubNonce(nonce);
        logMessage("DIAGNOSTIC SIMULATED HMD left broker identity properties unset: failed to publish brokerSessionNonce.");
        return BrokerIdentityPublishOutcome::NoncePublishFailed;
    }

    ScrubNonce(nonce);
    logMessage("DIAGNOSTIC SIMULATED HMD published brokerSessionNonce and brokerServerPid properties.");
    return BrokerIdentityPublishOutcome::Published;
}

enum class BrokerSessionStatus : int32_t {
    Matched = 0,
    InvalidExpectedNonce = 1,
    NoncePropertyMissing = 2,
    NoncePropertyError = 3,
    NonceMalformed = 4,
    NonceMismatch = 5,
    ServerPidMissing = 6,
    ServerPidError = 7,
    ServerPidInvalid = 8,
    ServerPidMismatch = 9,
};

struct BrokerSessionVerification {
    BrokerSessionStatus status = BrokerSessionStatus::NoncePropertyError;
    int32_t noncePropertyError = 0;
    int32_t pidPropertyError = 0;
    uint32_t observedServerPid = 0;

    bool ok() const noexcept { return status == BrokerSessionStatus::Matched; }
};

// Verifies the HMD's published broker session nonce (and optionally vrserver.exe PID)
// using property-reader callbacks matching IVRSystem::GetStringTrackedDeviceProperty
// and IVRSystem::GetInt32TrackedDeviceProperty.
// OpenVR ETrackedPropertyError values:
//   0 = TrackedProp_Success, 4 = TrackedProp_UnknownProperty, 7 = TrackedProp_ValueNotProvidedByDevice.
template<class GetStringPropFn, class GetInt32PropFn>
inline BrokerSessionVerification VerifyHmdBrokerSessionWithReaders(std::string_view expectedNonceHex,
                                                                   uint32_t expectedServerPid,
                                                                   GetStringPropFn getStringProp,
                                                                   GetInt32PropFn getInt32Prop) noexcept {
    constexpr uint32_t kHmdDeviceIndex = 0u;
    constexpr int32_t kPropSuccess = 0;
    constexpr int32_t kPropUnknown = 4;
    constexpr int32_t kPropNotProvided = 7;

    BrokerSessionVerification result{};
    BrokerSessionNonce expected{};
    if (!ParseBrokerSessionNonce(expectedNonceHex, expected)) {
        result.status = BrokerSessionStatus::InvalidExpectedNonce;
        return result;
    }

    std::array<char, 128> rawBuffer{};
    int32_t nonceErr = kPropSuccess;
    const uint32_t written = getStringProp(kHmdDeviceIndex, kPropBrokerSessionNonceString,
                                           rawBuffer.data(), static_cast<uint32_t>(rawBuffer.size()),
                                           &nonceErr);
    result.noncePropertyError = nonceErr;

    if (nonceErr != kPropSuccess) {
        result.status = (nonceErr == kPropUnknown || nonceErr == kPropNotProvided)
            ? BrokerSessionStatus::NoncePropertyMissing
            : BrokerSessionStatus::NoncePropertyError;
        ScrubBuffer(rawBuffer.data(), rawBuffer.size());
        ScrubNonce(expected);
        return result;
    }

    // OpenVR GetStringTrackedDeviceProperty returns byte count including trailing NUL (65 for 64 hex chars).
    BrokerSessionNonce observed{};
    const bool validLength = written == kBrokerSessionNonceHexLength + 1 &&
                             rawBuffer[kBrokerSessionNonceHexLength] == '\0' &&
                             std::memchr(rawBuffer.data(), '\0', kBrokerSessionNonceHexLength) == nullptr;
    if (!validLength ||
        !ParseBrokerSessionNonce(std::string_view(rawBuffer.data(), kBrokerSessionNonceHexLength), observed)) {
        result.status = BrokerSessionStatus::NonceMalformed;
        ScrubBuffer(rawBuffer.data(), rawBuffer.size());
        ScrubNonce(observed);
        ScrubNonce(expected);
        return result;
    }

    const bool nonceMatched = ConstantTimeEqualsBrokerSessionNonce(expected, observed);
    ScrubBuffer(rawBuffer.data(), rawBuffer.size());
    ScrubNonce(observed);
    ScrubNonce(expected);

    if (!nonceMatched) {
        result.status = BrokerSessionStatus::NonceMismatch;
        return result;
    }

    int32_t pidErr = kPropSuccess;
    const int32_t rawPid = getInt32Prop(kHmdDeviceIndex, kPropBrokerServerPidInt32, &pidErr);
    result.pidPropertyError = pidErr;
    if (pidErr == kPropSuccess && rawPid > 0) {
        result.observedServerPid = static_cast<uint32_t>(rawPid);
    }

    if (expectedServerPid != 0) {
        if (pidErr != kPropSuccess) {
            result.status = (pidErr == kPropUnknown || pidErr == kPropNotProvided)
                ? BrokerSessionStatus::ServerPidMissing
                : BrokerSessionStatus::ServerPidError;
            return result;
        }
        if (rawPid <= 0) {
            result.status = BrokerSessionStatus::ServerPidInvalid;
            return result;
        }
        if (result.observedServerPid != expectedServerPid) {
            result.status = BrokerSessionStatus::ServerPidMismatch;
            return result;
        }
    }

    result.status = BrokerSessionStatus::Matched;
    return result;
}

} // namespace ugevr::test_hmd
