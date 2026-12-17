#pragma once

// Called under stateMutex on the Unity render thread. One set of queries
// bounds memory. Skip sampling when the previous GPU results are still pending.
struct EyeGpuTiming {
    ID3D11DeviceContext* context{};
    ID3D11Query* clock{};
    ID3D11Query* marks[6]{};
    uint64_t generation{}, frame{}, revision{};
    unsigned next{};
    bool submitted{};
    uint64_t resultGeneration{}, resultFrame{};
    double milliseconds[4]{};

    void Cancel() {
        if(next && next<6) context->End(clock);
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
        if(next!=6 || !submitted) { Cancel(); return; }
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT data{};
        const UINT flags=D3D11_ASYNC_GETDATA_DONOTFLUSH;
        HRESULT hr=context->GetData(clock,&data,sizeof(data),flags);
        if(hr==S_FALSE) return;
        if(hr!=S_OK || data.Disjoint || !data.Frequency) { Cancel(); return; }
        uint64_t ticks[6]{};
        for(unsigned i=0;i<6;++i) {
            hr=context->GetData(marks[i],&ticks[i],sizeof(ticks[i]),flags);
            if(hr==S_FALSE) return;
            if(hr!=S_OK || (i && ticks[i]<ticks[i-1])) { Cancel(); return; }
        }
        for(unsigned i=0;i<4;++i) {
            unsigned first=i<2 ? i : i+1;
            milliseconds[i]=1000.0*double(ticks[first+1]-ticks[first])/data.Frequency;
        }
        resultGeneration=generation;
        resultFrame=frame;
        Cancel();
    }
    void Mark(unsigned stage,ID3D11Device* device,const NativeFrameDiagnostics& d) {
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
            context->Begin(clock);
        }
        if(next==6) return;
        if(stage!=next || generation!=d.generation || frame!=d.frame || revision!=d.textureRevision) {
            Cancel();
            return;
        }
        context->End(marks[next++]);
        if(next==6) context->End(clock);
    }
};
