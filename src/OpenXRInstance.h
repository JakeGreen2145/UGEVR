#pragma once
#include <windows.h>
#include "../vendor/openxr/openxr.h"
#include <optional>
#include <new>
#include <vector>
#include <algorithm>
#include <cstring>
#include <cwchar>
#include <type_traits>

namespace ugevr::openxr {
struct StereoExtent {
    uint32_t width = 0, height = 0;
    uint32_t recommendedWidth = 0, recommendedHeight = 0;
};

struct InstanceStatus : StereoExtent {
    const char* failedCall = nullptr;
    std::optional<XrResult> failure, destroyInstance;
    DWORD loaderError = ERROR_SUCCESS;
    XrExtent2Di warpExtent{};
    bool ready = false, stopped = false;
    bool depthEnabled = false, spaceWarpEnabled = false, eyeGazeSupported = false;
};

namespace detail {
// Copy the ABI function pointer representation without calling through a mismatched type.
template<class T, class U>
T Function(U raw) {
    static_assert(sizeof(T) == sizeof(U));
    T result;
    std::memcpy(&result, &raw, sizeof(result));
    return result;
}

template<class T, class Enumerate>
XrResult ReadList(T initial, Enumerate enumerate, std::vector<T>& values, XrResult unsupported) {
    uint32_t count = 0;
    auto result = enumerate(0, &count, nullptr);
    if (result != XR_SUCCESS) return result;
    if (!count) return unsupported;
    if (count > 65536) return XR_ERROR_LIMIT_REACHED;
    values.assign(count, initial);
    const auto capacity = count;
    result = enumerate(capacity, &count, values.data());
    if (result != XR_SUCCESS) return result;
    if (count > capacity) return XR_ERROR_RUNTIME_FAILURE;
    values.resize(count);
    return XR_SUCCESS;
}

template<class T, class Enumerate, class Matches>
XrResult Require(T initial, Enumerate enumerate, Matches matches, XrResult unsupported) {
    std::vector<T> values;
    const auto result = ReadList(initial, enumerate, values, unsupported);
    if (result != XR_SUCCESS) return result;
    return std::any_of(values.begin(), values.end(), matches) ? XR_SUCCESS : unsupported;
}

// Each graphics backend supplies its typed dispatch and extension contract.
template<class Graphics>
struct InstanceCore {
    InstanceStatus status{};
    HMODULE loader{};
    XrInstance instance{};
    XrSystemId system{};
    PFN_xrDestroyInstance destroy{};
    PFN_xrGetInstanceProcAddr resolve{};
    uint32_t scaleMilli = 1000;
    PFN_xrEnumerateViewConfigurationViews views{};
    typename Graphics::Dispatch api{};
    bool requestDepth = false;
    bool requestSpaceWarp = false;
    bool requestVisibilityMask = false;
    bool requestEyeGaze = false;
    PFN_xrGetVisibilityMaskKHR getVisibilityMask{};

    InstanceCore() = default;
    InstanceCore(const InstanceCore&) = delete;
    InstanceCore& operator=(const InstanceCore&) = delete;

    void Stop() noexcept {
        if (status.stopped) return;
        status.stopped = true;
        status.ready = false;
        if (instance) status.destroyInstance = destroy(instance);
        instance = XR_NULL_HANDLE;
        resolve = nullptr;
        // Preserve the module if the runtime might still own a live instance.
        if (loader && status.destroyInstance.value_or(XR_SUCCESS) == XR_SUCCESS) FreeLibrary(loader);
        loader = nullptr;
    }

    bool Fail(const char* call, XrResult result) noexcept {
        status.failedCall = call;
        status.failure = result;
        Stop();
        return false;
    }

