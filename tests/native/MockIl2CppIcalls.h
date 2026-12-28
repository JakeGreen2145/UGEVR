#pragma once

#include <cstring>

// Match only the fixture's ABI. Struct methods with fixed suffixes stay explicit.
inline auto MockIcallMatcher(const char* name) {
    return [name](const char* base) {
#ifdef MOCK_UNITY_6000
        const auto length = std::strlen(base);
        return std::strncmp(name, base, length) == 0 && std::strcmp(name + length, "_Injected") == 0;
#else
        return std::strcmp(name, base) == 0;
#endif
    };
}
