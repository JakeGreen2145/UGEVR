#pragma once

#include <cstddef>
#include <cstring>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockDomain { int id; };

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
#if defined(MOCK_IL2CPP_UI_MODULE)
MockImage g_uiImage{"UnityEngine.UIModule.dll"};
MockAssembly g_uiAssembly{&g_uiImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly, &g_uiAssembly};
#elif defined(MOCK_IL2CPP_AUDIO_MODULE)
MockImage g_audioImage{"UnityEngine.AudioModule.dll"};
MockAssembly g_audioAssembly{&g_audioImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly, &g_audioAssembly};
#else
const MockAssembly* g_assemblies[] = {&g_coreAssembly};
#endif

} // namespace

MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }

MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = sizeof(g_assemblies) / sizeof(g_assemblies[0]);
    return reinterpret_cast<const void**>(g_assemblies);
}

MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* assembly) {
    return assembly ? static_cast<const MockAssembly*>(assembly)->image : nullptr;
}

MOCK_EXPORT const char* il2cpp_image_get_name(const void* image) {
    return image ? static_cast<const MockImage*>(image)->name : nullptr;
}