    bool Load(const wchar_t* path) {
        if (status.ready || status.stopped) return false;
        if (!path || !((path[0] >= L'A' && path[0] <= L'Z') || (path[0] >= L'a' && path[0] <= L'z')) ||
            path[1] != L':' || path[2] != L'\\' || !std::wcsrchr(path, L'\\') ||
            _wcsicmp(std::wcsrchr(path, L'\\') + 1, L"openxr_loader.dll") != 0) {
            status.loaderError = ERROR_INVALID_NAME;
            return Fail("loader path", XR_ERROR_INITIALIZATION_FAILED);
        }
        loader = LoadLibraryExW(path, nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!loader) {
            status.loaderError = GetLastError();
            return Fail("LoadLibraryExW", XR_ERROR_INITIALIZATION_FAILED);
        }
        auto get = GetProcAddress(loader, "xrGetInstanceProcAddr");
        auto release = GetProcAddress(loader, "xrDestroyInstance");
        if (!get || !release) {
            status.loaderError = ERROR_PROC_NOT_FOUND;
            return Fail("GetProcAddress", XR_ERROR_INITIALIZATION_FAILED);
        }
        return Open(Function<PFN_xrGetInstanceProcAddr>(get), Function<PFN_xrDestroyInstance>(release));
    }

    bool Open(PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance release) {
        if (status.ready || status.stopped) return false;
        if (!get || !release) return Fail("entry points", XR_ERROR_VALIDATION_FAILURE);
        resolve = get;
        try {
            return Initialize(get, release);
        } catch (const std::bad_alloc&) {
            return Fail("enumeration", XR_ERROR_OUT_OF_MEMORY);
        }
    }

    PFN_xrRequestExitSession ExitRequest() const noexcept {
        PFN_xrVoidFunction raw{};
        if (!resolve || resolve(instance, "xrRequestExitSession", &raw) != XR_SUCCESS) return nullptr;
        return Function<PFN_xrRequestExitSession>(raw);
    }

