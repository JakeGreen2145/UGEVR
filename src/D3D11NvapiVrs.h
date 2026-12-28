#pragma once
#include "FoveatedShadingRateImage.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <cstddef>
#include <cstdint>

namespace ugevr::vrs::nv {
using Microsoft::WRL::ComPtr;

// x64 wire layouts from NVIDIA/nvapi nvapi.h. Only IUnknown methods are
// needed on ID3D11NvShadingRateResourceView (derived from ID3D11View).
struct GraphicsCapsV2 {
    uint32_t flags;
    uint16_t smMajor, smMinor, cudaMajor, cudaMinor;
    uint32_t reserved[13];
};
struct ViewDescV1 {
    uint32_t version;
    DXGI_FORMAT format;
    uint32_t dimension, mipSlice, firstArraySlice, arraySize;
};
enum class PixelRate : int32_t { Full = 5, HalfEachAxis = 8, QuarterEachAxis = 11 };
struct ViewportV1 {
    bool enabled;
    PixelRate table[16];
};
struct ViewportsV1 {
    uint32_t version, count;
    ViewportV1* viewports;
};
static_assert(sizeof(void*) == 8 && sizeof(GraphicsCapsV2) == 64);
static_assert(sizeof(ViewDescV1) == 24 && offsetof(ViewDescV1, mipSlice) == 12);
static_assert(sizeof(ViewportV1) == 68 && offsetof(ViewportV1, table) == 4);
static_assert(sizeof(ViewportsV1) == 16 && offsetof(ViewportsV1, viewports) == 8);

// Minimal self-contained Vulkan & DXVK interop declarations (zero Vulkan SDK header dependency).
// Layouts match Khronos Vulkan 1.x x64 ABI and DXVK src/dxgi/dxgi_interfaces.h.
struct VkInstance_T;
struct VkPhysicalDevice_T;
struct VkDevice_T;
struct VkQueue_T;
struct VkCommandBuffer_T;
struct VkImageCreateInfo;

using VkInstance = VkInstance_T*;
using VkPhysicalDevice = VkPhysicalDevice_T*;
using VkDevice = VkDevice_T*;
using VkQueue = VkQueue_T*;
using VkCommandBuffer = VkCommandBuffer_T*;
using VkImage = uint64_t;
using VkBool32 = uint32_t;
using VkImageLayout = int32_t;

constexpr uint32_t kVkStructureTypePhysicalDeviceFeatures2 = 1000059000u;
constexpr uint32_t kVkStructureTypePhysicalDeviceProperties2 = 1000059001u;
constexpr uint32_t kVkStructureTypePhysicalDeviceFragmentShadingRateFeaturesKHR = 1000226003u;
constexpr uint32_t kVkStructureTypePhysicalDeviceFragmentShadingRatePropertiesKHR = 1000226002u;

enum VkFragmentShadingRateCombinerOpKHR : int32_t {
    VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR = 0,
    VK_FRAGMENT_SHADING_RATE_COMBINER_OP_REPLACE_KHR = 1,
    VK_FRAGMENT_SHADING_RATE_COMBINER_OP_MIN_KHR = 2,
    VK_FRAGMENT_SHADING_RATE_COMBINER_OP_MAX_KHR = 3,
    VK_FRAGMENT_SHADING_RATE_COMBINER_OP_MUL_KHR = 4,
};

struct VkExtent2D {
    uint32_t width;
    uint32_t height;
};

struct VkImageSubresourceRange {
    uint32_t aspectMask;
    uint32_t baseMipLevel;
    uint32_t levelCount;
    uint32_t baseArrayLayer;
    uint32_t layerCount;
};

struct VkPhysicalDeviceFeatures2 {
    uint32_t sType;
    void* pNext;
    VkBool32 features[55];
};

struct alignas(8) VkPhysicalDevicePropertiesStorage {
    uint32_t apiVersion;
    uint32_t driverVersion;
    uint32_t vendorID;
    uint32_t deviceID;
    uint32_t deviceType;
    char deviceName[256];
    uint8_t pipelineCacheUUID[16];
    uint32_t reservedPadding;
    uint8_t limitsAndSparse[528];
};

struct VkPhysicalDeviceProperties2 {
    uint32_t sType;
    void* pNext;
    VkPhysicalDevicePropertiesStorage properties;
};

struct VkPhysicalDeviceFragmentShadingRateFeaturesKHR {
    uint32_t sType;
    void* pNext;
    VkBool32 pipelineFragmentShadingRate;
    VkBool32 primitiveFragmentShadingRate;
    VkBool32 attachmentFragmentShadingRate;
};

struct VkPhysicalDeviceFragmentShadingRatePropertiesKHR {
    uint32_t sType;
    void* pNext;
    VkExtent2D minFragmentShadingRateAttachmentTexelSize;
    VkExtent2D maxFragmentShadingRateAttachmentTexelSize;
    uint32_t maxFragmentShadingRateAttachmentTexelSizeAspectRatio;
    VkBool32 primitiveFragmentShadingRateWithMultipleViewports;
    VkBool32 layeredShadingRateAttachments;
    VkBool32 fragmentShadingRateNonTrivialCombinerOps;
    VkExtent2D maxFragmentSize;
    uint32_t maxFragmentSizeAspectRatio;
    uint32_t maxFragmentShadingRateCoverageSamples;
    uint32_t maxFragmentShadingRateRasterizationSamples;
    VkBool32 fragmentShadingRateWithShaderDepthStencilWrites;
    VkBool32 fragmentShadingRateWithSampleMask;
    VkBool32 fragmentShadingRateWithShaderSampleMask;
    VkBool32 fragmentShadingRateWithConservativeRasterization;
    VkBool32 fragmentShadingRateWithFragmentShaderInterlock;
    VkBool32 fragmentShadingRateWithCustomSampleLocations;
    VkBool32 fragmentShadingRateStrictMultiplyCombiner;
};

static_assert(sizeof(VkInstance) == 8 && sizeof(VkPhysicalDevice) == 8 && sizeof(VkDevice) == 8);
static_assert(sizeof(VkCommandBuffer) == 8 && sizeof(VkImage) == 8);
static_assert(sizeof(VkExtent2D) == 8 && sizeof(VkImageSubresourceRange) == 20);
static_assert(sizeof(VkPhysicalDeviceFeatures2) == 240 && offsetof(VkPhysicalDeviceFeatures2, pNext) == 8);
static_assert(sizeof(VkPhysicalDevicePropertiesStorage) == 824);
static_assert(sizeof(VkPhysicalDeviceProperties2) == 840 && offsetof(VkPhysicalDeviceProperties2, pNext) == 8);
static_assert(sizeof(VkPhysicalDeviceFragmentShadingRateFeaturesKHR) == 32 &&
    offsetof(VkPhysicalDeviceFragmentShadingRateFeaturesKHR, attachmentFragmentShadingRate) == 24);
static_assert(sizeof(VkPhysicalDeviceFragmentShadingRatePropertiesKHR) == 96 &&
    offsetof(VkPhysicalDeviceFragmentShadingRatePropertiesKHR, minFragmentShadingRateAttachmentTexelSize) == 16 &&
    offsetof(VkPhysicalDeviceFragmentShadingRatePropertiesKHR, maxFragmentShadingRateAttachmentTexelSize) == 24);

using PFN_vkVoidFunction = void (WINAPI *)();
using PFN_vkGetInstanceProcAddr = PFN_vkVoidFunction (WINAPI *)(VkInstance, const char*);
using PFN_vkGetDeviceProcAddr = PFN_vkVoidFunction (WINAPI *)(VkDevice, const char*);
using PFN_vkGetPhysicalDeviceFeatures2 = void (WINAPI *)(VkPhysicalDevice, VkPhysicalDeviceFeatures2*);
using PFN_vkGetPhysicalDeviceProperties2 = void (WINAPI *)(VkPhysicalDevice, VkPhysicalDeviceProperties2*);
using PFN_vkCmdSetFragmentShadingRateKHR = void (WINAPI *)(
    VkCommandBuffer, const VkExtent2D*, const VkFragmentShadingRateCombinerOpKHR[2]);

// Official DXVK COM interface GUIDs (dxgi_interfaces.h).
constexpr GUID kIidDxgiVkInteropSurface{
    0x5546cf8cu, 0x77e7u, 0x4341u, {0xb0u, 0x5du, 0x8du, 0x4du, 0x50u, 0x00u, 0xe7u, 0x7du}};
constexpr GUID kIidDxgiVkInteropDevice{
    0xe2ef5fa5u, 0xdc21u, 0x4af7u, {0x90u, 0xc4u, 0xf6u, 0x7eu, 0xf6u, 0xa0u, 0x93u, 0x23u}};
constexpr GUID kIidDxgiVkInteropDevice1{
    0xe2ef5fa5u, 0xdc21u, 0x4af7u, {0x90u, 0xc4u, 0xf6u, 0x7eu, 0xf6u, 0xa0u, 0x93u, 0x24u}};

struct IDXGIVkInteropDevice;

struct IDXGIVkInteropSurface : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE GetDevice(IDXGIVkInteropDevice** ppDevice) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetVulkanImageInfo(
        VkImage* pHandle,
        VkImageLayout* pLayout,
        VkImageCreateInfo* pInfo) = 0;
};

