#include <windows.h>
#include <d3d11.h>
#include <atomic>
#include <thread>
#include <stdexcept>
#include <cstdio>
#include <vector>
#include <string>
#include <chrono>
#include "../../src/NativeFrameContract.h"
#pragma comment(lib, "ole32.lib")

static void Check(bool valid,const char* message) { if(!valid) throw std::runtime_error(message); }
template<class T> T Load(HMODULE dll,const char* name) { auto value=GetProcAddress(dll,name); Check(value!=nullptr,name); return reinterpret_cast<T>(value); }
static std::atomic<int> destroyed{0};
class LifetimeMarker final:public IUnknown {
    std::atomic<ULONG> count{1};
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void** value) override { if(id==__uuidof(IUnknown)) { *value=this; AddRef(); return S_OK; } *value=nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++count; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG value=--count; if(!value) { ++destroyed; delete this; } return value; }
};
static ID3D11Texture2D* Texture(ID3D11Device* device,UINT size=16) {
    D3D11_TEXTURE2D_DESC desc{}; desc.Width=desc.Height=size; desc.MipLevels=desc.ArraySize=1;
    desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM; desc.SampleDesc.Count=1; desc.BindFlags=D3D11_BIND_RENDER_TARGET;
    ID3D11Texture2D* result=nullptr; Check(SUCCEEDED(device->CreateTexture2D(&desc,nullptr,&result)),"create WARP texture");
    auto* marker=new LifetimeMarker;
    const GUID id={0x6587dcaa,0x5c9a,0x4e66,{0x95,0xe6,0x82,0x67,0x31,0x94,0xb2,0x88}};
    Check(SUCCEEDED(result->SetPrivateDataInterface(id,marker)),"set lifetime marker"); marker->Release(); return result;
}
static void CheckCaptureEncoder(HMODULE dll) {
    auto write = Load<HRESULT (*)(const wchar_t*, const BYTE*, UINT, UINT, UINT)>(dll, "WriteEyePng");
    BYTE pixels[] = {255,0,0, 0,255,0, 0,0,255, 255,255,255};
    wchar_t dir[MAX_PATH]{}, path[MAX_PATH]{};
    DWORD size = GetTempPathW(MAX_PATH, dir);
    Check(size && size < MAX_PATH && GetTempFileNameW(dir, L"vrp", 0, path), "temporary PNG");
    struct Temp { wchar_t* path; ~Temp() { DeleteFileW(path); } } temp{path};
    Check(write(path, pixels, 11, 2, 2) == E_INVALIDARG, "reject short RGB buffer");
    Check(write(path, pixels, 12, 2, 2) == S_OK, "encode on fresh thread");
    Check(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED) == S_OK, "encoder released its apartment");
    HRESULT result = write(path, pixels, 12, 2, 2);
    HRESULT changed = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    CoUninitialize();
    Check(result == S_OK && changed == RPC_E_CHANGED_MODE, "encode without disturbing existing STA");
    FILE* file = nullptr;
    Check(_wfopen_s(&file, path, L"rb") == 0, "open PNG");
    BYTE signature[8]{};
    size_t read = fread(signature, 1, sizeof(signature), file);
    fclose(file);
    Check(read == 8 && memcmp(signature, "\x89PNG\r\n\x1a\n", 8) == 0, "expected PNG signature");
}

