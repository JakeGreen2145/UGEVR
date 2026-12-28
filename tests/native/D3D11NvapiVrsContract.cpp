#include "../../src/D3D11NvapiVrs.h"
#include "../../src/D3D11NvapiVrsAbi.h"
#include <cassert>
#include <d3dcompiler.h>
#include <cstdio>
#include <cstring>
#include <vector>

using namespace ugevr::vrs;
using namespace ugevr::vrs::nv;
namespace {
int loads, unloads, creates, changes, failRestoreCount;
bool supported, bound, enabled, failRates, failView;
std::vector<uint8_t> pixels;
HMODULE WINAPI Missing(LPCWSTR path) {
    assert(wcsstr(path, L"\\nvapi64.dll"));
    return nullptr;
}
int Init() { ++loads; return 0; }
int Unload() { ++unloads; return 0; }
int Caps(IUnknown*, uint32_t version, GraphicsCapsV2* caps) {
    assert(version == 0x20040);
    caps->flags = supported ? 2 : 1;
    return 0;
}
int Create(ID3D11Device* device, ID3D11Resource* resource, ViewDescV1* desc, ID3D11View** out) {
    ++creates;
    assert(desc->version == 0x10018 && desc->format == DXGI_FORMAT_R8_UINT &&
        desc->dimension == 4 && !desc->mipSlice && !desc->firstArraySlice && !desc->arraySize);
    if (failView) return -1;
    ID3D11ShaderResourceView* mock{};
    assert(SUCCEEDED(device->CreateShaderResourceView(resource, nullptr, &mock)));
    *out = mock;
    return 0;
}
void ReadPixels(ID3D11View* view) {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11Resource> resource;
    view->GetDevice(&device);
    view->GetResource(&resource);
    ComPtr<ID3D11Texture2D> texture, readback;
    assert(SUCCEEDED(resource->QueryInterface(IID_PPV_ARGS(&texture))));
    D3D11_TEXTURE2D_DESC d{};
    texture->GetDesc(&d);
    assert(d.Format == DXGI_FORMAT_R8_UINT && d.SampleDesc.Count == 1);
    d.Usage = D3D11_USAGE_STAGING;
    d.BindFlags = 0;
    d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    assert(SUCCEEDED(device->CreateTexture2D(&d, nullptr, &readback)));
    ComPtr<ID3D11DeviceContext> context;
    device->GetImmediateContext(&context);
    context->CopyResource(readback.Get(), resource.Get());
    D3D11_MAPPED_SUBRESOURCE mapped{};
    assert(SUCCEEDED(context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped)));
    pixels.resize(d.Width * d.Height);
    for (UINT y = 0; y < d.Height; ++y)
        memcpy(pixels.data() + y * d.Width, static_cast<uint8_t*>(mapped.pData) + y * mapped.RowPitch, d.Width);
    context->Unmap(readback.Get(), 0);
}
int View(IUnknown*, ID3D11View* view) {
    ++changes;
    bound = view != nullptr;
    if (view) ReadPixels(view);
    return 0;
}
int Rates(IUnknown*, ViewportsV1* rates) {
    ++changes;
    assert(rates->version == 0x10010);
    if (!rates->count) {
        assert(!rates->viewports);
        if (failRestoreCount > 0) { --failRestoreCount; return -1; }
        enabled = false;
        return 0;
    }
    assert(bound && rates->count == 1 && rates->viewports->enabled);
    for (int i = 0; i < 16; ++i)
        assert(int(rates->viewports->table[i]) == (i == 5 ? 8 : i == 10 ? 11 : 5));
    enabled = true;
    return failRates ? -1 : 0;
}

// --- Fake DXGI / DXVK / Vulkan test doubles for multi-vendor & Proton/DXVK contracts ---

struct FakeVkState {
    VkInstance instance{reinterpret_cast<VkInstance>(0x1001)};
    VkPhysicalDevice physDev{reinterpret_cast<VkPhysicalDevice>(0x1002)};
    VkDevice device{reinterpret_cast<VkDevice>(0x1003)};
    VkCommandBuffer cmdBuf{reinterpret_cast<VkCommandBuffer>(0x1004)};
    VkBool32 pipelineFsr{1};
    VkBool32 attachmentFsr{1};
    VkExtent2D minTexel{8, 8};
    VkExtent2D maxTexel{16, 16};
    bool exposeCmdSetFsr{true};
    bool exposeFeatures2{true};
    bool exposeProperties2{true};
    bool failAcquireCmdBuf{false};
    bool failSubmitPlan{false};
    int features2Calls{};
    int properties2Calls{};
    int cmdSetFsrCalls{};
    int planSubmitCalls{};
    uint32_t lastSubmittedTileSize{};
    size_t lastSubmittedTilesCount{};
    VkExtent2D lastFragmentSize{};
    VkFragmentShadingRateCombinerOpKHR lastCombinerOps[2]{};
};

FakeVkState* gFakeVk{};

constexpr uint32_t kExpectedVkFsrFeaturesSType = 1000226003u;
constexpr uint32_t kExpectedVkFsrPropertiesSType = 1000226002u;
static_assert(kVkStructureTypePhysicalDeviceFragmentShadingRateFeaturesKHR == kExpectedVkFsrFeaturesSType,
              "VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FRAGMENT_SHADING_RATE_FEATURES_KHR must match Khronos spec 1000226003");
static_assert(kVkStructureTypePhysicalDeviceFragmentShadingRatePropertiesKHR == kExpectedVkFsrPropertiesSType,
              "VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FRAGMENT_SHADING_RATE_PROPERTIES_KHR must match Khronos spec 1000226002");

void WINAPI FakeVkGetPhysicalDeviceFeatures2(VkPhysicalDevice physDev, VkPhysicalDeviceFeatures2* out) {
    assert(gFakeVk && physDev == gFakeVk->physDev);
    assert(out && out->sType == kVkStructureTypePhysicalDeviceFeatures2);
    ++gFakeVk->features2Calls;
    auto* next = static_cast<VkPhysicalDeviceFragmentShadingRateFeaturesKHR*>(out->pNext);
    if (next && next->sType == kExpectedVkFsrFeaturesSType) {
        next->pipelineFragmentShadingRate = gFakeVk->pipelineFsr;
        next->primitiveFragmentShadingRate = 0;
        next->attachmentFragmentShadingRate = gFakeVk->attachmentFsr;
    }
}

