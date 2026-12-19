// Use two persistent WARP textures and an independent rect-clear rasterizer.
Resource targets[2];
for (auto& target : targets) {
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = 128;
    desc.Height = 64;
    desc.DepthOrArraySize = desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    heap.CreationNodeMask = heap.VisibleNodeMask = 1;
    OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr, IID_PPV_ARGS(&target)));
}
auto* left = targets[0].Get();
auto* right = targets[1].Get();
UnityRenderingEvent first{};
for (unsigned n = 1; n <= 3; ++n) {
    submission = n + 7;
    scripted::Identity id{};
    CameraPrediction prediction{};
    CHECK(CameraPredict(left, right, 42, &id, &prediction));
    CHECK(prediction.frame.number == n && id.number == n && id.time == 123456789 + (n-1)*11111111 &&
          prediction.frame.displayTime == id.time && prediction.width == 128 && prediction.height == 64);
    CHECK(ProbeValidate(&id, 42));
    for (unsigned i = 0; i < 2; ++i) {
        const auto& eye = prediction.eyes[i];
        const float shift = n == 1 ? 0.f : n == 2 ? .125f : -.125f;
        CHECK(eye.pose.position.x == shift + (i ? .03125f : -.03125f));
        const int x = 64 - int(eye.pose.position.x * 64) + (i ? -4 : 4);
        const int center = n == 2 && mode == "swapped" ? x + (i ? 12 : -12) : x;
        Commands draw(device);
        ComPtr<ID3D12DescriptorHeap> heap;
        D3D12_DESCRIPTOR_HEAP_DESC desc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1};
        OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap)));
        const auto handle = heap->GetCPUDescriptorHandleForHeapStart();
        device->CreateRenderTargetView(targets[i].Get(), nullptr, handle);
        D3D12_RESOURCE_BARRIER transition{};
        transition.Transition = {targets[i].Get(), 0, D3D12_RESOURCE_STATE_COPY_SOURCE, rt};
        if (n > 1) draw.list->ResourceBarrier(1, &transition);
        const float black[] = {0,0,0,1}, white[] = {1,1,1,1};
        D3D12_RECT rect{center-8,24,center+8,40};
        draw.list->ClearRenderTargetView(handle, black, 0, nullptr);
        draw.list->ClearRenderTargetView(handle, white, 1, &rect);
        transition.Transition = {targets[i].Get(), 0, rt, D3D12_RESOURCE_STATE_COPY_SOURCE};
        draw.list->ResourceBarrier(1, &transition);
        draw.Run(engine.Get());
    }
    int eventId{};
    auto copy = ProbeStage(left, right, &eventId);
    CHECK(copy && eventId == 91);
    if (n == 1) first = copy;
    if (n == 2 && mode == "stale") {
        ownerThread.Issue(first, eventId);
        CHECK(!work && ProbePoll() == -4);
        ownerThread.Issue(copy, eventId);
    } else ownerThread.Issue(copy, eventId);
    CHECK(work);
    ID3D12CommandList* commands[] = {work};
    engine->ExecuteCommandLists(1, commands);
    work = nullptr;
    Commands(device).Run(engine.Get());
    if (n == 2 && mode == "pending") {
        ownerThread.Issue(ProbeSeal());
        CHECK(ProbeFinished() == 0 && References(left) > 1);
        OK(engine->Signal(completion, submission));
        Commands(device).Run(engine.Get());
        CHECK(ProbeFinished() == -1 && References(left) == 1);
        UnityPluginUnload();
        return 0;
    }
    if (mode != "stale" || n == 1) CHECK(!ProbePoll());
    CHECK(!CameraAdvance(n));
    OK(engine->Signal(completion, submission));
    Commands(device).Run(engine.Get());
    if (n == 2 && (mode == "revision" || mode == "stale")) {
        if (mode == "revision") CHECK(!ProbeValidate(&id, 43));
        ownerThread.Issue(ProbeSeal());
        CHECK(ProbeFinished() == -1 && !notify);
        UnityPluginUnload();
        return 0;
    }
    int status;
    do {
        CHECK(ProbeValidate(&id, 42));
        status = ProbePoll();
        if (!status) Sleep(1);
    } while (!status);
    std::puts(ProbeReport());
    if (mode == "swapped" && n == 2) {
        CHECK(status == -3);
        ownerThread.Issue(ProbeSeal());
        CHECK(ProbeFinished() == -1);
        UnityPluginUnload();
        return 0;
    }
    CHECK(status == 1);
}
ownerThread.Issue(ProbeSeal());
CHECK(ProbeFinished() == 1 && unregistered == 1);
std::puts(ProbeReport());
UnityPluginUnload();
