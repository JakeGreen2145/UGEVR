#include "../../tests/native/OpenXRD3D12SessionScript.h"
#include "StagedD3D12OpenXR.h"
#include <IUnityGraphicsD3D12.h>
#include <d3dcompiler.h>
#include <cstring>

using v5copy::Eyes;
using v5copy::Ticket;
using ProducerResult = v5copy::Result;

namespace {
IUnityGraphics graphics{};
IUnityGraphicsD3D12v5 api{};
IUnityGraphicsDeviceEventCallback notify;
ID3D12Device* device;
ID3D12Fence* frame;
ID3D12GraphicsCommandList* submitted;
UnityGraphicsD3D12ResourceState* states;
UINT64 returned = 17;
constexpr auto source = D3D12_RESOURCE_STATE_COPY_SOURCE;
constexpr auto rgba = DXGI_FORMAT_R8G8B8A8_UNORM;

constexpr auto bgra = DXGI_FORMAT_B8G8R8A8_UNORM;
constexpr auto rgbaSrgb = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
constexpr auto bgraSrgb = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
DXGI_FORMAT selected = rgba;

XrResult XRAPI_CALL SrgbFormats(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    CHECK(s == session);
    *count = 2;
    if (n) {
        CHECK(n == 2);
        out[0] = rgbaSrgb;
        out[1] = bgraSrgb;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL RgbaOnly(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    CHECK(s == session);
    *count = 1;
    if (n) {
        CHECK(n == 1);
        out[0] = rgba;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL SelectedColor(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    Header(info, XR_TYPE_SWAPCHAIN_CREATE_INFO);
    CHECK(s == session && info->format == selected && info->width == width && info->height == height);
    CHECK(info->sampleCount == 1 && info->faceCount == 1 && info->mipCount == 1 && info->arraySize == 2);
    CHECK(info->usageFlags == (XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT |
                              XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT));
    script.calls += 'K';
    *out = chain;
    return XR_SUCCESS;
}

Resource Multisampled(DXGI_FORMAT color, UINT w = width) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = height;
    desc.DepthOrArraySize = desc.MipLevels = 1;
    desc.Format = color;
    desc.SampleDesc.Count = 4;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    Resource texture;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr,
                                        IID_PPV_ARGS(&texture)));
    return texture;
}

// Draw different colors into individual samples. Uniform clears alone
// cannot distinguish an arithmetic resolve from selecting sample zero.
void DrawSamples(ID3D12CommandQueue* queue, Eyes eyes) {
    constexpr char code[] = R"(
        cbuffer Params : register(b0) { uint eye; uint isBgra; };
        float4 vs(uint id : SV_VertexID) : SV_Position {
            return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
        }
        float4 ps(uint index : SV_SampleIndex) : SV_Target {
            float value = 252.0 / 255.0;
            float4 color = index < 1 + 2 * eye ? float4(value,0,0,1) : float4(0,0,value,1);
            if (isBgra) {
                color.g = (eye ? 160.0 : 32.0) / 255.0;
                color.a = (eye ? 240.0 : 128.0) / 255.0;
            }
            return color;
        })";
    ComPtr<ID3DBlob> vs, ps, blob;
    OK(D3DCompile(code, sizeof(code)-1, nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vs, nullptr));
    OK(D3DCompile(code, sizeof(code)-1, nullptr, nullptr, nullptr, "ps", "ps_5_0", 0, 0, &ps, nullptr));
    D3D12_ROOT_PARAMETER param{};
    param.ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
    param.Constants.Num32BitValues = 2;
    param.ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;
    D3D12_ROOT_SIGNATURE_DESC root{};
    root.NumParameters = 1;
    root.pParameters = &param;
    OK(D3D12SerializeRootSignature(&root, D3D_ROOT_SIGNATURE_VERSION_1, &blob, nullptr));
    ComPtr<ID3D12RootSignature> signature;
    OK(device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&signature)));
    D3D12_GRAPHICS_PIPELINE_STATE_DESC pipeline{};
    pipeline.pRootSignature = signature.Get();
    pipeline.VS = {vs->GetBufferPointer(), vs->GetBufferSize()};
    pipeline.PS = {ps->GetBufferPointer(), ps->GetBufferSize()};
    pipeline.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
    pipeline.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
    pipeline.RasterizerState.DepthClipEnable = TRUE;
    pipeline.RasterizerState.MultisampleEnable = TRUE;
    pipeline.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
    pipeline.SampleMask = UINT_MAX;
    pipeline.SampleDesc.Count = 4;
    pipeline.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
    pipeline.NumRenderTargets = 1;
    pipeline.RTVFormats[0] = selected;
    ComPtr<ID3D12PipelineState> state;
    OK(device->CreateGraphicsPipelineState(&pipeline, IID_PPV_ARGS(&state)));
    D3D12_DESCRIPTOR_HEAP_DESC desc{};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    desc.NumDescriptors = 2;
    ComPtr<ID3D12DescriptorHeap> views;
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&views)));
    auto handle = views->GetCPUDescriptorHandleForHeapStart();
    Commands cmd(device);
    cmd.list->SetPipelineState(state.Get());
    cmd.list->SetGraphicsRootSignature(signature.Get());
    cmd.list->SetGraphicsRoot32BitConstant(0, selected == bgra ? 1u : 0u, 1);
    cmd.list->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    const D3D12_VIEWPORT viewport{0, 0, width, height, 0, 1};
    const D3D12_RECT rect{0, 0, width, height};
    cmd.list->RSSetViewports(1, &viewport);
    cmd.list->RSSetScissorRects(1, &rect);
    for (UINT i = 0; i < 2; ++i) {
        device->CreateRenderTargetView(i ? eyes.right : eyes.left, nullptr, handle);
        cmd.list->OMSetRenderTargets(1, &handle, FALSE, nullptr);
        cmd.list->SetGraphicsRoot32BitConstant(0, i, 0);
        cmd.list->DrawInstanced(3, 1, 0, 0);
        handle.ptr += device->GetDescriptorHandleIncrementSize(desc.Type);
    }
    cmd.Run(queue);
}