void WINAPI FakeVkGetPhysicalDeviceProperties2(VkPhysicalDevice physDev, VkPhysicalDeviceProperties2* out) {
    assert(gFakeVk && physDev == gFakeVk->physDev);
    assert(out && out->sType == kVkStructureTypePhysicalDeviceProperties2);
    ++gFakeVk->properties2Calls;
    auto* next = static_cast<VkPhysicalDeviceFragmentShadingRatePropertiesKHR*>(out->pNext);
    if (next && next->sType == kExpectedVkFsrPropertiesSType) {
        next->minFragmentShadingRateAttachmentTexelSize = gFakeVk->minTexel;
        next->maxFragmentShadingRateAttachmentTexelSize = gFakeVk->maxTexel;
        next->maxFragmentShadingRateAttachmentTexelSizeAspectRatio = 2;
        next->maxFragmentSize = {4, 4};
    }
}

void WINAPI FakeVkCmdSetFragmentShadingRateKHR(
    VkCommandBuffer cmd, const VkExtent2D* fragmentSize,
    const VkFragmentShadingRateCombinerOpKHR combinerOps[2]) {
    assert(gFakeVk && cmd == gFakeVk->cmdBuf && fragmentSize && combinerOps);
    ++gFakeVk->cmdSetFsrCalls;
    gFakeVk->lastFragmentSize = *fragmentSize;
    gFakeVk->lastCombinerOps[0] = combinerOps[0];
    gFakeVk->lastCombinerOps[1] = combinerOps[1];
}

PFN_vkVoidFunction WINAPI FakeVkGetInstanceProcAddr(VkInstance inst, const char* name) {
    if (!gFakeVk || !inst || inst != gFakeVk->instance || !name) return nullptr;
    if (strcmp(name, "vkGetPhysicalDeviceFeatures2") == 0 && gFakeVk->exposeFeatures2) {
        return reinterpret_cast<PFN_vkVoidFunction>(&FakeVkGetPhysicalDeviceFeatures2);
    }
    if (strcmp(name, "vkGetPhysicalDeviceProperties2") == 0 && gFakeVk->exposeProperties2) {
        return reinterpret_cast<PFN_vkVoidFunction>(&FakeVkGetPhysicalDeviceProperties2);
    }
    return nullptr;
}

PFN_vkVoidFunction WINAPI FakeVkGetDeviceProcAddr(VkDevice dev, const char* name) {
    if (!gFakeVk || !dev || dev != gFakeVk->device || !name) return nullptr;
    if (strcmp(name, "vkCmdSetFragmentShadingRateKHR") == 0 && gFakeVk->exposeCmdSetFsr) {
        return reinterpret_cast<PFN_vkVoidFunction>(&FakeVkCmdSetFragmentShadingRateKHR);
    }
    return nullptr;
}

HMODULE WINAPI FakeMissingVulkanModule(LPCWSTR name) {
    assert(name && wcscmp(name, L"vulkan-1.dll") == 0);
    return nullptr;
}

VkCommandBuffer __cdecl FakeAcquireCommandBuffer(ID3D11DeviceContext* ctx, void* userData) {
    assert(ctx != nullptr);
    auto* state = static_cast<FakeVkState*>(userData);
    assert(state != nullptr);
    return state->failAcquireCmdBuf ? nullptr : state->cmdBuf;
}

bool __cdecl FakeSubmitShadingRatePlan(ID3D11DeviceContext* ctx, uint32_t eye,
    const ShadingRateImagePlan* plan, void* userData) {
    assert(ctx != nullptr && eye <= 1 && plan != nullptr);
    auto* state = static_cast<FakeVkState*>(userData);
    assert(state != nullptr);
    ++state->planSubmitCalls;
    state->lastSubmittedTileSize = plan->tileSize;
    state->lastSubmittedTilesCount = plan->tiles.size();
    return !state->failSubmitPlan;
}