static void CheckBitmap(HMODULE dll, ID3D11Device* device, DXGI_FORMAT format) {
    auto begin = Load<uint64_t (*)(const char*, const char*, uint64_t, uint64_t)>(dll, "BeginDeferredMirrorCapture");
    auto stage = Load<int (*)(ID3D11Device*, ID3D11Texture2D*, uint64_t)>(dll, "TestStageTexture");
    auto write = Load<int (*)(uint64_t)>(dll, "WriteDeferredMirrorCapture");
    char dir[MAX_PATH]{}, path[MAX_PATH]{};
    DWORD size = GetTempPathA(MAX_PATH,dir);
    Check(size && size < MAX_PATH && GetTempFileNameA(dir,"vrb",0,path), "temporary bitmap");
    std::string metadata = std::string(path)+".txt";
    struct Temp {
        const char *path, *metadata;
        ~Temp() { DeleteFileA(path); DeleteFileA(metadata); }
    } temp{path,metadata.c_str()};
    // Odd dimensions exercise staging pitch padding.
    const bool benchmark = GetEnvironmentVariableA("UGEVR_BENCH_BITMAP",nullptr,0)!=0;
    const UINT width = benchmark ? 2504 : 513, height = benchmark ? 2504 : 527;
    std::vector<DWORD> pixels(width*height);
    for (UINT i=0; i<pixels.size(); ++i) pixels[i]=i*2654435761u;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=width; desc.Height=height; desc.Format=format;
    desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
    D3D11_SUBRESOURCE_DATA data{pixels.data(),width*4,0};
    ID3D11Texture2D* texture=nullptr;
    Check(SUCCEEDED(device->CreateTexture2D(&desc,&data,&texture)), "bitmap source");
    if(format==DXGI_FORMAT_R8G8B8A8_UNORM) {
        auto missed=begin(path,nullptr,1,1);
        Check(missed && write(missed)!=0,"missing render event times out");
        // A regular file cannot serve as the destination directory.
        auto failed=begin((std::string(path)+"\\missing.bmp").c_str(),nullptr,1,2);
        Check(failed && stage(device,texture,failed)==0 && write(failed)!=0,
            "worker reports write failure and releases the batch");
    }
    for(int i=0;i<(benchmark ? 7 : 1);++i) {
        auto start=std::chrono::steady_clock::now();
        Check(DeleteFileA(path)!=0,"clear bitmap destination");
        auto ticket=begin(path,nullptr,1,1);
        Check(ticket && !begin(path,nullptr,1,1) && write(ticket+1)!=0,"single pending capture and exact ticket");
        Check(stage(device,texture,ticket)==0,"stage bitmap");
        Check(GetFileAttributesA(path)==INVALID_FILE_ATTRIBUTES,"staging performs no disk write");
        int status=-1;
        std::thread worker([&]{status=write(ticket);});
        worker.join();
        Check(status==0 && write(ticket)!=0,"write bitmap exactly once");
        if(benchmark) printf("BMP %u %.2f ms\n",unsigned(format),
            std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-start).count());
    }
    texture->Release();
    FILE* file=nullptr;
    Check(fopen_s(&file,path,"rb")==0,"read bitmap");
    BITMAPFILEHEADER fh{}; BITMAPINFOHEADER ih{};
    std::vector<DWORD> result(pixels.size());
    bool valid=fread(&fh,sizeof(fh),1,file)==1 && fread(&ih,sizeof(ih),1,file)==1 &&
        fread(result.data(),4,result.size(),file)==result.size() && fgetc(file)==EOF;
    fclose(file);
    Check(valid && fh.bfType==0x4d42 && fh.bfOffBits==sizeof(fh)+sizeof(ih) &&
        fh.bfSize==fh.bfOffBits+width*height*4 && ih.biWidth==LONG(width) &&
        ih.biHeight==-LONG(height) && ih.biBitCount==32, "top-down bitmap header and size");
    for(size_t i=0;i<pixels.size();++i) {
        DWORD value=pixels[i];
        if(format==DXGI_FORMAT_R8G8B8A8_UNORM)
            value=RGB(GetBValue(value),GetGValue(value),GetRValue(value));
        Check(result[i]==(value|0xff000000u), "bitmap channel order, alpha and row pitch");
    }
}