// Only an sRGB RTV encodes RGB. Alpha stays linear. Midtones expose
// conversions that the primary-color spatial pattern cannot detect.
void PaintMidtones(ID3D12CommandQueue* queue, Eyes eyes) {
    Commands cmd(device);
    ComPtr<ID3D12DescriptorHeap> views;
    D3D12_DESCRIPTOR_HEAP_DESC desc{};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    desc.NumDescriptors = 2;
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&views)));
    auto handle = views->GetCPUDescriptorHandleForHeapStart();
    const float colors[][4] = {{.5f, .25f, .125f, .2f}, {.25f, .125f, .5f, .8f}};
    D3D12_RENDER_TARGET_VIEW_DESC view{};
    view.Format = selected;
    view.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
    UINT index = 0;
    for (auto* eye : {eyes.left, eyes.right}) {
        device->CreateRenderTargetView(eye, &view, handle);
        cmd.list->ClearRenderTargetView(handle, colors[index++], 0, nullptr);
        handle.ptr += device->GetDescriptorHandleIncrementSize(desc.Type);
    }
    cmd.Run(queue);
}

void VerifySamples(ID3D12CommandQueue* queue, ID3D12Resource* image, bool linearClear = false) {
    const auto desc = image->GetDesc();
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout[2]{};
    UINT64 bytes{};
    device->GetCopyableFootprints(&desc, 0, 2, 0, layout, nullptr, nullptr, &bytes);
    D3D12_RESOURCE_DESC buffer{};
    buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    buffer.Width = bytes;
    buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
    buffer.SampleDesc.Count = 1;
    buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_READBACK;
    Resource readback;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
        D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readback)));
    Commands cmd(device);
    for (UINT i = 0; i < 2; ++i) {
        D3D12_TEXTURE_COPY_LOCATION src{}, dst{};
        src.pResource = image;
        src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        src.SubresourceIndex = i;
        dst.pResource = readback.Get();
        dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        dst.PlacedFootprint = layout[i];
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {image, i, rt, source};
        cmd.list->ResourceBarrier(1, &barrier);
        cmd.list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
        barrier.Transition = {image, i, source, rt};
        cmd.list->ResourceBarrier(1, &barrier);
    }
    cmd.Run(queue);
    void* mapped{};
    OK(readback->Map(0, nullptr, &mapped));
    CHECK(desc.Format == selected && desc.DepthOrArraySize == 2 && desc.SampleDesc.Count == 1);
    const BYTE rgbaBytes[][4] = {{63, 0, 189, 255}, {189, 0, 63, 255}};
    // Distinct green and alpha values distinguish swapping both eyes and
    // red/blue simultaneously from the intended byte order.
    const BYTE bgraBytes[][4] = {{189, 32, 63, 128}, {63, 160, 189, 240}};
    const BYTE rgbaEncoded[][4] = {{188, 137, 99, 51}, {137, 99, 188, 204}};
    const BYTE bgraEncoded[][4] = {{99, 137, 188, 51}, {188, 99, 137, 204}};
    const BYTE rgbaLinear[][4] = {{128, 64, 32, 51}, {64, 32, 128, 204}};
    const BYTE bgraLinear[][4] = {{32, 64, 128, 51}, {128, 32, 64, 204}};
    const auto* expected = selected == bgra ? bgraBytes : rgbaBytes;
    if (linearClear) expected = selected == bgra ? bgraLinear : rgbaLinear;
    if (selected == rgbaSrgb) expected = rgbaEncoded;
    if (selected == bgraSrgb) expected = bgraEncoded;
    for (UINT i = 0; i < 2; ++i) {
        const auto& plane = layout[i];
        for (UINT y = 0; y < height; ++y) {
            auto row = static_cast<const BYTE*>(mapped) + plane.Offset + y * plane.Footprint.RowPitch;
            for (UINT x = 0; x < width; ++x) {
                const auto pixel = row + x * 4;
                if (std::memcmp(pixel, expected[i], 4)) {
                    std::fprintf(stderr, "Eye %u (%u,%u) got %u %u %u %u\n", i, x, y,
                                 pixel[0], pixel[1], pixel[2], pixel[3]);
                    CHECK(false);
                }
            }
        }
    }
    const D3D12_RANGE written{};
    readback->Unmap(0, &written);
}