class FakeDxgiAdapter final : public IDXGIAdapter {
    volatile LONG refs{1};
    uint32_t vendorId;
    uint32_t deviceId;
public:
    FakeDxgiAdapter(uint32_t vendor, uint32_t device) noexcept : vendorId(vendor), deviceId(device) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(IDXGIObject) || iid == __uuidof(IDXGIAdapter)) {
            *out = static_cast<IDXGIAdapter*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID, UINT, const void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID, const IUnknown*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID, UINT*, void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetParent(REFIID, void**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE EnumOutputs(UINT, IDXGIOutput**) override { return DXGI_ERROR_NOT_FOUND; }
    HRESULT STDMETHODCALLTYPE GetDesc(DXGI_ADAPTER_DESC* desc) override {
        if (!desc) return E_POINTER;
        *desc = {};
        desc->VendorId = vendorId;
        desc->DeviceId = deviceId;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE CheckInterfaceSupport(REFGUID, LARGE_INTEGER*) override { return E_NOTIMPL; }
};

class FakeDxgiDevice final : public IDXGIDevice {
    volatile LONG refs{1};
    uint32_t vendorId;
    uint32_t deviceId;
public:
    FakeDxgiDevice(uint32_t vendor, uint32_t device) noexcept : vendorId(vendor), deviceId(device) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(IDXGIObject) || iid == __uuidof(IDXGIDevice)) {
            *out = static_cast<IDXGIDevice*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) delete this;
        return left;
    }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID, UINT, const void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID, const IUnknown*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID, UINT*, void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetParent(REFIID, void**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetAdapter(IDXGIAdapter** adapter) override {
        if (!adapter) return E_POINTER;
        *adapter = new FakeDxgiAdapter(vendorId, deviceId);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE CreateSurface(const DXGI_SURFACE_DESC*, UINT, DXGI_USAGE,
        const DXGI_SHARED_RESOURCE*, IDXGISurface**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE QueryResourceResidency(IUnknown* const*, DXGI_RESIDENCY*, UINT) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetGPUThreadPriority(INT) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetGPUThreadPriority(INT*) override { return E_NOTIMPL; }
};

class FakeDxvkInteropDevice final : public IDXGIVkInteropDevice {
    volatile LONG refs{1};
    VkInstance vkInst;
    VkPhysicalDevice vkPhys;
    VkDevice vkDev;
public:
    FakeDxvkInteropDevice(VkInstance i, VkPhysicalDevice p, VkDevice d) noexcept
        : vkInst(i), vkPhys(p), vkDev(d) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == __uuidof(IUnknown) || iid == kIidDxgiVkInteropDevice) {
            *out = static_cast<IDXGIVkInteropDevice*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) delete this;
        return left;
    }
    void STDMETHODCALLTYPE GetVulkanHandles(VkInstance* pInstance, VkPhysicalDevice* pPhysDev, VkDevice* pDevice) override {
        if (pInstance) *pInstance = vkInst;
        if (pPhysDev) *pPhysDev = vkPhys;
        if (pDevice) *pDevice = vkDev;
    }
    void STDMETHODCALLTYPE GetSubmissionQueue(VkQueue* pQueue, uint32_t* pQueueFamilyIndex) override {
        if (pQueue) *pQueue = nullptr;
        if (pQueueFamilyIndex) *pQueueFamilyIndex = 0;
    }
    void STDMETHODCALLTYPE TransitionSurfaceLayout(IDXGIVkInteropSurface*, const VkImageSubresourceRange*,
        VkImageLayout, VkImageLayout) override {}
    void STDMETHODCALLTYPE FlushRenderingCommands() override {}
    void STDMETHODCALLTYPE LockSubmissionQueue() override {}
    void STDMETHODCALLTYPE ReleaseSubmissionQueue() override {}
};

// Thin ID3D11Device wrapper delegating to WARP while simulating arbitrary
// DXGI VendorId/DeviceId and optional DXVK IDXGIVkInteropDevice exposure.
class FakeVendorDxvkDevice final : public ID3D11Device {
    volatile LONG refs{1};
    ComPtr<ID3D11Device> inner;
    uint32_t vendorId;
    uint32_t deviceId;
    bool exposeDxvk;
    VkInstance vkInst;
    VkPhysicalDevice vkPhys;
    VkDevice vkDev;
public:
    FakeVendorDxvkDevice(ID3D11Device* base, uint32_t vendor, uint32_t devId,
        bool dxvk = false, VkInstance i = nullptr, VkPhysicalDevice p = nullptr, VkDevice d = nullptr) noexcept
        : inner(base), vendorId(vendor), deviceId(devId), exposeDxvk(dxvk), vkInst(i), vkPhys(p), vkDev(d) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(ID3D11Device)) {
            *out = static_cast<ID3D11Device*>(this);
            AddRef();
            return S_OK;
        }
        if (iid == __uuidof(IDXGIDevice)) {
            *out = new FakeDxgiDevice(vendorId, deviceId);
            return S_OK;
        }
        if (iid == kIidDxgiVkInteropDevice && exposeDxvk) {
            *out = new FakeDxvkInteropDevice(vkInst, vkPhys, vkDev);
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) delete this;
        return left;
    }

    HRESULT STDMETHODCALLTYPE CreateBuffer(const D3D11_BUFFER_DESC* a, const D3D11_SUBRESOURCE_DATA* b, ID3D11Buffer** c) override { return inner->CreateBuffer(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateTexture1D(const D3D11_TEXTURE1D_DESC* a, const D3D11_SUBRESOURCE_DATA* b, ID3D11Texture1D** c) override { return inner->CreateTexture1D(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateTexture2D(const D3D11_TEXTURE2D_DESC* a, const D3D11_SUBRESOURCE_DATA* b, ID3D11Texture2D** c) override { return inner->CreateTexture2D(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateTexture3D(const D3D11_TEXTURE3D_DESC* a, const D3D11_SUBRESOURCE_DATA* b, ID3D11Texture3D** c) override { return inner->CreateTexture3D(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateShaderResourceView(ID3D11Resource* a, const D3D11_SHADER_RESOURCE_VIEW_DESC* b, ID3D11ShaderResourceView** c) override { return inner->CreateShaderResourceView(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateUnorderedAccessView(ID3D11Resource* a, const D3D11_UNORDERED_ACCESS_VIEW_DESC* b, ID3D11UnorderedAccessView** c) override { return inner->CreateUnorderedAccessView(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateRenderTargetView(ID3D11Resource* a, const D3D11_RENDER_TARGET_VIEW_DESC* b, ID3D11RenderTargetView** c) override { return inner->CreateRenderTargetView(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateDepthStencilView(ID3D11Resource* a, const D3D11_DEPTH_STENCIL_VIEW_DESC* b, ID3D11DepthStencilView** c) override { return inner->CreateDepthStencilView(a, b, c); }
    HRESULT STDMETHODCALLTYPE CreateInputLayout(const D3D11_INPUT_ELEMENT_DESC* a, UINT b, const void* c, SIZE_T d, ID3D11InputLayout** e) override { return inner->CreateInputLayout(a, b, c, d, e); }
    HRESULT STDMETHODCALLTYPE CreateVertexShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11VertexShader** d) override { return inner->CreateVertexShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateGeometryShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11GeometryShader** d) override { return inner->CreateGeometryShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateGeometryShaderWithStreamOutput(const void* a, SIZE_T b, const D3D11_SO_DECLARATION_ENTRY* c, UINT d, const UINT* e, UINT f, UINT g, ID3D11ClassLinkage* h, ID3D11GeometryShader** i) override { return inner->CreateGeometryShaderWithStreamOutput(a, b, c, d, e, f, g, h, i); }
    HRESULT STDMETHODCALLTYPE CreatePixelShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11PixelShader** d) override { return inner->CreatePixelShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateHullShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11HullShader** d) override { return inner->CreateHullShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateDomainShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11DomainShader** d) override { return inner->CreateDomainShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateComputeShader(const void* a, SIZE_T b, ID3D11ClassLinkage* c, ID3D11ComputeShader** d) override { return inner->CreateComputeShader(a, b, c, d); }
    HRESULT STDMETHODCALLTYPE CreateClassLinkage(ID3D11ClassLinkage** a) override { return inner->CreateClassLinkage(a); }
    HRESULT STDMETHODCALLTYPE CreateBlendState(const D3D11_BLEND_DESC* a, ID3D11BlendState** b) override { return inner->CreateBlendState(a, b); }
    HRESULT STDMETHODCALLTYPE CreateDepthStencilState(const D3D11_DEPTH_STENCIL_DESC* a, ID3D11DepthStencilState** b) override { return inner->CreateDepthStencilState(a, b); }
    HRESULT STDMETHODCALLTYPE CreateRasterizerState(const D3D11_RASTERIZER_DESC* a, ID3D11RasterizerState** b) override { return inner->CreateRasterizerState(a, b); }
    HRESULT STDMETHODCALLTYPE CreateSamplerState(const D3D11_SAMPLER_DESC* a, ID3D11SamplerState** b) override { return inner->CreateSamplerState(a, b); }
    HRESULT STDMETHODCALLTYPE CreateQuery(const D3D11_QUERY_DESC* a, ID3D11Query** b) override { return inner->CreateQuery(a, b); }
    HRESULT STDMETHODCALLTYPE CreatePredicate(const D3D11_QUERY_DESC* a, ID3D11Predicate** b) override { return inner->CreatePredicate(a, b); }
    HRESULT STDMETHODCALLTYPE CreateCounter(const D3D11_COUNTER_DESC* a, ID3D11Counter** b) override { return inner->CreateCounter(a, b); }
    HRESULT STDMETHODCALLTYPE CreateDeferredContext(UINT a, ID3D11DeviceContext** b) override { return inner->CreateDeferredContext(a, b); }
    HRESULT STDMETHODCALLTYPE OpenSharedResource(HANDLE a, REFIID b, void** c) override { return inner->OpenSharedResource(a, b, c); }
    HRESULT STDMETHODCALLTYPE CheckFormatSupport(DXGI_FORMAT a, UINT* b) override { return inner->CheckFormatSupport(a, b); }
    HRESULT STDMETHODCALLTYPE CheckMultisampleQualityLevels(DXGI_FORMAT a, UINT b, UINT* c) override { return inner->CheckMultisampleQualityLevels(a, b, c); }
    void STDMETHODCALLTYPE CheckCounterInfo(D3D11_COUNTER_INFO* a) override { inner->CheckCounterInfo(a); }
    HRESULT STDMETHODCALLTYPE CheckCounter(const D3D11_COUNTER_DESC* a, D3D11_COUNTER_TYPE* b, UINT* c, LPSTR d, UINT* e, LPSTR f, UINT* g, LPSTR h, UINT* i) override { return inner->CheckCounter(a, b, c, d, e, f, g, h, i); }
    HRESULT STDMETHODCALLTYPE CheckFeatureSupport(D3D11_FEATURE a, void* b, UINT c) override { return inner->CheckFeatureSupport(a, b, c); }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID a, UINT* b, void* c) override { return inner->GetPrivateData(a, b, c); }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID a, UINT b, const void* c) override { return inner->SetPrivateData(a, b, c); }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID a, const IUnknown* b) override { return inner->SetPrivateDataInterface(a, b); }
    D3D_FEATURE_LEVEL STDMETHODCALLTYPE GetFeatureLevel() override { return inner->GetFeatureLevel(); }
    UINT STDMETHODCALLTYPE GetCreationFlags() override { return inner->GetCreationFlags(); }
    HRESULT STDMETHODCALLTYPE GetDeviceRemovedReason() override { return inner->GetDeviceRemovedReason(); }
    void STDMETHODCALLTYPE GetImmediateContext(ID3D11DeviceContext** a) override { inner->GetImmediateContext(a); }
    HRESULT STDMETHODCALLTYPE SetExceptionMode(UINT a) override { return inner->SetExceptionMode(a); }
    UINT STDMETHODCALLTYPE GetExceptionMode() override { return inner->GetExceptionMode(); }
};

class FakeEyeResource final : public ID3D11Resource {
    volatile LONG refs{1};
    ComPtr<ID3D11Device> ownerDevice;
public:
    explicit FakeEyeResource(ID3D11Device* dev) noexcept : ownerDevice(dev) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(ID3D11DeviceChild) || iid == __uuidof(ID3D11Resource)) {
            *out = static_cast<ID3D11Resource*>(this);
            AddRef();
            return S_OK;
        }
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto left = InterlockedDecrement(&refs);
        if (!left) delete this;
        return left;
    }
    void STDMETHODCALLTYPE GetDevice(ID3D11Device** out) override {
        if (!out) return;
        *out = ownerDevice.Get();
        if (*out) (*out)->AddRef();
    }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID, UINT*, void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID, UINT, const void*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID, const IUnknown*) override { return E_NOTIMPL; }
    void STDMETHODCALLTYPE GetType(D3D11_RESOURCE_DIMENSION* type) override {
        if (type) *type = D3D11_RESOURCE_DIMENSION_TEXTURE2D;
    }
    void STDMETHODCALLTYPE SetEvictionPriority(UINT) override {}
    UINT STDMETHODCALLTYPE GetEvictionPriority() override { return 0; }
};
} // namespace

int32_t InitializeForContract(void*, uint32_t*, UgevrNvEvent*, const Dispatch&) noexcept;
int32_t InitializeDxvkForContract(void*, uint32_t*, UgevrNvEvent*, const DxvkProbeConfig*) noexcept;

void CheckMultiBackendAndDxvk(ID3D11Device* warpDevice) {
    // 1. Native Windows non-NVIDIA D3D11 adapters (AMD, Intel, Qualcomm) report structured refusal + D3D12/CAS hint.
    const uint32_t nonNvidiaVendors[] = {kVendorAmd, kVendorIntel, kVendorQualcommPci, kVendorQualcommAcpi};
    for (uint32_t vendor : nonNvidiaVendors) {
        ComPtr<FakeVendorDxvkDevice> fakeDev;
        fakeDev.Attach(new FakeVendorDxvkDevice(warpDevice, vendor, 0x744Cu, false));
        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(fakeDev.Get()) == Status::NonNvidia);
        const auto& st = vrs.GetBackendStatus();
        assert(st.backend == VrsBackend::None && st.probedBackend == VrsBackend::None);
        assert(st.reason == VrsStatusReason::D3D11VendorNoVrsApi);
        assert(strcmp(VrsBackendName(st.backend), "none") == 0);
        assert(strcmp(VrsStatusReasonName(st.reason), "d3d11_vendor_no_vrs_api") == 0);
        assert(st.vendorId == vendor && st.deviceId == 0x744Cu);
        assert((st.flags & kBackendFlagRecommendsD3D12VrsOrCas) != 0);
        assert((st.flags & kBackendFlagDxvkInteropDetected) == 0);

        // Verify ABI export also reflects structured refusal after UgevrNv_Initialize failure.
        ComPtr<FakeEyeResource> eyeRes;
        eyeRes.Attach(new FakeEyeResource(fakeDev.Get()));
        uint32_t token{};
        UgevrNvEvent cb{};
        assert(UgevrNv_Initialize(eyeRes.Get(), &token, &cb) == int(Status::NonNvidia));
        UgevrNvBackendStatus abiStatus{};
        abiStatus.size = sizeof(abiStatus);
        abiStatus.version = 1;
        assert(UgevrNv_GetBackendStatus(&abiStatus) == 0);
        assert(abiStatus.backend == uint32_t(VrsBackend::None));
        assert(abiStatus.reason == uint32_t(VrsStatusReason::D3D11VendorNoVrsApi));
        assert(abiStatus.vendorId == vendor && abiStatus.deviceId == 0x744Cu);
        assert((abiStatus.flags & kBackendFlagRecommendsD3D12VrsOrCas) != 0);
    }

    // 2. WARP adapter reports WarpAdapter distinct from hardware vendor refusal.
    {
        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(warpDevice) == Status::NonNvidia);
        const auto& st = vrs.GetBackendStatus();
        assert(st.vendorId == kVendorMicrosoftWarp);
        assert(st.reason == VrsStatusReason::WarpAdapter);
        assert(strcmp(VrsStatusReasonName(st.reason), "warp_adapter") == 0);
        assert((st.flags & kBackendFlagRecommendsD3D12VrsOrCas) == 0);
    }

    // 3. DXVK Vulkan FSR capability probe + honest fail-closed (no synchronous VkCommandBuffer hook).
    for (uint32_t vendor : {kVendorAmd, kVendorIntel, kVendorQualcommPci, kVendorQualcommAcpi}) {
        FakeVkState vk{};
        vk.minTexel = {8, 8};
        vk.maxTexel = {16, 16};
        gFakeVk = &vk;

        ComPtr<FakeVendorDxvkDevice> dxvkDev;
        dxvkDev.Attach(new FakeVendorDxvkDevice(warpDevice, vendor, 0x163Fu, true,
            vk.instance, vk.physDev, vk.device));
        DxvkProbeConfig probe{};
        probe.getInstanceProcAddr = &FakeVkGetInstanceProcAddr;
        probe.getDeviceProcAddr = &FakeVkGetDeviceProcAddr;

        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(dxvkDev.Get(), nullptr, nullptr, &probe) == Status::Unsupported);
        const auto& st = vrs.GetBackendStatus();
        assert(st.backend == VrsBackend::None);
        assert(st.probedBackend == VrsBackend::DxvkVulkanFsr);
        assert(st.reason == VrsStatusReason::DxvkFsrCapableNoCmdBufHook);
        assert(strcmp(VrsBackendName(st.probedBackend), "dxvk_vk_fsr") == 0);
        assert(strcmp(VrsStatusReasonName(st.reason), "dxvk_fsr_capable_no_cmdbuf_hook") == 0);
        assert(st.vendorId == vendor && st.deviceId == 0x163Fu);
        assert(st.tileWidth == 16 && st.tileHeight == 16);
        assert(st.minTileWidth == 8 && st.minTileHeight == 8 && st.maxTileWidth == 16 && st.maxTileHeight == 16);
        assert((st.flags & kBackendFlagDxvkInteropDetected) != 0);
        assert((st.flags & kBackendFlagVkFsrPipelineSupported) != 0);
        assert((st.flags & kBackendFlagVkFsrAttachmentSupported) != 0);
        assert((st.flags & kBackendFlagVkCmdSetFsrResolved) != 0);
        assert((st.flags & kBackendFlagRecommendsD3D12VrsOrCas) != 0);
        assert((st.flags & kBackendFlagDxvkCmdBufHookAttached) == 0);
        assert(vk.features2Calls == 1 && vk.properties2Calls == 1 && vk.cmdSetFsrCalls == 0);

        // Fail-closed invariant: Begin must refuse and never call vkCmdSetFragmentShadingRateKHR.
        constexpr XrFovf fov{-0.8f, 0.8f, 0.8f, -0.8f};
        assert(vrs.Begin(0, 512, 512, FoveationPreset::Balanced, fov, {}) == Status::Unavailable);
        assert(vk.cmdSetFsrCalls == 0);
    }

    // 3b. NVIDIA on Proton/DXVK (missing nvapi64.dll) falls through cleanly to DXVK Vulkan FSR probe.
    {
        FakeVkState vk{};
        vk.minTexel = {16, 16};
        vk.maxTexel = {16, 16};
        gFakeVk = &vk;

        ComPtr<FakeVendorDxvkDevice> nvDxvkDev;
        nvDxvkDev.Attach(new FakeVendorDxvkDevice(warpDevice, kVendorNvidia, 0x2684u, true,
            vk.instance, vk.physDev, vk.device));
        DxvkProbeConfig probe{};
        probe.getInstanceProcAddr = &FakeVkGetInstanceProcAddr;
        probe.getDeviceProcAddr = &FakeVkGetDeviceProcAddr;

        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(nvDxvkDev.Get(), nullptr, Missing, &probe) == Status::Unsupported);
        const auto& st = vrs.GetBackendStatus();
        assert(st.vendorId == kVendorNvidia && st.probedBackend == VrsBackend::DxvkVulkanFsr);
        assert(st.backend == VrsBackend::None && st.reason == VrsStatusReason::DxvkFsrCapableNoCmdBufHook);
        assert(st.tileWidth == 16 && st.tileHeight == 16);
        assert((st.flags & kBackendFlagDxvkInteropDetected) != 0);

        // NVIDIA native Windows without DXVK and missing nvapi64.dll preserves NVAPI refusal.
        ComPtr<FakeVendorDxvkDevice> nvNativeDev;
        nvNativeDev.Attach(new FakeVendorDxvkDevice(warpDevice, kVendorNvidia, 0x2684u, false));
        assert(vrs.Initialize(nvNativeDev.Get(), nullptr, Missing, &probe) == Status::MissingDll);
        assert(vrs.GetBackendStatus().vendorId == kVendorNvidia);
        assert(vrs.GetBackendStatus().probedBackend == VrsBackend::NvapiD3D11);
        assert(vrs.GetBackendStatus().reason == VrsStatusReason::NvapiUnavailable);
        assert((vrs.GetBackendStatus().flags & kBackendFlagRecommendsD3D12VrsOrCas) != 0);
    }

    // 4. DXVK Vulkan FSR active execution path when synchronous command-buffer hook is attached.
    {
        FakeVkState vk{};
        vk.minTexel = {8, 8};
        vk.maxTexel = {8, 8}; // Force 8x8 tile selection (e.g. RDNA/Arc 8x8 shading-rate tile)
        gFakeVk = &vk;

        ComPtr<FakeVendorDxvkDevice> dxvkDev;
        dxvkDev.Attach(new FakeVendorDxvkDevice(warpDevice, kVendorAmd, 0x744Cu, true,
            vk.instance, vk.physDev, vk.device));
        DxvkProbeConfig activeConfig{};
        activeConfig.getInstanceProcAddr = &FakeVkGetInstanceProcAddr;
        activeConfig.getDeviceProcAddr = &FakeVkGetDeviceProcAddr;
        activeConfig.acquireCommandBuffer = &FakeAcquireCommandBuffer;
        activeConfig.submitShadingRatePlan = &FakeSubmitShadingRatePlan;
        activeConfig.userData = &vk;

        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(dxvkDev.Get(), nullptr, nullptr, &activeConfig) == Status::Ok);
        const auto& st = vrs.GetBackendStatus();
        assert(vrs.ActiveBackend() == VrsBackend::DxvkVulkanFsr);
        assert(st.backend == VrsBackend::DxvkVulkanFsr && st.probedBackend == VrsBackend::DxvkVulkanFsr);
        assert(st.reason == VrsStatusReason::DxvkFsrActive);
        assert(strcmp(VrsStatusReasonName(st.reason), "dxvk_fsr_active") == 0);
        assert(st.tileWidth == 8 && st.tileHeight == 8);
        assert((st.flags & kBackendFlagDxvkCmdBufHookAttached) != 0);
        assert((st.flags & kBackendFlagRecommendsD3D12VrsOrCas) == 0);

        constexpr XrFovf fov{-0.8f, 0.8f, 0.8f, -0.8f};
        GazeSample gaze{};
        assert(vrs.Begin(0, 512, 512, FoveationPreset::Balanced, fov, gaze) == Status::Ok);
        assert(vrs.IsDirty() && vk.planSubmitCalls == 1 && vk.lastSubmittedTileSize == 8 &&
            vk.lastSubmittedTilesCount == 64u * 64u);
        assert(vk.cmdSetFsrCalls == 1 && vk.lastFragmentSize.width == 1 && vk.lastFragmentSize.height == 1);
        assert(vk.lastCombinerOps[0] == VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR &&
            vk.lastCombinerOps[1] == VK_FRAGMENT_SHADING_RATE_COMBINER_OP_REPLACE_KHR);
        assert(vrs.End() == Status::Ok && !vrs.IsDirty() && vk.cmdSetFsrCalls == 2);
        assert(vk.lastCombinerOps[0] == VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR &&
            vk.lastCombinerOps[1] == VK_FRAGMENT_SHADING_RATE_COMBINER_OP_KEEP_KHR);

        // Cached eye plan is reused while gaze stays within threshold, then regenerated on shift.
        assert(vrs.Begin(0, 512, 512, FoveationPreset::Balanced, fov, gaze) == Status::Ok);
        assert(vk.planSubmitCalls == 1 && vrs.End() == Status::Ok);
        gaze = GazeSample::FromCenter(0.7f, 0.3f, 0.02f, true);
        assert(vrs.Begin(0, 512, 512, FoveationPreset::Balanced, fov, gaze) == Status::Ok);
        assert(vk.planSubmitCalls == 2);

        // Failed restore keeps dirty state and recovers on retry.
        vk.failAcquireCmdBuf = true;
        assert(vrs.End() == Status::RestoreFailed && vrs.IsDirty());
        vk.failAcquireCmdBuf = false;
        assert(vrs.End() == Status::Ok && !vrs.IsDirty());
        vrs.Shutdown();

        // Exercise full C ABI queue/render/status lifecycle on DXVK backend.
        ComPtr<FakeEyeResource> eyeRes;
        eyeRes.Attach(new FakeEyeResource(dxvkDev.Get()));
        uint32_t token{};
        UgevrNvEvent render{};
        assert(InitializeDxvkForContract(eyeRes.Get(), &token, &render, &activeConfig) == 0 && token && render);
        UgevrNvBackendStatus abiStatus{};
        abiStatus.size = sizeof(abiStatus);
        abiStatus.version = 1;
        assert(UgevrNv_GetBackendStatus(&abiStatus) == 0);
        assert(abiStatus.backend == uint32_t(VrsBackend::DxvkVulkanFsr));
        assert(abiStatus.reason == uint32_t(VrsStatusReason::DxvkFsrActive));
        assert(abiStatus.tileWidth == 8 && abiStatus.tileHeight == 8);
        UgevrNvEye input{60, 1, 0, 256, 256, 2, 0, -0.8f, 0.8f, 0.8f, -0.8f, 0, 0, 0, 1};
        int ticket{};
        assert(UgevrNv_QueueEye(token, &input, &ticket) == 0);
        const int callsBefore = vk.cmdSetFsrCalls;
        render(ticket);
        assert(vk.cmdSetFsrCalls == callsBefore + 1);
        render(ticket + 2);
        assert(vk.cmdSetFsrCalls == callsBefore + 2);
        UgevrNv_Shutdown(token);
        assert(UgevrNv_GetBackendStatus(&abiStatus) == 0 && abiStatus.backend == uint32_t(VrsBackend::None));
    }

    // 5. DXVK negative paths: unsupported attachment FSR, missing vkCmdSetFragmentShadingRateKHR,
    // missing vulkan-1.dll (never force-loaded), and null Vulkan handles.
    {
        FakeVkState vk{};
        vk.attachmentFsr = 0;
        gFakeVk = &vk;
        ComPtr<FakeVendorDxvkDevice> dxvkDev;
        dxvkDev.Attach(new FakeVendorDxvkDevice(warpDevice, kVendorIntel, 0x56A0u, true,
            vk.instance, vk.physDev, vk.device));
        DxvkProbeConfig probe{};
        probe.getInstanceProcAddr = &FakeVkGetInstanceProcAddr;
        probe.getDeviceProcAddr = &FakeVkGetDeviceProcAddr;
        D3D11NvapiVrs vrs;
        assert(vrs.Initialize(dxvkDev.Get(), nullptr, nullptr, &probe) == Status::Unsupported);
        assert(vrs.GetBackendStatus().reason == VrsStatusReason::DxvkFsrUnsupported);
        assert((vrs.GetBackendStatus().flags & kBackendFlagRecommendsD3D12VrsOrCas) != 0);

        vk.attachmentFsr = 1;
        vk.exposeCmdSetFsr = false;
        assert(vrs.Initialize(dxvkDev.Get(), nullptr, nullptr, &probe) == Status::Unsupported);
        assert(vrs.GetBackendStatus().reason == VrsStatusReason::DxvkFsrUnsupported);

        DxvkProbeConfig missingVk{};
        missingVk.getVulkanModule = &FakeMissingVulkanModule;
        assert(vrs.Initialize(dxvkDev.Get(), nullptr, nullptr, &missingVk) == Status::Unavailable);
        assert(vrs.GetBackendStatus().reason == VrsStatusReason::DxvkVulkanUnavailable);

        ComPtr<FakeVendorDxvkDevice> nullHandlesDev;
        nullHandlesDev.Attach(new FakeVendorDxvkDevice(warpDevice, kVendorAmd, 0x744Cu, true,
            vk.instance, vk.physDev, nullptr));
        assert(vrs.Initialize(nullHandlesDev.Get(), nullptr, nullptr, &probe) == Status::Unavailable);
        assert(vrs.GetBackendStatus().reason == VrsStatusReason::DxvkVulkanUnavailable);
    }

    // 6. Validate UgevrNv_GetBackendStatus argument checking.
    {
        assert(UgevrNv_GetBackendStatus(nullptr) == int(Status::InvalidInput));
        UgevrNvBackendStatus bad{};
        bad.size = 16;
        assert(UgevrNv_GetBackendStatus(&bad) == int(Status::InvalidInput));
        bad.size = sizeof(bad);
        bad.version = 99;
        assert(UgevrNv_GetBackendStatus(&bad) == int(Status::InvalidInput));
    }

    gFakeVk = nullptr;
}

void CheckEvents(ID3D11Device* device, const Dispatch& api) {
    ComPtr<ID3D11Texture2D> target;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = 256;
    desc.SampleDesc.Count = desc.MipLevels = desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &target)));
    uint32_t token{};
    UgevrNvEvent render{};
    assert(InitializeForContract(target.Get(), &token, &render, api) == 0 && token && render);
    UgevrNvBackendStatus abiStatus{};
    abiStatus.size = sizeof(abiStatus);
    abiStatus.version = 1;
    assert(UgevrNv_GetBackendStatus(&abiStatus) == 0 &&
        abiStatus.backend == uint32_t(VrsBackend::NvapiD3D11) &&
        abiStatus.reason == uint32_t(VrsStatusReason::NvapiActive));
    UgevrNvEye input{60, 1, 0, 256, 256, 2, 0, -0.8f, 0.8f, 0.8f, -0.8f, 0, 0, 0, 1};
    int first{}, second{};
    assert(UgevrNv_QueueEye(token, &input, &first) == 0);
    input.eye = 1;
    input.width = 512;
    input.version = 2;
    input.gazeValid = 1;
    input.x = 0.75f;
    input.y = 0.25f;
    input.z = 0.01f;
    assert(UgevrNv_QueueEye(token, &input, &second) == 0 && second != first);
    render(first);
    assert(enabled && bound && pixels.size() == 256);
    render(first + 1);
    assert(!enabled && !bound);
    render(first + 2);
    render(first); // stale event cannot bind
    assert(!enabled && !bound);
    render(second);
    assert(enabled && pixels.size() == 512);
    assert(pixels[4 * 32 + 24] == kShadingRate1x1 && pixels[8 * 32 + 16] != kShadingRate1x1);
    render(second + 2); // skipped AfterForwardOpaque
    assert(!enabled && !bound);
    // Verify 5 repeated Built-in brackets (GBuffer, Lighting, ImageEffectsOpaque,
    // ForwardAlpha, ImageEffects) share one cached ticket cleanly before retirement.
    int multi{};
    assert(UgevrNv_QueueEye(token, &input, &multi) == 0);
    const int createsBeforeMulti = creates;
    for (int bracket = 0; bracket < 5; ++bracket) {
        render(multi);
        assert(enabled && bound);
        render(multi + 1);
        assert(!enabled && !bound);
    }
    assert(creates == createsBeforeMulti);
    render(multi);
    render(multi); // skipped intermediate end keeps active VRS without re-entering Begin
    assert(enabled && bound);
    render(multi + 1);
    render(multi + 1); // redundant end is a safe no-op
    assert(!enabled && !bound);
    render(multi);
    render(multi + 2); // final retirement restores 1x1 and clears slot
    assert(!enabled && !bound);
    render(multi); // stale ticket after retirement cannot re-bind
    assert(!enabled && !bound);
    // A throwing SRP draw retires before the overlay. Stale transparent or
    // deferred callbacks cannot affect the next eye's bracket.
    int interrupted{};
    assert(UgevrNv_QueueEye(token, &input, &interrupted) == 0);
    render(interrupted);
    render(interrupted + 2);
    render(interrupted);
    assert(!enabled && !bound);
    assert(UgevrNv_QueueEye(token, &input, &first) == 0);
    render(first);
    render(interrupted + 1);
    assert(enabled && bound);
    // Regression: consecutive restore failures through BOTH end (first + 1) AND final
    // retirement (first + 2) keep restorePending alive after managed shutdown without stranding
    // driver state; kUgevrNvCleanupEvent recovers cleanly without another eye submission.
    failRestoreCount = 2;
    UgevrNv_Shutdown(token);
    assert(UgevrNv_QueueEye(token, &input, &second) == int(Status::Unavailable));
    assert(UgevrNv_IsCleanupPending() == 1);
    render(first + 1);
    assert(enabled && loads != unloads && UgevrNv_IsCleanupPending() == 1);
    render(first + 2);
    assert(enabled && loads != unloads && UgevrNv_IsCleanupPending() == 1);
    uint32_t busyToken{};
    UgevrNvEvent recoveryRender{};
    assert(InitializeForContract(target.Get(), &busyToken, &recoveryRender, api) == int(Status::Busy) &&
        recoveryRender == render);
    recoveryRender(kUgevrNvCleanupEvent);
    assert(!enabled && !bound && loads == unloads && UgevrNv_IsCleanupPending() == 0);
    uint32_t next{};
    assert(InitializeForContract(target.Get(), &next, &render, api) == 0 && next != token);
    UgevrNv_Shutdown(token);
    render(first);
    assert(!bound && !enabled);
    int tickets[32]{};
    for (int& ticket : tickets) assert(UgevrNv_QueueEye(next, &input, &ticket) == 0);
    assert(UgevrNv_QueueEye(next, &input, &second) == int(Status::Busy));
    for (const int ticket : tickets) render(ticket + 2);
    UgevrNv_Shutdown(next);
    assert(loads == unloads);
}