int main(int argc,char** argv) {
    try {
        Check(argc==2,"pass test DLL path");
        using WaitPose=int (__cdecl*)(uint64_t,uint64_t,int);
        // Probe the shipping ABI without invoking the compositor. The build
        // script puts both DLLs in the same output directory.
        std::string path=argv[1];
        auto shippingPath=path.substr(0,path.find_last_of("/\\")+1)+"UnityVRRenderBridge.dll";
        HMODULE shipping=LoadLibraryA(shippingPath.c_str()); Check(shipping!=nullptr,"load shipping DLL");
        auto shippingWait=Load<WaitPose>(shipping,"WaitForPoseCompletion");
        Check(!shippingWait(0,0,0) && !shippingWait(1,1,0),"no shipping pose before a request");
        Load<WaitPose>(shipping,"ClaimNextPose");
        FreeLibrary(shipping);
        HMODULE dll=LoadLibraryA(argv[1]); Check(dll!=nullptr,"load test DLL");
        auto waitPose=Load<WaitPose>(dll,"WaitForPoseCompletion");
        CheckCaptureEncoder(dll);
        auto event=static_cast<void (__stdcall*)(int)>(Load<void* (*)()>(dll,"GetRenderEventFunc")());
        auto set=Load<void (*)(void*,void*)>(dll,"SetEyeTextures");
        auto frame=Load<void (*)(uint64_t,uint64_t)>(dll,"SetFrameState");
        auto configure=Load<void (*)(int,int,int,int,int)>(dll,"TestConfigureRuntime");
        auto calls=Load<uint64_t (*)(int)>(dll,"TestGetRuntimeCalls");
        auto status=Load<int (*)()>(dll,"GetBridgeStatus"); auto waitError=Load<int (*)()>(dll,"GetPoseWaitError");
        auto diagnostics=Load<int (*)(NativeFrameDiagnostics*,uint32_t)>(dll,"GetNativeFrameDiagnostics");
        auto block=Load<void (*)()>(dll,"TestBlockNextWait");
        auto blocked=Load<int (*)(int)>(dll,"TestWaitForBlockedWait"); auto unblock=Load<void (*)()>(dll,"TestUnblockWait");
        NativeFrameDiagnostics diag{};
        Check(!diagnostics(&diag,sizeof(diag)-1),"reject undersized diagnostics");
        frame(1,1); event(3); diagnostics(&diag,sizeof(diag)); Check(diag.completedDrainGeneration==1,"empty drain acknowledged");
        frame(1,1); event(0); Check(status()==BridgeStaleFrame,"drained generation cannot be resurrected");
        frame(0,1); event(0); Check(status()==BridgeStaleFrame,"zero generation rejected");
        frame(2,0); event(0); Check(status()==BridgeStaleFrame,"zero frame rejected");
        frame(2,1); event(0); Check(status()==BridgeInvalidTextures && calls(0)==0,"null textures rejected before runtime wait");
        ID3D11Device* device=nullptr; ID3D11DeviceContext* context=nullptr;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&context)),"create D3D11 WARP device");
        CheckBitmap(dll,device,DXGI_FORMAT_R8G8B8A8_UNORM);
        CheckBitmap(dll,device,DXGI_FORMAT_B8G8R8A8_UNORM);
        auto* left=Texture(device); auto* right=Texture(device); set(left,right);
        frame(2,2); event(1); Check(calls(1)==0 && status()==BridgeStaleFrame,"submit without wait rejected");
        configure(1,101,1,0,0); frame(2,3); event(0);
        Check(waitPose(2,3,0)==1 && waitError()==101,"wait failure still completes the exact pose callback");
        event(1);
        Check(waitError()==101 && calls(1)==0,"pose wait error prevents submit");
        configure(1,0,0,0,0); frame(2,4); event(0); Check(status()==BridgeInvalidPose,"invalid pose rejected"); event(1); Check(calls(1)==0,"invalid pose never submitted");
        configure(1,0,1,0,0); frame(2,5); event(0);
        Check(waitPose(2,5,0)==1 && waitPose(2,5,15)==1,"poll and maximum budget observe completed pose");
        Check(!waitPose(2,5,-1) && !waitPose(2,5,16),"invalid budgets rejected even for a completed pose");
        Check(!waitPose(1,5,0) && !waitPose(2,4,0),"completion requires matching generation and frame");
        event(1); Check(calls(1)==2,"one eye pair submitted");
        diagnostics(&diag,sizeof(diag)); Check(diag.submittedPairs==1 && diag.completedSubmitFrame==5 && diag.version==1,"submission diagnostics");
        event(1); Check(calls(1)==2,"duplicate submit rejected"); event(0); Check(status()==BridgeDuplicateFrame,"duplicate wait rejected");
        frame(2,6); event(0); frame(2,7); event(1); Check(calls(1)==2,"frame changed after wait rejected");
        frame(1,99); event(0); Check(status()==BridgeStaleFrame,"older generation rejected");
        configure(0,0,1,0,0); frame(3,1); event(0); Check(waitError()==BridgeRuntimeUnavailable,"missing runtime reported");
        configure(1,0,1,0,104); frame(3,2); event(0); event(1); diagnostics(&diag,sizeof(diag));
        Check(calls(1)==4 && diag.submittedPairs==1 && diag.rightSubmitError==104,"partial submit not counted as pair"); event(1); Check(calls(1)==4,"partial pair cannot be retried");
        configure(1,0,1,0,0); frame(3,3); event(0); auto* replacement=Texture(device); set(left,replacement);
        right->Release(); left->Release(); replacement->Release(); Check(destroyed==0,"queued and active references survive caller release");
        event(1); Check(calls(1)==4,"replaced textures invalidate pose association"); Check(destroyed==1,"retired texture released by render callback");
        event(3); context->ClearState(); context->Flush(); Check(destroyed==3,"drain releases active and retired textures on render callback");
        auto* mismatchLeft=Texture(device); auto* mismatchRight=Texture(device,8); set(mismatchLeft,mismatchRight); frame(4,1); event(0); Check(status()==BridgeInvalidTextures,"mismatched dimensions rejected");
        mismatchLeft->Release(); mismatchRight->Release(); event(3);
        ID3D11Device* otherDevice=nullptr; ID3D11DeviceContext* otherContext=nullptr;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&otherDevice,nullptr,&otherContext)),"create second WARP device");
        left=Texture(device); right=Texture(otherDevice); set(left,right); frame(5,1); event(0); Check(status()==BridgeInvalidTextures,"different devices rejected");
        left->Release(); right->Release(); event(3); otherContext->Release(); otherDevice->Release();
        left=Texture(device); set(left,left); frame(6,1); event(0); Check(status()==BridgeInvalidTextures,"same texture for both eyes rejected"); left->Release(); event(3);
        left=Texture(device); right=Texture(device); set(left,right); frame(7,1); block();
        std::atomic<bool> waitEntered{false};
        bool timedOut=false;
        std::thread update([&] {
            waitEntered=blocked(2000)!=0;
            timedOut=!waitPose(7,1,1);
            frame(8,1); set(nullptr,nullptr); unblock();
        });
        event(0); update.join(); Check(waitEntered,"wait entered"); Check(status()==BridgeStaleFrame,"update during wait invalidates completed result");
        Check(timedOut,"blocked runtime wait cannot acknowledge a pending pose");
        Check(!waitPose(7,1,0) && !waitPose(8,1,0),"superseded callback cannot authorize old or new identity");
        diagnostics(&diag,sizeof(diag)); Check(diag.completedPoseGeneration==7 && diag.completedPoseFrame==1,"completed wait keeps original identity");
        left->Release(); right->Release(); event(3); diagnostics(&diag,sizeof(diag)); Check(diag.completedDrainGeneration==8,"updated generation drain acknowledged");
        uint64_t before=calls(1); event(1); Check(calls(1)==before,"queued submit after drain rejected"); event(3);
        // Startup/standby recovery keeps the same runtime, generation and owned
        // textures. Only a fresh, acknowledged valid pose can reach submission.
        left=Texture(device); right=Texture(device); set(left,right);
        configure(1,0,0,0,0); frame(9,1); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeInvalidPose && diag.poseWaitError==0 && diag.completedPoseGeneration==9 && diag.completedPoseFrame==1,"recoverable invalid pose has an exact successful wait acknowledgment");
        Check(waitPose(9,1,1)==1 && status()==BridgeInvalidPose,"callback completion preserves invalid pose status");
        event(1); Check(calls(1)==before,"first invalid recovery sample cannot submit");
        frame(9,2); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeInvalidPose && diag.completedPoseFrame==2,"fresh invalid pose acknowledgment advances without resetting runtime or textures");
        event(1); Check(calls(1)==before,"repeated invalid recovery sample cannot submit");
        const uint64_t pairsBeforeRecovery=diag.submittedPairs;
        configure(1,0,1,0,0); frame(9,3); event(0); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeOk && diag.poseWaitError==0 && diag.completedPoseFrame==3,"fresh valid pose reacquired within the same generation");
        event(1); diagnostics(&diag,sizeof(diag));
        Check(calls(1)==before+2 && diag.submittedPairs==pairsBeforeRecovery+1 && diag.completedSubmitGeneration==9 && diag.completedSubmitFrame==3,"only the valid reacquired sample submits one complete pair");
        auto mark=static_cast<void (__stdcall*)(int)>(Load<void* (*)()>(dll,"GetEyeTimingEventFunc")());
        auto read=Load<uint64_t (*)(uint64_t,double*,unsigned)>(dll,"ReadEyeGpuTiming");
        double ms[4]{};
        frame(9,4); event(0); mark(0); mark(2); event(1);
        frame(9,5); event(0);
        Check(!read(9,ms,4),"incomplete eye timing discarded");
        for(int i=0;i<6;++i) mark(i);
        event(1);
        context->Flush();
        uint64_t measured=0;
        for(uint64_t n=6;!measured && n<106;++n) {
            Sleep(1);
            frame(9,n); event(0);
            Check(!read(8,ms,4) && !read(9,ms,3),"GPU sample requires correct generation and buffer");
            measured=read(9,ms,4);
            event(1);
        }
        Check(measured==5 && !read(9,ms,4),"GPU timing belongs to a single submitted pair");
        for(double value:ms) Check(value>=0 && value<10000,"finite GPU timing");
        configure(1,0,1,0,104); frame(9,106); event(0);
        for(int i=0;i<6;++i) mark(i);
        event(1);
        configure(1,0,1,0,0); frame(9,107); event(0);
        Check(!read(9,ms,4),"failed submission cannot publish timing");
        double span[7]{};
        mark(8); mark(9); mark(2); event(1);
        frame(9,108); event(0);
        Check(!read(9,span,7),"mixed timing protocols discarded");
        for(int i=8;i<16;++i) mark(i);
        event(1); context->Flush();
        measured=0;
        for(uint64_t n=109;!measured && n<209;++n) {
            Sleep(1);
            frame(9,n); event(0);
            Check(!read(9,ms,4) && !read(8,span,7),"extended timing requires full buffer and generation");
            measured=read(9,span,7);
            event(1);
        }
        Check(measured==108 && !read(9,span,7),"one extended GPU result per submitted pair");
        for(double value:span) Check(value>=0 && value<10000,"finite extended GPU interval");
        frame(9,209); event(0); mark(8);
        left->Release(); right->Release(); event(3);
        Check(!waitPose(9,209,0),"drain invalidates matching pose completion");
        Check(!read(9,ms,4) && !read(9,span,7),"drain cancels incomplete query set");
        // Keep the producer's old pair alive across the drain, as Unity does.
        left=Texture(device); right=Texture(device);
        frame(10,1); set(left,right); event(0);
        Check(status()==BridgeOk,"pose ready before target loss");
        before=calls(1);
        frame(11,2); event(3); diagnostics(&diag,sizeof(diag));
        Check(diag.completedDrainGeneration==11,"resize drain acknowledged");
        auto* largerLeft=Texture(device,32); auto* largerRight=Texture(device,32);
        frame(12,1); set(largerLeft,largerRight); event(1);
        Check(calls(1)==before,"old pose cannot submit the larger pair");
        event(0); event(1); diagnostics(&diag,sizeof(diag));
        Check(diag.status==BridgeOk && diag.completedSubmitGeneration==12 && diag.completedSubmitFrame==1 &&
              calls(1)==before+2,"fresh wait submits exactly one resized pair");
        frame(13,2); event(3);
        auto claim=Load<WaitPose>(dll,"ClaimNextPose");
        frame(14,1); set(left,right); event(0);
        auto waits=calls(0);
        before=calls(1);
        for(uint64_t n=1;n<=8;++n) {
            event(SubmitAndWaitForNextPose);
            diagnostics(&diag,sizeof(diag));
            Check(diag.status==BridgeOk && diag.completedSubmitGeneration==14 && diag.completedSubmitFrame==n &&
                  calls(0)==waits+n && calls(1)==before+2*n,"one wait and one pair per handoff");
            Check(claim(13,n+1,0)<0 && claim(14,n+2,0)<0 && claim(14,n+1,16)<0,"reject unrelated claims");
            Check(claim(14,n+1,0)==1 && waitPose(14,n+1,0) && claim(14,n+1,0)<0,"claim exact next pose once");
        }
        configure(1,0,1,0,104); event(SubmitAndWaitForNextPose);
        Check(status()==104 && calls(0)==waits+8 && claim(14,10,0)<0,"partial pair never starts another wait");
        configure(1,0,1,0,0); frame(14,10); event(0);
        configure(1,0,0,0,0); event(SubmitAndWaitForNextPose);
        Check(status()==BridgeOk && claim(14,11,0)==1 && status()==BridgeInvalidPose,"tracking loss belongs to next pose");
        before=calls(1); event(1); Check(calls(1)==before,"invalid handoff cannot submit");
        configure(1,0,1,0,0); frame(14,12); event(0);
        configure(1,101,1,0,0); event(SubmitAndWaitForNextPose);
        Check(status()==BridgeOk && claim(14,13,0)==1 && waitError()==101 && status()==101,"wait failure separate from submit");
        configure(1,0,1,0,0); frame(14,14); event(0); event(SubmitAndWaitForNextPose);
        set(largerLeft,largerRight); set(left,right);
        Check(claim(14,15,0)<0,"texture revision change invalidates even after pointer restoration");
        frame(14,16); event(0); event(SubmitAndWaitForNextPose); event(3);
        Check(claim(14,17,0)<0,"drain discards completed unclaimed pose");
        frame(15,1); set(left,right); event(0); block();
        bool pending=false;
        std::thread invalidate([&] {
            waitEntered=blocked(2000)!=0;
            pending=claim(15,2,1)==0;
            frame(16,1); unblock();
        });
        event(SubmitAndWaitForNextPose); invalidate.join(); event(3);
        Check(waitEntered && pending && claim(15,2,0)<0 && !waitPose(16,1,0),"blocked handoff yields mutex and cannot cross drain");
        frame(17,1); set(left,right); event(0); event(SubmitAndWaitForNextPose);
        before=calls(1); event(1);
        Check(calls(1)==before && status()==BridgeStaleFrame,"duplicate submit cannot consume an unclaimed pose");
        frame(17,3); event(0); event(SubmitAndWaitForNextPose);
        frame(17,4);
        Check(claim(17,4,0)<0,"ordinary frame advance cannot adopt a reserved pose");
        event(0); Check(status()==BridgeDuplicateFrame,"discarded handoff cannot be waited twice");
        frame(17,5); event(0); event(SubmitAndWaitForNextPose);
        Check(claim(17,6,0)==1,"resume handoff before mirror");
        waits=calls(0); event(1);
        Load<void (*)(const char*)>(dll,"RequestMirrorCapture")("mirror-test.bmp");
        event(2);
        Check(Load<int (*)()>(dll,"GetMirrorStatus")()==BridgeRuntimeUnavailable &&
              calls(0)==waits && claim(17,7,0)<0,"ordinary submit retains mirror identity without prefetch");
        event(3);
        largerLeft->Release(); largerRight->Release(); left->Release(); right->Release();
        std::thread wrongThread([&] { event(0); }); wrongThread.join(); Check(status()==BridgeWrongRenderThread,"wrong render thread rejected");
        context->ClearState(); context->Flush(); context->Release(); device->Release();
        FreeLibrary(dll); std::puts("PASS native external ABI: steady-state handoff, pose errors, invalid-to-valid reacquisition, invalid/null/replaced textures, generation/frame association, duplicate/partial pairs, concurrent update, COM ownership, empty/repeated drain, render thread, versioned diagnostics"); return 0;
    } catch(const std::exception& error) { std::fprintf(stderr,"FAIL: %s\n",error.what()); return 1; }
}