struct IDXGIVkInteropDevice : public IUnknown {
    virtual void STDMETHODCALLTYPE GetVulkanHandles(
        VkInstance* pInstance,
        VkPhysicalDevice* pPhysDev,
        VkDevice* pDevice) = 0;
    virtual void STDMETHODCALLTYPE GetSubmissionQueue(
        VkQueue* pQueue,
        uint32_t* pQueueFamilyIndex) = 0;
    virtual void STDMETHODCALLTYPE TransitionSurfaceLayout(
        IDXGIVkInteropSurface* pSurface,
        const VkImageSubresourceRange* pSubresources,
        VkImageLayout OldLayout,
        VkImageLayout NewLayout) = 0;
    virtual void STDMETHODCALLTYPE FlushRenderingCommands() = 0;
    virtual void STDMETHODCALLTYPE LockSubmissionQueue() = 0;
    virtual void STDMETHODCALLTYPE ReleaseSubmissionQueue() = 0;
};

struct IDXGIVkInteropDevice1 : public IDXGIVkInteropDevice {
    virtual void STDMETHODCALLTYPE GetSubmissionQueue1(
        VkQueue* pQueue,
        uint32_t* pQueueFamilyIndex,
        uint32_t* pQueueIndex) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetDXGIAdapter(
        REFIID riid,
        void** ppvObject) = 0;
    virtual void STDMETHODCALLTYPE WaitForFence(
        uint64_t FenceValue,
        uint64_t Event) = 0;
    virtual void STDMETHODCALLTYPE SignalFence(
        uint64_t FenceValue,
        uint64_t Event) = 0;
};