    // Startup and live resize must agree even when the two eyes have different limits.
    XrResult ReadExtent(StereoExtent& out, const char*& operation) const noexcept {
        operation = "xrEnumerateViewConfigurationViews";
        XrViewConfigurationView eyes[2]{{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
        uint32_t count{};
        auto result = views(instance, system, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 2, &count, eyes);
        if (result != XR_SUCCESS) return result;
        operation = "stereo view count";
        if (count != 2) return XR_ERROR_VIEW_CONFIGURATION_TYPE_UNSUPPORTED;

        operation = "stereo view limits";
        // At unit scale cap the recommendation. Explicit scaling starts at the
        // raw recommendation and must fit both eyes and the device after rounding.
        uint32_t w = scaleMilli == 1000 ? Graphics::limit : UINT32_MAX, h = w;
        uint32_t maxW = Graphics::limit, maxH = Graphics::limit;
        for (const auto& eye : eyes) {
            if (!eye.recommendedImageRectWidth || !eye.recommendedImageRectHeight ||
                eye.recommendedImageRectWidth > eye.maxImageRectWidth ||
                eye.recommendedImageRectHeight > eye.maxImageRectHeight ||
                !eye.recommendedSwapchainSampleCount ||
                eye.recommendedSwapchainSampleCount > eye.maxSwapchainSampleCount)
                return XR_ERROR_RUNTIME_FAILURE;
            w = (std::min)(w, eye.recommendedImageRectWidth);
            h = (std::min)(h, eye.recommendedImageRectHeight);
            maxW = (std::min)(maxW, eye.maxImageRectWidth);
            maxH = (std::min)(maxH, eye.maxImageRectHeight);
        }
        const auto scaledWidth = (uint64_t(w) * scaleMilli + 500) / 1000;
        const auto scaledHeight = (uint64_t(h) * scaleMilli + 500) / 1000;
        if (!scaledWidth || !scaledHeight || scaledWidth > maxW || scaledHeight > maxH) return XR_ERROR_RUNTIME_FAILURE;
        out = {uint32_t(scaledWidth), uint32_t(scaledHeight), w, h};
        return XR_SUCCESS;
    }

    bool QueryExtent(StereoExtent& out) const noexcept {
        const char* operation;
        return status.ready && ReadExtent(out, operation) == XR_SUCCESS;
    }

    bool Initialize(PFN_xrGetInstanceProcAddr get, PFN_xrDestroyInstance release) {
        auto bind = [&](auto& target, const char* name) {
            PFN_xrVoidFunction raw{};
            auto result = get(instance, name, &raw);
            if (result != XR_SUCCESS || !raw)
                return Fail(name, result == XR_SUCCESS ? XR_ERROR_FUNCTION_UNSUPPORTED : result);
            target = Function<std::remove_reference_t<decltype(target)>>(raw);
            return true;
        };
        PFN_xrEnumerateInstanceExtensionProperties extensions{};
        PFN_xrCreateInstance create{};
        if (!bind(extensions, "xrEnumerateInstanceExtensionProperties") ||
            !bind(create, "xrCreateInstance")) return false;
        std::vector<XrExtensionProperties> offered;
        auto result = ReadList(XrExtensionProperties{XR_TYPE_EXTENSION_PROPERTIES},
            [&](uint32_t n, uint32_t* count, XrExtensionProperties* out) {
                return extensions(nullptr, n, count, out);
            }, offered, XR_ERROR_EXTENSION_NOT_PRESENT);
        if (result != XR_SUCCESS) return Fail("xrEnumerateInstanceExtensionProperties", result);

        const char* enabledNames[5]{};
        uint32_t enabledCount = 0;
        auto enable = [&](const char* name) {
            for (const auto& entry : offered) {
                if (std::strncmp(entry.extensionName, name, XR_MAX_EXTENSION_NAME_SIZE) != 0) continue;
                enabledNames[enabledCount++] = name;
                return true;
            }
            return false;
        };
        if (!enable(Graphics::extension))
            return Fail("xrEnumerateInstanceExtensionProperties", XR_ERROR_EXTENSION_NOT_PRESENT);
        status.depthEnabled = requestDepth && enable(XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
        status.spaceWarpEnabled = requestSpaceWarp && enable(XR_FB_SPACE_WARP_EXTENSION_NAME);
        // Optional retries below remove entries from the end in reverse order.
        bool visibilityMask = requestVisibilityMask && enable(XR_KHR_VISIBILITY_MASK_EXTENSION_NAME);
        bool gaze = requestEyeGaze && enable(XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME);

        XrInstanceCreateInfo info{XR_TYPE_INSTANCE_CREATE_INFO};
        info.applicationInfo = {"UGEVR", 1, "", 0, XR_API_VERSION_1_0};
        info.enabledExtensionCount = enabledCount;
        info.enabledExtensionNames = enabledNames;
        XrInstance handle{};
        result = create(&info, &handle);
        if (gaze && XR_FAILED(result)) {
            gaze = false;
            --info.enabledExtensionCount;
            handle = XR_NULL_HANDLE;
            result = create(&info, &handle);
        }
        if (visibilityMask && result == XR_ERROR_EXTENSION_NOT_PRESENT) {
            visibilityMask = false;
            --info.enabledExtensionCount;
            handle = XR_NULL_HANDLE;
            result = create(&info, &handle);
        }
        if (status.spaceWarpEnabled && result == XR_ERROR_EXTENSION_NOT_PRESENT) {
            status.spaceWarpEnabled = false;
            --info.enabledExtensionCount;
            handle = XR_NULL_HANDLE;
            result = create(&info, &handle);
        }
        if (XR_SUCCEEDED(result)) instance = handle;
        destroy = release;
        if (result != XR_SUCCESS || !instance)
            return Fail("xrCreateInstance", result == XR_SUCCESS ? XR_ERROR_RUNTIME_FAILURE : result);

        if (visibilityMask) {
            PFN_xrVoidFunction raw{};
            if (get(instance, "xrGetVisibilityMaskKHR", &raw) == XR_SUCCESS && raw)
                getVisibilityMask = Function<PFN_xrGetVisibilityMaskKHR>(raw);
        }
        PFN_xrGetSystem findSystem{};
        PFN_xrEnumerateViewConfigurations configurations{};
        PFN_xrEnumerateEnvironmentBlendModes blends{};
        if (!bind(destroy, "xrDestroyInstance") || !bind(findSystem, "xrGetSystem") ||
            !bind(configurations, "xrEnumerateViewConfigurations") ||
            !bind(views, "xrEnumerateViewConfigurationViews") ||
            !bind(blends, "xrEnumerateEnvironmentBlendModes")) return false;
        XrSystemGetInfo request{XR_TYPE_SYSTEM_GET_INFO, nullptr, XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY};
        result = findSystem(instance, &request, &system);
        if (result != XR_SUCCESS || !system)
            return Fail("xrGetSystem", result == XR_SUCCESS ? XR_ERROR_SYSTEM_INVALID : result);

        if (gaze) {
            PFN_xrVoidFunction raw{};
            XrSystemEyeGazeInteractionPropertiesEXT eyes{XR_TYPE_SYSTEM_EYE_GAZE_INTERACTION_PROPERTIES_EXT};
            XrSystemProperties properties{XR_TYPE_SYSTEM_PROPERTIES, &eyes};
            status.eyeGazeSupported = get(instance, "xrGetSystemProperties", &raw) == XR_SUCCESS && raw &&
                Function<PFN_xrGetSystemProperties>(raw)(instance, system, &properties) == XR_SUCCESS &&
                eyes.supportsEyeGazeInteraction == XR_TRUE;
        }
        // Optional even when advertised. Never invent a fallback resolution.
        if (status.spaceWarpEnabled) {
            PFN_xrVoidFunction raw{};
            XrSystemSpaceWarpPropertiesFB warp{XR_TYPE_SYSTEM_SPACE_WARP_PROPERTIES_FB};
            XrSystemProperties properties{XR_TYPE_SYSTEM_PROPERTIES, &warp};
            if (get(instance, "xrGetSystemProperties", &raw) == XR_SUCCESS && raw &&
                Function<PFN_xrGetSystemProperties>(raw)(instance, system, &properties) == XR_SUCCESS &&
                warp.recommendedMotionVectorImageRectWidth && warp.recommendedMotionVectorImageRectHeight &&
                warp.recommendedMotionVectorImageRectWidth <= Graphics::limit &&
                warp.recommendedMotionVectorImageRectHeight <= Graphics::limit) {
                status.warpExtent = {static_cast<int32_t>(warp.recommendedMotionVectorImageRectWidth),
                                     static_cast<int32_t>(warp.recommendedMotionVectorImageRectHeight)};
            } else status.spaceWarpEnabled = false;
        }

        constexpr auto stereo = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
        result = Require(XrViewConfigurationType{},
            [&](uint32_t n, uint32_t* count, XrViewConfigurationType* out) {
                return configurations(instance, system, n, count, out);
            }, [stereo](auto type) { return type == stereo; }, XR_ERROR_VIEW_CONFIGURATION_TYPE_UNSUPPORTED);
        if (result != XR_SUCCESS) return Fail("xrEnumerateViewConfigurations", result);

        const char* operation;
        result = ReadExtent(status, operation);
        if (result != XR_SUCCESS) return Fail(operation, result);
        result = Require(XrEnvironmentBlendMode{},
            [&](uint32_t n, uint32_t* total, XrEnvironmentBlendMode* out) {
                return blends(instance, system, stereo, n, total, out);
            }, [](auto mode) { return mode == XR_ENVIRONMENT_BLEND_MODE_OPAQUE; },
            XR_ERROR_ENVIRONMENT_BLEND_MODE_UNSUPPORTED);
        if (result != XR_SUCCESS) return Fail("xrEnumerateEnvironmentBlendModes", result);

        if (!bind(api.formats, "xrEnumerateSwapchainFormats")) return false;
        auto& f = api.frames;
        status.ready = bind(api.requirements, Graphics::requirements) &&
            bind(api.create, "xrCreateSession") && bind(api.createSpace, "xrCreateReferenceSpace") &&
            bind(api.createColor, "xrCreateSwapchain") && bind(api.poll, "xrPollEvent") &&
            bind(api.begin, "xrBeginSession") && bind(api.end, "xrEndSession") &&
            bind(api.destroyColor, "xrDestroySwapchain") && bind(api.destroySpace, "xrDestroySpace") &&
            bind(api.destroy, "xrDestroySession") && bind(f.enumerate, "xrEnumerateSwapchainImages") &&
            bind(f.wait, "xrWaitFrame") && bind(f.begin, "xrBeginFrame") && bind(f.locate, "xrLocateViews") &&
            bind(f.acquire, "xrAcquireSwapchainImage") && bind(f.waitImage, "xrWaitSwapchainImage") &&
            bind(f.release, "xrReleaseSwapchainImage") && bind(f.end, "xrEndFrame");
        return status.ready;
    }
};

}
}
