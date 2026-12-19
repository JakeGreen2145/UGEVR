#pragma once
#include "hand_haptics.h"

namespace {
struct HandCommand {
    float lx=0,ly=0,rx=0,ry=0,trigger=0,leftTrigger=0;
    int a=0,b=0,leftA=0;
};

// One short lease for both hands. Never latch the last readable command.
HandCommand ReadHands(const std::wstring& path) {
    std::ifstream file(path.c_str());
    if(!file) return {};
    char line[192]{};
    if(!file.getline(line,sizeof(line)) || file.peek()!=EOF) return {};
    std::istringstream input(line);
    HandCommand c;
    unsigned long long start=0;
    unsigned duration=0;
    if(!(input>>start>>duration>>c.lx>>c.ly>>c.rx>>c.ry>>c.trigger>>c.a>>c.b)) return {};
    input>>std::ws;
    if(!input.eof()) {
        if(!(input>>c.leftTrigger)) return {};
        input>>std::ws;
    }
    if(!input.eof()) {
        if(!(input>>c.leftA)) return {};
        input>>std::ws;
    }
    auto now=GetTickCount64();
    if(!input.eof() || start>now || duration>2000 || now-start>=duration) return {};
    for(float v:{c.lx,c.ly,c.rx,c.ry,c.trigger,c.leftTrigger})
        if(!std::isfinite(v) || std::abs(v)>1) return {};
    if(c.leftA<0 || c.leftA>1 || c.leftTrigger<0 || c.trigger<0 || c.a<0 || c.a>1 || c.b<0 || c.b>1) return {};
    return c;
}

class DiagnosticHand final : public vr::ITrackedDeviceServerDriver {
    HandHaptics& haptics_;
    bool right_;
    uint32_t index_=vr::k_unTrackedDeviceIndexInvalid;
    vr::VRInputComponentHandle_t x_{},y_{},trigger_{},a_{},b_{};
public:
    DiagnosticHand(HandHaptics& haptics,bool right):haptics_(haptics),right_(right) {}
    const char* Serial() const { return right_?"unityvr-diagnostic-right":"unityvr-diagnostic-left"; }
    vr::EVRInitError Activate(uint32_t index) override {
        haptics_.Retire(right_);
        auto props=vr::VRProperties();
        auto container=props->TrackedDeviceToPropertyContainer(index);
        props->SetStringProperty(container,vr::Prop_TrackingSystemName_String,"unityvrtest");
        props->SetStringProperty(container,vr::Prop_SerialNumber_String,Serial());
        // Only the model and axis declarations mirror the application-facing
        // compatibility layout. Keep diagnostic serials and driver identity.
        const bool observed=vr::VRSettings()->GetBool("driver_unityvrtest","observedLayout");
        const char* model=observed
            ? (right_?"Oculus Quest2 (Right Controller)":"Oculus Quest2 (Left Controller)")
            : (right_?"DIAGNOSTIC SIMULATED RIGHT":"DIAGNOSTIC SIMULATED LEFT");
        props->SetStringProperty(container,vr::Prop_ModelNumber_String,model);
        props->SetStringProperty(container,vr::Prop_ControllerType_String,"unityvrtest");
        props->SetStringProperty(container,vr::Prop_InputProfilePath_String,haptics_.Enabled()
            ? "{unityvrtest}/input/haptic_profile.json" : "{unityvrtest}/input/unityvrtest_profile.json");
        props->SetInt32Property(container,vr::Prop_ControllerRoleHint_Int32,right_?vr::TrackedControllerRole_RightHand:vr::TrackedControllerRole_LeftHand);
        props->SetInt32Property(container,vr::Prop_Axis0Type_Int32,vr::k_eControllerAxis_Joystick);
        props->SetInt32Property(container,vr::Prop_Axis1Type_Int32,vr::k_eControllerAxis_Trigger);
        props->SetInt32Property(container,vr::Prop_Axis2Type_Int32,observed?vr::k_eControllerAxis_Trigger:vr::k_eControllerAxis_None);
        props->SetInt32Property(container,vr::Prop_Axis3Type_Int32,vr::k_eControllerAxis_None);
        props->SetInt32Property(container,vr::Prop_Axis4Type_Int32,vr::k_eControllerAxis_None);
        props->SetUint64Property(container,vr::Prop_CurrentUniverseId_Uint64,42);
        auto input=vr::VRDriverInput();
        auto scalar=[&](const char* name,vr::VRInputComponentHandle_t& handle,vr::EVRScalarUnits units){
            return input->CreateScalarComponent(container,name,&handle,vr::VRScalarType_Absolute,units)==vr::VRInputError_None;
        };
        if(!scalar("/input/thumbstick/x",x_,vr::VRScalarUnits_NormalizedTwoSided) ||
           !scalar("/input/thumbstick/y",y_,vr::VRScalarUnits_NormalizedTwoSided) ||
           !scalar("/input/trigger/value",trigger_,vr::VRScalarUnits_NormalizedOneSided) ||
           input->CreateBooleanComponent(container,"/input/a/click",&a_)!=vr::VRInputError_None ||
           (right_ && input->CreateBooleanComponent(container,"/input/b/click",&b_)!=vr::VRInputError_None))
            return vr::VRInitError_Driver_Unknown;
        if(haptics_.Enabled()) haptics_.Bind(right_,index,container,*input,*vr::VRDriverLog());
        index_=index;
        vr::VRDriverLog()->Log(Serial());
        Update({});
        return vr::VRInitError_None;
    }
    void Deactivate() override {haptics_.Retire(right_); index_=vr::k_unTrackedDeviceIndexInvalid;}
    void EnterStandby() override {}
    void* GetComponent(const char*) override {return nullptr;}
    void DebugRequest(const char*,char* response,uint32_t size) override {if(response && size) response[0]=0;}
    vr::DriverPose_t GetPose() override {
        vr::DriverPose_t pose{};
        pose.qWorldFromDriverRotation.w=pose.qDriverFromHeadRotation.w=pose.qRotation.w=1;
        pose.vecPosition[0]=right_?.25:-.25;
        pose.vecPosition[1]=1.25;
        pose.vecPosition[2]=-.4;
        pose.poseIsValid=pose.deviceIsConnected=true;
        pose.result=vr::TrackingResult_Running_OK;
        return pose;
    }
    void Update(const HandCommand& command) {
        if(index_==vr::k_unTrackedDeviceIndexInvalid) return;
        auto input=vr::VRDriverInput();
        input->UpdateScalarComponent(x_,right_?command.rx:command.lx,0);
        input->UpdateScalarComponent(y_,right_?command.ry:command.ly,0);
        input->UpdateScalarComponent(trigger_,right_?command.trigger:command.leftTrigger,0);
        input->UpdateBooleanComponent(a_,right_?command.a!=0:command.leftA!=0,0);
        if(right_) {
            input->UpdateBooleanComponent(b_,command.b!=0,0);
        }
        auto pose=GetPose();
        vr::VRServerDriverHost()->TrackedDevicePoseUpdated(index_,pose,sizeof(pose));
    }
};
}