struct Dispatch {
    int (__cdecl *initialize)();
    int (__cdecl *unload)();
    int (__cdecl *getCaps)(IUnknown*, uint32_t, GraphicsCapsV2*);
    int (__cdecl *createView)(ID3D11Device*, ID3D11Resource*, ViewDescV1*, ID3D11View**);
    int (__cdecl *setView)(IUnknown*, ID3D11View*);
    int (__cdecl *setRates)(IUnknown*, ViewportsV1*);
};

// Optional hook for DXVK Vulkan loader/command-buffer injection.
// In production, DxvkProbeConfig is null: vulkan-1.dll is queried only via
// GetModuleHandleW (never force-loaded) and absent a synchronous immediate-context
// VkCommandBuffer injection hook, initialization fails closed honestly.
struct DxvkProbeConfig {
    HMODULE (WINAPI *getVulkanModule)(LPCWSTR);
    PFN_vkGetInstanceProcAddr getInstanceProcAddr;
    PFN_vkGetDeviceProcAddr getDeviceProcAddr;
    VkCommandBuffer (__cdecl *acquireCommandBuffer)(ID3D11DeviceContext*, void* userData);
    bool (__cdecl *submitShadingRatePlan)(ID3D11DeviceContext*, uint32_t eye,
        const ShadingRateImagePlan* plan, void* userData);
    void* userData;
};

enum class Status : int32_t {
    Ok, Unavailable, NonNvidia, MissingDll, MissingFunction, InitializationFailed,
    Unsupported, InvalidInput, TextureFailed, ViewFailed, BindFailed, RestoreFailed,
    DeviceLost, Busy
};

enum class VrsBackend : uint32_t {
    None = 0,
    NvapiD3D11 = 1,
    DxvkVulkanFsr = 2,
};

enum class VrsStatusReason : uint32_t {
    None = 0,
    NvapiActive = 1,
    DxvkFsrActive = 2,
    DxvkFsrCapableNoCmdBufHook = 3,
    DxvkFsrUnsupported = 4,
    DxvkVulkanUnavailable = 5,
    D3D11VendorNoVrsApi = 6,
    NvapiUnavailable = 7,
    NvapiGpuNoVrsSupport = 8,
    WarpAdapter = 9,
    DeviceLost = 10,
    InvalidInput = 11,
    Busy = 12,
    RuntimeFault = 13,
};