IUnityInterface* UNITY_INTERFACE_API Lookup(UnityInterfaceGUID guid) {
    if (guid == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
    if (guid == GetUnityInterfaceGUID<IUnityGraphicsD3D12v5>()) return &api;
    return nullptr;
}

template<class T>
T Symbol(HMODULE dll, const char* name) {
    auto address = GetProcAddress(dll, name);
    CHECK(address);
    T fn;
    static_assert(sizeof(fn) == sizeof(address));
    std::memcpy(&fn, &address, sizeof(fn));
    return fn;
}

void Deliver(Ticket ticket) {
    CHECK(ticket.callback && ticket.token && ticket.eventId == 91);
    ticket.callback(ticket.eventId, ticket.token);
}

void Transition(ID3D12CommandQueue* queue, ID3D12Resource* texture,
                D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
    Commands cmd(device);
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {texture, 0, from, to};
    cmd.list->ResourceBarrier(1, &barrier);
    cmd.Run(queue);
}

// Model Unity's state tracker and worker. Neither the list nor the declarations
// are copied by the registry. Read both only after returning from the callback.
void Worker(ID3D12CommandQueue* queue, Eyes inputs) {
    CHECK(submitted && states && states[0].resource == inputs.left && states[1].resource == inputs.right);
    const auto required = inputs.left->GetDesc().SampleDesc.Count == 4 ?
        D3D12_RESOURCE_STATE_RESOLVE_SOURCE : source;
    for (int i = 0; i < 2; ++i) CHECK(states[i].expected == required && states[i].current == required);
    constexpr auto shader = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    Transition(queue, inputs.right, rt, shader);
    Transition(queue, inputs.left, rt, states[0].expected);
    Transition(queue, inputs.right, shader, states[1].expected);
    ID3D12CommandList* lists[] = {submitted};
    queue->ExecuteCommandLists(1, lists);
    for (int i = 0; i < 2; ++i) Transition(queue, states[i].resource, states[i].current, rt);
    submitted = nullptr;
    states = nullptr;
}

void Complete(ID3D12CommandQueue* queue, ID3D12Fence* fence, UINT64 value) {
    OK(queue->Signal(fence, value));
    Commands flush(device);
    flush.Run(queue);
    CHECK(fence->GetCompletedValue() == value);
}

ID3D12CommandQueue* engineQueue;
XrResult XRAPI_CALL Capture(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    expectedQueue = static_cast<const XrGraphicsBindingD3D12KHR*>(info->next)->queue;
    CHECK(expectedQueue != engineQueue && expectedQueue->GetDesc().Type == D3D12_COMMAND_LIST_TYPE_DIRECT);
    return CreateSession(i, info, out);
}

Resource observed[2];
Resource target;
decltype(&V5Take) realTake;
ProducerResult Observe(void* token, Eyes* eyes) {
    auto result = realTake(token, eyes);
    if (result == ProducerResult::Ready) {
        for (auto* eye : {eyes->left, eyes->right}) {
            const auto desc = eye->GetDesc();
            CHECK(desc.Format == selected && desc.SampleDesc.Count == 1 && desc.SampleDesc.Quality == 0 &&
                  desc.Flags == D3D12_RESOURCE_FLAG_NONE);
        }
        observed[0] = eyes->left;
        observed[1] = eyes->right;
        Transfer ordinary(device, expectedQueue, 1);
        Stereo pair{{eyes->left, source}, {eyes->right, source}, {target.Get(), rt}};
        CHECK(ordinary.Copy(expectedQueue, 1, pair) == Result::InvalidTexture);
        pair.left.state = rt;
        CHECK(ordinary.CopyStaged(1, pair) == Result::InvalidState);
    }
    return result;
}

// A typeless allocation carries no view metadata. The caller explicitly
// pairs the RTV and requested swapchain format for each new session.
void RebindViews(v5xr::Producer producer, D3D12Dispatch frames, ID3D12Fence* gate, bool blueFirst) {
    const auto storage = blueFirst ? DXGI_FORMAT_B8G8R8A8_TYPELESS : DXGI_FORMAT_R8G8B8A8_TYPELESS;
    const auto linear = blueFirst ? bgra : rgba;
    const auto encoded = blueFirst ? bgraSrgb : rgbaSrgb;
    auto left = Texture2D(device, 1, width, storage), right = Texture2D(device, 1, width, storage);
    const Eyes inputs{left.Get(), right.Get()};
    const auto epoch = producer.generation();
    CHECK(!producer.stage(epoch, inputs, storage).token);
    CHECK(!producer.stage(epoch, inputs, blueFirst ? rgba : bgra).token);
    CHECK(!producer.stage(epoch, inputs, blueFirst ? rgbaSrgb : bgraSrgb).token);
    auto typed = Texture2D(device, 1, width, linear);
    CHECK(!producer.stage(epoch, {left.Get(), typed.Get()}, linear).token);

    uint64_t counter = 0, revision = 0;
    Ticket previous{};
    for (auto color : {linear, encoded, linear}) {
        selected = color;
        ++revision;
        auto firstImage = Texture2D(device, 2, width, color);
        target = Texture2D(device, 2, width, color);
        script.images[0] = firstImage.Get();
        script.images[1] = target.Get();
        D3D12SessionDispatch dispatch{Requirements, Capture, Local, SelectedColor, Poll, Start, Stop,
            DestroyColor, DestroySpace, Destroy, frames, color == linear ? Formats : SrgbFormats};
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        CHECK(route.Create(instance, 9, device, width, height, color));
        nextState = XR_SESSION_STATE_READY;
        CHECK(route.Poll() && counter == revision && producer.generation() == epoch);
        script.Expect("QSHKVGCI");
        std::array<XrView, 2> views{};
        auto report = route.Predict(counter, 1, revision, views);
        CHECK(report.outcome == Outcome::Predicted);
        auto stale = report.frame;
        --stale.generation;
        CHECK(!route.Stage(stale, revision, inputs).token);
        CHECK(!route.Stage(report.frame, revision - 1, inputs).token);
        PaintMidtones(engineQueue, inputs);
        const auto leftRefs = References(left.Get()), rightRefs = References(right.Get());
        auto ticket = route.Stage(report.frame, revision, inputs);
        CHECK(ticket.token && ticket.token != previous.token);
        if (previous.token) {
            Deliver(previous);
            CHECK(!submitted && route.Finish(revision).producer == ProducerResult::Scheduled);
        }
        previous = ticket;
        ++returned;
        Deliver(ticket);
        Worker(engineQueue, inputs);
        Complete(engineQueue, frame, returned - 1);
        CHECK(route.Finish(revision).producer == ProducerResult::Pending && script.calls == "WBL");
        CHECK(References(left.Get()) > leftRefs && References(right.Get()) > rightRefs);
        Complete(engineQueue, frame, returned);
        OK(expectedQueue->Wait(gate, revision));
        auto result = route.Finish(revision);
        CHECK(result.producer == ProducerResult::Ready && result.finished &&
              result.finished->protocol.outcome == Outcome::Submitted && result.finished->transfer == Result::Queued);
        CHECK(References(left.Get()) == leftRefs && References(right.Get()) == rightRefs);
        for (auto& eye : observed) CHECK(References(eye.Get()) > 1);
        OK(gate->Signal(revision));
        VerifySamples(expectedQueue, target.Get(), color == linear);
        script.Expect("WBLATRP");
        CHECK(route.Stop());
        for (auto& eye : observed) CHECK(References(eye.Get()) == 1);
        script.Expect("khs");
    }
}
}

