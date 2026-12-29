#pragma once

#include <cstdint>
#include <cstddef>

namespace {

#ifndef MOCK_STRING_CAPACITY
#define MOCK_STRING_CAPACITY 64
#endif
struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[MOCK_STRING_CAPACITY];
};

static_assert(offsetof(MockIl2CppString, chars) == 2 * sizeof(void*) + sizeof(int32_t));

inline void InitString(MockIl2CppString& dst, const wchar_t* text, void* klass = nullptr) {
    dst.klass = klass;
    dst.monitor = nullptr;
    int32_t len = 0;
    while (len < MOCK_STRING_CAPACITY - 1 && text[len]) {
        dst.chars[len] = text[len];
        ++len;
    }
    dst.chars[len] = L'\0';
    dst.length = len;
}

} // namespace

MOCK_EXPORT const wchar_t* il2cpp_string_chars(const MockIl2CppString* s) { return s ? s->chars : nullptr; }
MOCK_EXPORT int32_t il2cpp_string_length(const MockIl2CppString* s) { return s ? s->length : 0; }