constexpr uint32_t kVendorNvidia = 0x10DEu;
constexpr uint32_t kVendorAmd = 0x1002u;
constexpr uint32_t kVendorAmdAlt = 0x1022u;
constexpr uint32_t kVendorIntel = 0x8086u;
constexpr uint32_t kVendorQualcommPci = 0x5143u;
constexpr uint32_t kVendorQualcommAcpi = 0x4D4F4351u;
constexpr uint32_t kVendorMicrosoftWarp = 0x1414u;

constexpr uint32_t kBackendFlagDxvkInteropDetected = 1u << 0;
constexpr uint32_t kBackendFlagVkFsrPipelineSupported = 1u << 1;
constexpr uint32_t kBackendFlagVkFsrAttachmentSupported = 1u << 2;
constexpr uint32_t kBackendFlagVkCmdSetFsrResolved = 1u << 3;
constexpr uint32_t kBackendFlagRecommendsD3D12VrsOrCas = 1u << 4;
constexpr uint32_t kBackendFlagDxvkCmdBufHookAttached = 1u << 5;

struct BackendStatus {
    VrsBackend backend{VrsBackend::None};
    VrsBackend probedBackend{VrsBackend::None};
    VrsStatusReason reason{VrsStatusReason::None};
    Status status{Status::Unavailable};
    uint32_t vendorId{};
    uint32_t deviceId{};
    uint32_t tileWidth{};
    uint32_t tileHeight{};
    uint32_t minTileWidth{};
    uint32_t minTileHeight{};
    uint32_t maxTileWidth{};
    uint32_t maxTileHeight{};
    uint32_t flags{};
};

const char* VrsBackendName(VrsBackend backend) noexcept;
const char* VrsStatusReasonName(VrsStatusReason reason) noexcept;

class D3D11NvapiVrs final {
public:
    D3D11NvapiVrs() = default;
    D3D11NvapiVrs(const D3D11NvapiVrs&) = delete;
    ~D3D11NvapiVrs() { Shutdown(); }
    Status Initialize(ID3D11Device*, const Dispatch* injected = nullptr,
        HMODULE (WINAPI *load)(LPCWSTR) = nullptr,
        const DxvkProbeConfig* dxvkConfig = nullptr) noexcept;
    Status Begin(uint32_t eye, uint32_t width, uint32_t height, FoveationPreset,
        const XrFovf&, const GazeSample&) noexcept;
    Status End() noexcept;
    bool IsDirty() const noexcept { return dirty; }
    bool IsDeviceRemoved() const noexcept;
    VrsBackend ActiveBackend() const noexcept { return backendStatus.backend; }
    const BackendStatus& GetBackendStatus() const noexcept { return backendStatus; }
    bool TryShutdown() noexcept;
    void Shutdown() noexcept;
private:
    Status InitializeNvapi(ID3D11Device* d, const Dispatch* injected,
        HMODULE (WINAPI *load)(LPCWSTR)) noexcept;
    Status ProbeAndInitializeDxvk(ID3D11Device* d, const DxvkProbeConfig* dxvkConfig) noexcept;
    Status BeginNvapi(uint32_t index, uint32_t width, uint32_t height,
        FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept;
    Status BeginDxvk(uint32_t index, uint32_t width, uint32_t height,
        FoveationPreset preset, const XrFovf& fov, const GazeSample& gaze) noexcept;
    Status EndNvapi() noexcept;
    Status EndDxvk() noexcept;
    void ResetBackendResources() noexcept;

    struct Eye {
        uint32_t width{}, height{};
        FoveationPreset preset{};
        EyeFoveationCenter center{};
        ComPtr<ID3D11Texture2D> texture;
        ComPtr<ID3D11View> view;
    } eyes[2];
    ShadingRateImagePlan plan;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIVkInteropDevice> dxvkInterop;
    HMODULE module{};
    Dispatch api{};
    PFN_vkCmdSetFragmentShadingRateKHR vkCmdSetFsr{};
    DxvkProbeConfig dxvkHooks{};
    BackendStatus backendStatus{};
    bool initialized{}, nvapiInitialized{}, dirty{};
};
}