// Optional standalone offscreen probe. Verify the shaded block pattern and
// restored full-rate shading on the default hardware adapter without Unity.
void CheckHardware() {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, &ctx)));
    constexpr UINT size = 1024;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = size;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> target;
    ComPtr<ID3D11RenderTargetView> rtv;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &target)));
    assert(SUCCEEDED(device->CreateRenderTargetView(target.Get(), nullptr, &rtv)));
    D3D11_TEXTURE2D_DESC depthDesc = desc;
    depthDesc.Format = DXGI_FORMAT_D32_FLOAT;
    depthDesc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    ComPtr<ID3D11Texture2D> depth;
    ComPtr<ID3D11DepthStencilView> dsv;
    assert(SUCCEEDED(device->CreateTexture2D(&depthDesc, nullptr, &depth)));
    assert(SUCCEEDED(device->CreateDepthStencilView(depth.Get(), nullptr, &dsv)));
    ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), dsv.Get());
    D3D11_VIEWPORT viewport{0, 0, size, size, 0, 1};
    ctx->RSSetViewports(1, &viewport);
    const char source[] =
        "struct V {float4 pos:SV_Position; float2 uv:TEXCOORD;};"
        "V vs(uint id:SV_VertexID) { V o;"
        " o.pos=float4(id==1 ? 3:-1,id==2 ? -3:1,0,1);"
        " o.uv=float2(id==1?2:0,id==2?2:0); return o; }"
        "float4 ps(V input):SV_Target { return float4(frac(input.uv * (1024.0/127.0)),0,1); }";
    ComPtr<ID3DBlob> vs, ps;
    assert(SUCCEEDED(D3DCompile(source, sizeof(source), nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vs, nullptr)));
    assert(SUCCEEDED(D3DCompile(source, sizeof(source), nullptr, nullptr, nullptr, "ps", "ps_5_0", 0, 0, &ps, nullptr)));
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    assert(SUCCEEDED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex)));
    assert(SUCCEEDED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel)));
    ctx->VSSetShader(vertex.Get(), nullptr, 0);
    ctx->PSSetShader(pixel.Get(), nullptr, 0);
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    desc.BindFlags = 0;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> staging;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &staging)));
    auto draw = [&]() {
        ctx->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH, 1.0f, 0);
        ctx->Draw(3, 0);
        ctx->CopyResource(staging.Get(), target.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        assert(SUCCEEDED(ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped)));
        // The shader encodes the sample position. Each coarse block starts
        // where both horizontal and vertical color components change.
        unsigned blocks = 0;
        for (UINT y = 0; y < size; ++y) {
            const auto row = static_cast<const uint8_t*>(mapped.pData) + y * mapped.RowPitch;
            for (UINT x = 0; x < size; ++x) {
                const auto pixelColor = row + 4 * x;
                if ((!x || pixelColor[0] != pixelColor[-4]) &&
                    (!y || pixelColor[1] != (pixelColor - mapped.RowPitch)[1])) ++blocks;
            }
        }
        ctx->Unmap(staging.Get(), 0);
        return blocks;
    };
    const auto baseline = draw();
    assert(baseline == size * size);
    D3D11NvapiVrs vrs;
    constexpr XrFovf fov{-0.8f, 0.8f, 0.8f, -0.8f};
    for (auto preset : {FoveationPreset::Conservative, FoveationPreset::Balanced, FoveationPreset::Performance}) {
        assert(vrs.Initialize(device.Get()) == Status::Ok);
        FoveationConfig config{};
        config.preset = preset;
        ShadingRateImagePlan plan;
        assert(GenerateShadingRateImage(size, size, fov, {}, config, plan));
        unsigned expected = 0;
        for (auto tile : plan.tiles)
            expected += tile == kShadingRate1x1 ? 256 : tile == kShadingRate2x2 ? 64 : 16;
        assert(vrs.Begin(0, size, size, preset, fov, {}) == Status::Ok);
        const auto foveated = draw();
        assert(vrs.End() == Status::Ok);
        const auto restored = draw();
        printf("NVAPI preset=%u baseline=%u expected=%u shadedBlocks=%u restored=%u\n",
            unsigned(preset), baseline, expected, foveated, restored);
        assert(foveated == expected && restored == baseline);
        assert(vrs.Begin(1, size, size, preset, fov, {}) == Status::Ok);
        assert(draw() == expected);
        vrs.Shutdown();
        assert(draw() == baseline);
    }
    uint32_t token{};
    UgevrNvEvent render{};
    UgevrNvEye eye{60, 1, 0, size, size, 2, 0, -0.8f, 0.8f, 0.8f, -0.8f, 0, 0, 0, 1};
    int ticket{};
    assert(UgevrNv_Initialize(target.Get(), &token, &render) == 0);
    assert(UgevrNv_QueueEye(token, &eye, &ticket) == 0);
    render(ticket);
    assert(draw() < baseline);
    UgevrNv_Shutdown(token);
    render(ticket + 2);
    assert(draw() == baseline);
    ctx->ClearState();
    ctx->Flush();
}

