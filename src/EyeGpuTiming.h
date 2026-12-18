#pragma once

// Called under stateMutex on the Unity render thread. One set of queries
// bounds memory. Skip sampling when the previous GPU results are still pending.
struct EyeGpuTiming {
    ID3D11DeviceContext* context{};
    ID3D11Query* clock{};
    ID3D11Query* marks[8]{};
    uint64_t generation{}, frame{}, revision{};
    unsigned next{}, count{}, resultLength{};
    bool submitted{};
    uint64_t resultGeneration{}, resultFrame{};
    double milliseconds[7]{};

    bool Complete() const { return next && next==count; }

    void Cancel() {
        if(next && !Complete()) context->End(clock);
        next=0;
        submitted=false;
    }
    void Drain() {
        Cancel();
        for(auto*& mark:marks) {
            if(mark) mark->Release();
            mark=nullptr;
        }
        if(clock) clock->Release();
        if(context) context->Release();
        clock=nullptr;
        context=nullptr;
        resultFrame=0;
    }
    bool Create(ID3D11Device* device) {
        device->GetImmediateContext(&context);
        D3D11_QUERY_DESC desc{D3D11_QUERY_TIMESTAMP_DISJOINT,0};
        if(!context || FAILED(device->CreateQuery(&desc,&clock))) return false;
        desc.Query=D3D11_QUERY_TIMESTAMP;
        for(auto*& mark:marks)
            if(FAILED(device->CreateQuery(&desc,&mark))) return false;
        return true;
    }
    void Collect() {
        if(!Complete() || !submitted) { Cancel(); return; }
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT data{};
        const UINT flags=D3D11_ASYNC_GETDATA_DONOTFLUSH;
        HRESULT hr=context->GetData(clock,&data,sizeof(data),flags);
        if(hr==S_FALSE) return;
        if(hr!=S_OK || data.Disjoint || !data.Frequency) { Cancel(); return; }
        uint64_t ticks[8]{};
        for(unsigned i=0;i<count;++i) {
            hr=context->GetData(marks[i],&ticks[i],sizeof(ticks[i]),flags);
            if(hr==S_FALSE) return;
            if(hr!=S_OK || (i && ticks[i]<ticks[i-1])) { Cancel(); return; }
        }
        auto interval=[&](unsigned i) {return 1000.0*double(ticks[i+1]-ticks[i])/data.Frequency;};
        // Keep the original four scene/UI fields first for both protocols.
        const unsigned left=count==8 ? 1 : 0;
        for(unsigned i=0;i<4;++i) milliseconds[i]=interval(left+i+(i>=2));
        resultLength=count==8 ? 7 : 4;
        if(count==8) {
            milliseconds[4]=interval(0); // pose callback to left scene
            milliseconds[5]=interval(3); // left UI to right scene
            milliseconds[6]=interval(6); // right UI to submit callback
        }
        resultGeneration=generation;
        resultFrame=frame;
        Cancel();
    }
    void Mark(unsigned stage,ID3D11Device* device,const NativeFrameDiagnostics& d) {
        // Events 0..5 are the original eye-only sequence. Events 8..15
        // bracket those six markers with two extra timestamps.
        const unsigned requestedCount=stage>=8 ? 8 : 6;
        if(stage>=8) stage-=8;
        if(!stage) {
            if(context) {
                ID3D11Device* prior=nullptr;
                context->GetDevice(&prior);
                if(prior!=device) Drain();
                if(prior) prior->Release();
            }
            if(next) Collect();
            if(next) return;
            if(!context && !Create(device)) { Drain(); return; }
            generation=d.generation;
            frame=d.frame;
            revision=d.textureRevision;
            count=requestedCount;
            context->Begin(clock);
        }
        if(Complete()) return;
        if(count!=requestedCount || stage!=next || generation!=d.generation || frame!=d.frame || revision!=d.textureRevision) {
            Cancel();
            return;
        }
        context->End(marks[next++]);
        if(Complete()) context->End(clock);
    }
};