int main(int argc, char** argv) {
    CHECK(argc == 2);
    const std::string mode = argv[1];
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12Device> owner;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&owner)));
    device = owner.Get();
    auto engine = Queue(device);

    ComPtr<ID3D12Fence> first, second;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&first)));
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&second)));
    frame = first.Get();
    IUnityInterfaces registry{};
    registry.GetInterface = Lookup;
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int n) { CHECK(n == 1); return 91; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) { notify = fn; };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) {
        CHECK(fn && fn == notify);
        notify = nullptr;
    };
    api.GetDevice = [] { return device; };
    api.GetFrameFence = [] { return frame; };
    // Queue access and next-frame prediction intentionally unavailable.
    constexpr auto name = L"V5Copy.dll";
    auto dll = LoadLibraryW(name);
    CHECK(dll);
#define GET(fn) Symbol<decltype(&fn)>(dll, #fn)
    auto load = GET(UnityPluginLoad);
    auto unload = GET(UnityPluginUnload);
    auto generation = GET(V5Generation);
    auto stage = GET(V5Stage);
    auto resolve = GET(V5Resolve4x);
    auto take = GET(V5Take);
    auto cancel = GET(V5Cancel);
    auto drain = GET(V5Drain);
#undef GET
    load(&registry);
    CHECK(notify && !generation());
    api.ExecuteCommandList = [](ID3D12GraphicsCommandList* list, int count,
                                 UnityGraphicsD3D12ResourceState* entries) {
        CHECK(!submitted && list && count == 2 && entries);
        submitted = list;
        states = entries;
        return returned;
    };
    notify(kUnityGfxDeviceEventInitialize);
    CHECK(generation());
    expectedDevice = device;
    engineQueue = engine.Get();
    realTake = take;
    const bool multisample = mode == "resolve" || mode == "resolve-bgra";
    if (mode == "resolve-bgra" || mode == "copy-bgra") selected = bgra;
    if (mode == "srgb-rgba") selected = rgbaSrgb;
    if (mode == "srgb-bgra") selected = bgraSrgb;
    const bool encoded = selected == rgbaSrgb || selected == bgraSrgb;
    const bool blueFirst = selected == bgra || selected == bgraSrgb;
    const auto other = selected == rgba ? bgra : rgba;
    v5xr::Producer producer{generation, multisample ? resolve : stage, Observe, cancel};
    D3D12Dispatch frames{Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End};
    if (mode == "views-bgra" || mode == "views-rgba") {
        RebindViews(producer, frames, second.Get(), mode == "views-bgra");
        CHECK(drain(true));
        unload();
        CHECK(!notify && FreeLibrary(dll));
        std::printf("Verified %s linear-sRGB-linear rebind, stale callback and retirement\n", mode.c_str());
        return 0;
    }
    auto left = multisample ? Multisampled(selected) : Texture2D(device, 1, width, selected);
    auto right = multisample ? Multisampled(selected) : Texture2D(device, 1, width, selected);
    auto firstImage = Texture2D(device, 2, width, selected);
    target = Texture2D(device, 2, width, selected);
    script.images[0] = firstImage.Get();
    script.images[1] = target.Get();
    Eyes inputs{left.Get(), right.Get()};
    if (multisample) {
        const auto gen = generation();
        auto single = Texture2D(device, 1, width, selected);
        CHECK(!stage(gen, inputs, selected).token && !resolve(0, inputs, selected).token);
        CHECK(!resolve(gen, {left.Get(), left.Get()}, selected).token);
        CHECK(!resolve(gen, {left.Get(), single.Get()}, selected).token);
        CHECK(!resolve(gen, {single.Get(), Texture2D(device, 1, width, selected).Get()}, selected).token);
        CHECK(!resolve(gen, {left.Get(), Multisampled(selected, width + 1).Get()}, selected).token);
        CHECK(!resolve(gen, inputs, other).token);
        CHECK(!resolve(gen, {left.Get(), Multisampled(other).Get()}, selected).token);
        const auto srgb = selected == rgba ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
        const auto typeless = selected == rgba ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_B8G8R8A8_TYPELESS;
        CHECK(!resolve(gen, inputs, srgb).token);
        for (auto color : {typeless, srgb}) {
            auto x = Multisampled(color), y = Multisampled(color);
            CHECK(!resolve(gen, {x.Get(), y.Get()}, selected).token);
            CHECK(!resolve(gen, {x.Get(), y.Get()}, color).token);
        }
        CHECK(!submitted && drain(false));
    }
    if (encoded) {
        const auto gen = generation();
        auto linear = blueFirst ? bgra : rgba;
        auto swapped = blueFirst ? rgbaSrgb : bgraSrgb;
        CHECK(!stage(gen, inputs, linear).token && !stage(gen, inputs, swapped).token);
        CHECK(!stage(gen, {left.Get(), Texture2D(device, 1, width, linear).Get()}, selected).token);
        CHECK(!submitted && drain(false));
    }
    D3D12SessionDispatch dispatch{Requirements, Capture, Local, selected == rgba ? Color : SelectedColor, Poll, Start, Stop,
        DestroyColor, DestroySpace, Destroy, frames, encoded ? SrgbFormats : Formats};
    uint64_t counter = 0;
    std::array<XrView, 2> views{};
    if (selected != rgba) {
        auto limited = dispatch;
        limited.formats = encoded ? Formats : RgbaOnly;
        v5xr::StagedD3D12OpenXR refused(producer, limited, counter);
        CHECK(!refused.Create(instance, 9, device, width, height, selected));
        CHECK(refused.Status().reason == D3D12Stage::Formats && !submitted && drain(false));
        script.Expect("QSs");
    }
    auto start = [&](auto& route) {
        CHECK(route.Create(instance, 9, device, width, height, selected));
        nextState = XR_SESSION_STATE_READY;
        CHECK(route.Poll());
        script.Expect("QSHKVGCI");
    };
    auto schedule = [&](auto& route, uint64_t number) {
        auto report = route.Predict(counter, number, 8, views);
        CHECK(report.outcome == Outcome::Predicted);
        auto stale = report.frame;
        ++stale.displayTime;
        CHECK(!route.Stage(stale, 8, inputs).token && !route.Stage(report.frame, 9, inputs).token);
        // The shared spatial oracle expects the left marker in memory
        // byte 0, so draw logical blue for BGRA and red for RGBA.
        Paint(device, engine.Get(), left.Get(), blueFirst ? 2 : 0);
        Paint(device, engine.Get(), right.Get(), 1);
        if (encoded && number == 3) PaintMidtones(engine.Get(), inputs);
        if (multisample && number == 3) DrawSamples(engine.Get(), inputs);
        auto ticket = route.Stage(report.frame, 8, inputs);
        CHECK(ticket.token && !route.Stage(report.frame, 8, inputs).token);
        CHECK(route.Finish(8).producer == ProducerResult::Scheduled);
        return ticket;
    };
    auto produce = [&](auto& route, uint64_t number) {
        ++returned;
        const auto leftRefs = References(inputs.left), rightRefs = References(inputs.right);
        Deliver(schedule(route, number));
        Worker(engine.Get(), inputs);
        Complete(engine.Get(), frame, returned - 1);
        auto pending = route.Finish(8);
        CHECK(pending.producer == ProducerResult::Pending && !pending.finished && script.calls == "WBL");
        CHECK(References(inputs.left) > leftRefs && References(inputs.right) > rightRefs);
        CHECK(!drain(false));
        Complete(engine.Get(), frame, returned);
        const UINT overwrite = blueFirst ? 0 : 2;
        Paint(device, engine.Get(), left.Get(), overwrite);
        Paint(device, engine.Get(), right.Get(), overwrite);
    };
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        produce(route, 1);
        script.verifyDevice = device;
        script.verifyQueue = expectedQueue;
        auto result = route.Finish(8);
        CHECK(result.producer == ProducerResult::Ready && result.finished &&
              result.finished->protocol.outcome == Outcome::Submitted && result.finished->transfer == Result::Queued);
        CHECK(!route.Finish(8).finished);
        script.Expect("WBLATRP");
        script.verifyDevice = nullptr;
        produce(route, 2);
        auto stale = route.Finish(9);
        CHECK(stale.producer == ProducerResult::Canceled && stale.finished->protocol.outcome == Outcome::Skipped);
        script.Expect("WBLE");
        produce(route, 3);
        OK(expectedQueue->Wait(second.Get(), 1));
        CHECK(route.Finish(8).finished->protocol.outcome == Outcome::Submitted);
        CHECK(route.Predict(counter, 4, 8, views).outcome == Outcome::Inactive);
        for (auto& eye : observed) CHECK(References(eye.Get()) > 1);
        OK(second->Signal(1));
        Commands(device).Run(expectedQueue);
        if (multisample || encoded) VerifySamples(expectedQueue, target.Get());
        script.Expect("WBLATRP");
        auto ticket = schedule(route, 4);
        for (auto& eye : observed) CHECK(References(eye.Get()) == 1);
        CHECK(!route.Stop());
        Deliver(ticket);
        CHECK(route.Stop() && drain(false));
        script.Expect("WBLEkhs");
    }
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        ++returned;
        Deliver(schedule(route, 1));
        notify(kUnityGfxDeviceEventBeforeReset);
        notify(kUnityGfxDeviceEventAfterReset);
        CHECK(!route.Stop());
        Worker(engine.Get(), inputs);
        Complete(engine.Get(), frame, returned);
        CHECK(route.Stop());
        script.Expect("WBLEkhs");
    }
    ComPtr<ID3D12CommandQueue> retained;
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        start(route);
        retained = expectedQueue;
        produce(route, 1);
        Paint(device, expectedQueue, target.Get(), blueFirst ? 0 : 2);
        OK(expectedQueue->Wait(second.Get(), 2));
        script.end = XR_ERROR_RUNTIME_FAILURE;
        auto result = route.Finish(8);
        CHECK(result.finished->protocol.outcome == Outcome::EndFailed && route.Status().draining);
        notify(kUnityGfxDeviceEventBeforeReset);
        notify(kUnityGfxDeviceEventAfterReset);
        CHECK(!route.Stop());
        script.Expect("WBLATRP");
    }
    D3D12SessionStatus status{};
    CHECK(!D3D12Session::Collect(instance, status));
    for (auto& eye : observed) CHECK(References(eye.Get()) > 1);
    OK(second->Signal(2));
    for (UINT i = 0; i < 2; ++i) Verify(device, retained.Get(), target.Get(), i, i);
    CHECK(D3D12Session::Collect(instance, status) && status.destroySession == XR_SUCCESS);
    for (auto& eye : observed) CHECK(References(eye.Get()) == 1);
    script.Expect("khs");
    if (multisample || selected != rgba) {
        CHECK(drain(true));
        unload();
        CHECK(!notify && FreeLibrary(dll));
        if (encoded)
            std::printf("Verified %s midtones, alpha, exact format and retirement\n", mode.c_str());
        else if (selected == bgra)
            std::printf("Verified BGRA8 %s stereo bytes, guards, retirement and reset\n", mode.c_str());
        else std::puts("PASS 4x RGBA8 resolve through private OpenXR WARP queue, guards, retirement and reset");
        return 0;
    }
    {
        v5xr::StagedD3D12OpenXR route(producer, dispatch, counter);
        script.end = XR_SUCCESS;
        start(route);
        if (mode == "zero") returned = 0;
        else if (mode == "max") returned = UINT64_MAX;
        else ++returned;
        Deliver(schedule(route, 1));
        Worker(engine.Get(), inputs);
        if (mode == "removed") OK(frame->Signal(UINT64_MAX));
        auto refused = route.Finish(8);
        CHECK(refused.producer == ProducerResult::Uncertain && refused.finished->protocol.outcome == Outcome::Skipped);
        CHECK(!route.Stop() && !drain(true));
        script.Expect("WBLEkhs");
    }
    unload();
    CHECK(FreeLibrary(dll));
    std::printf("PASS v5 DLL to private OpenXR WARP queue: stereo bytes, identity, retirement, reset, %s quarantine\n",
                mode.c_str());
}