int main(int argc, char** argv) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc == 2 && !strcmp(argv[1], "--hardware")) CheckHardware();
    puts("Starting WARP");
    ID3D11Device* device{};
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, nullptr)));
    D3D11NvapiVrs renderer;
    Dispatch api{Init, Unload, Caps, Create, View, Rates};
    assert(renderer.Initialize(device) == Status::NonNvidia);
    assert(renderer.GetBackendStatus().reason == VrsStatusReason::WarpAdapter);
    assert(renderer.Initialize(device, nullptr, Missing) == Status::MissingDll);
    assert(renderer.GetBackendStatus().reason == VrsStatusReason::NvapiUnavailable);
    auto missing = api;
    missing.setRates = nullptr;
    assert(renderer.Initialize(device, &missing) == Status::MissingFunction);
    assert(renderer.GetBackendStatus().reason == VrsStatusReason::NvapiUnavailable);
    assert(renderer.Initialize(device, &api) == Status::Unsupported);
    assert(renderer.GetBackendStatus().reason == VrsStatusReason::NvapiGpuNoVrsSupport);
    assert(!changes && !creates && loads == 1 && unloads == 1);
    supported = true;
    assert(renderer.Initialize(device, &api) == Status::Ok);
    assert(renderer.ActiveBackend() == VrsBackend::NvapiD3D11);
    assert(renderer.GetBackendStatus().reason == VrsStatusReason::NvapiActive);
    constexpr XrFovf fov{-0.9f, 0.8f, 0.8f, -0.9f};
    GazeSample gaze{};
    FoveationConfig cfg{};
    ShadingRateImagePlan expected;
    auto begin = [&](uint32_t eye, uint32_t width = 1001) {
        return renderer.Begin(eye, width, 897, cfg.preset, fov, gaze);
    };
    assert(begin(2) == Status::InvalidInput && !changes);
    assert(begin(0) == Status::Ok && enabled && bound);
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles);
    const auto fixed = pixels;
    assert(renderer.End() == Status::Ok && !enabled && !bound);
    assert(begin(1) == Status::Ok && renderer.End() == Status::Ok);
    assert(begin(0) == Status::Ok && renderer.End() == Status::Ok && creates == 2);
    gaze.valid = true;
    gaze.pose.orientation = {0, 0.2f, 0, 0.98f};
    assert(begin(0) == Status::Ok && creates == 2);
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles &&
        expected.center.usedEyeTracking && pixels != fixed);
    assert(renderer.End() == Status::Ok);
    gaze = GazeSample::FromCenter(0.65f, 0.3f, 0.04f, true);
    assert(begin(0) == Status::Ok && renderer.End() == Status::Ok);
    const auto shifted = pixels;
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles);
    gaze.centerX += 0.03f;
    assert(begin(0) == Status::Ok && pixels == shifted && renderer.End() == Status::Ok);
    gaze.centerX += 0.03f;
    assert(begin(0) == Status::Ok && pixels != shifted && renderer.End() == Status::Ok && creates == 2);
    gaze = {};
    assert(begin(1) == Status::Ok && pixels == fixed && renderer.End() == Status::Ok);
    cfg.preset = FoveationPreset::Performance;
    assert(begin(0) == Status::Ok && creates == 3 && renderer.End() == Status::Ok);
    assert(begin(0, 800) == Status::Ok && creates == 4 && renderer.End() == Status::Ok);
    failView = true;
    assert(begin(0) == Status::ViewFailed && !enabled && !bound);
    failView = false;
    failRates = true;
    assert(begin(0) == Status::BindFailed && !enabled && !bound);
    failRates = false;
    failRestoreCount = 1;
    assert(begin(0) == Status::Ok && renderer.End() == Status::RestoreFailed && !bound);
    assert(renderer.End() == Status::Ok && !enabled);
    assert(begin(0) == Status::Ok);
    renderer.Shutdown();
    renderer.Shutdown();
    assert(!enabled && !bound && unloads == loads);
    assert(UgevrNv_GetAbiVersion() == 1 && UgevrNv_Initialize(nullptr, nullptr, nullptr) == int(Status::InvalidInput));
    CheckEvents(device, api);
    CheckMultiBackendAndDxvk(device);
    assert(device->Release() == 0);
    puts("D3D11 multi-backend VRS contract passed (NVAPI, DXVK Vulkan FSR probe/active/fail-closed, vendor refusal, ABI, COM release)");
}
