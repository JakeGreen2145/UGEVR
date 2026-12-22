// Diagnostic simulated HMD. This does not represent physical headset tracking.
// Interface implementation follows Valve's simplehmd sample.
#include "openvr_driver.h"
#include "pose_path.h"
#include "broker_session_nonce.h"
#include <Windows.h>
#include <climits>
#include <cmath>
#include <cstring>
#include <fstream>
#include <sstream>
#include <string>
#include "test_hands.h"
#include "vsync_clock.h"

namespace {
static_assert(ugevr::test_hmd::kPropBrokerSessionNonceString >= vr::Prop_VendorSpecific_Reserved_Start &&
              ugevr::test_hmd::kPropBrokerSessionNonceString <= vr::Prop_VendorSpecific_Reserved_End,
              "Broker session nonce property key must stay in OpenVR vendor-specific reserved range.");
static_assert(ugevr::test_hmd::kPropBrokerServerPidInt32 >= vr::Prop_VendorSpecific_Reserved_Start &&
              ugevr::test_hmd::kPropBrokerServerPidInt32 <= vr::Prop_VendorSpecific_Reserved_End,
              "Broker server PID property key must stay in OpenVR vendor-specific reserved range.");
static_assert(static_cast<int32_t>(vr::VRSettingsError_None) == 0 &&
              static_cast<int32_t>(vr::VRSettingsError_UnsetSettingHasNoDefault) == 5,
              "OpenVR settings error codes must match broker_session_nonce.h constants.");
constexpr char kSerial[] = "unityvr-diagnostic-simulated-hmd-001";
constexpr double kPi = 3.14159265358979323846;
struct InputPose { double x=0, y=1.7, z=0, yaw=0, pitch=0, roll=0; bool motion=false; };
vr::HmdQuaternion_t Multiply(const vr::HmdQuaternion_t& a, const vr::HmdQuaternion_t& b) {
    return {a.w*b.w-a.x*b.x-a.y*b.y-a.z*b.z,
        a.w*b.x+a.x*b.w+a.y*b.z-a.z*b.y,
        a.w*b.y-a.x*b.z+a.y*b.w+a.z*b.x,
        a.w*b.z+a.x*b.y-a.y*b.x+a.z*b.w};
}
vr::HmdQuaternion_t Rotation(double yaw, double pitch, double roll) {
    const double factor = kPi/360.0;
    const vr::HmdQuaternion_t qy{std::cos(yaw*factor),0,std::sin(yaw*factor),0};
    const vr::HmdQuaternion_t qx{std::cos(pitch*factor),std::sin(pitch*factor),0,0};
    const vr::HmdQuaternion_t qz{std::cos(roll*factor),0,0,std::sin(roll*factor)};
    return Multiply(Multiply(qy,qx),qz);
}
struct DisplayProfile {
    uint32_t width, height, hz, ipdMm, cant;
    const char* model;
};
#include "profiles.h"
class SimulatedHmd final : public vr::ITrackedDeviceServerDriver, public vr::IVRDisplayComponent {
    uint32_t index_=vr::k_unTrackedDeviceIndexInvalid;
    InputPose input_;
    vr::DriverPose_t pose_{};
    ULONGLONG start_=0;
    std::string last_line_;
    std::wstring privatePose_;
    DisplayProfile display{1024,1024,90,64,0,"DIAGNOSTIC SIMULATED HMD"};
    ugevr::test_hmd::VsyncClock vsync_;
    static void PublishBrokerSessionIdentity(vr::CVRPropertyHelpers* props, vr::PropertyContainerHandle_t container) noexcept {
        if (!props) return;
        const auto nonceProp = static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerSessionNonceString);
        const auto pidProp = static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerServerPidInt32);
        const DWORD pid = GetCurrentProcessId();
        if (pid > 0 && pid <= static_cast<DWORD>(INT_MAX)) {
            if (props->SetInt32Property(container, pidProp, static_cast<int32_t>(pid)) != vr::TrackedProp_Success) {
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD failed to publish brokerServerPid property.");
            }
        } else {
            props->EraseProperty(container, pidProp);
            vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD left brokerServerPid property unset: invalid process ID.");
        }
        auto* settings = vr::VRSettings();
        if (!settings) {
            props->EraseProperty(container, nonceProp);
            vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD left brokerSessionNonce property unset: VRSettings unavailable.");
            return;
        }
        ugevr::test_hmd::BrokerSessionNonce nonce{};
        const auto state = ugevr::test_hmd::ReadBrokerSessionNonceFromSettings(
            [settings](const char* section, const char* key, char* buf, uint32_t len, int32_t* outErr) noexcept {
                vr::EVRSettingsError err = vr::VRSettingsError_None;
                settings->GetString(section, key, buf, len, &err);
                if (outErr) *outErr = static_cast<int32_t>(err);
            },
            nonce);
        if (state == ugevr::test_hmd::BrokerNonceSettingState::Valid) {
            if (props->SetStringProperty(container, nonceProp, nonce.text.data()) == vr::TrackedProp_Success) {
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD published brokerSessionNonce property.");
            } else {
                props->EraseProperty(container, nonceProp);
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD failed to publish brokerSessionNonce property.");
            }
        } else {
            props->EraseProperty(container, nonceProp);
            if (state == ugevr::test_hmd::BrokerNonceSettingState::Missing) {
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD left brokerSessionNonce property unset: setting is missing.");
            } else if (state == ugevr::test_hmd::BrokerNonceSettingState::Malformed) {
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD left brokerSessionNonce property unset: setting is malformed (expected 64 hex chars).");
            } else {
                vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD left brokerSessionNonce property unset: settings read failed.");
            }
        }
        ugevr::test_hmd::ScrubNonce(nonce);
    }
public:
    bool Configure(bool record) {
        privatePose_.clear();
        if (vr::VRSettings()->GetBool("driver_unityvrtest", "privatePoseCommand")) {
            wchar_t config[MAX_PATH]{};
            const auto length = GetEnvironmentVariableW(L"VR_CONFIG_PATH", config, MAX_PATH);
            if (length < 4 || length >= MAX_PATH || _wcsnicmp(config, LR"(X:\)", 3)) return false;
            privatePose_ = std::wstring(config) + LR"(\pose.txt)";
        }
        int slot=vr::VRSettings()->GetInt32("driver_unityvrtest","profileSlot");
        if((record && slot!=0) || slot<0 || slot>static_cast<int>(_countof(profiles))) return false;
        if(slot) display=profiles[slot-1];
        else if(vr::VRSettings()->GetBool("driver_unityvrtest","cantedEyes")) display.cant=5;
        return true;
    }
    vr::EVRInitError Activate(uint32_t index) override {
        index_=index; start_=GetTickCount64();
        const auto container=vr::VRProperties()->TrackedDeviceToPropertyContainer(index_);
        auto props=vr::VRProperties();
        props->SetStringProperty(container,vr::Prop_TrackingSystemName_String,"unityvrtest");
        props->SetStringProperty(container,vr::Prop_ModelNumber_String,display.model);
        props->SetStringProperty(container,vr::Prop_ManufacturerName_String,"Task diagnostic simulation");
        props->SetStringProperty(container,vr::Prop_SerialNumber_String,kSerial);
        props->SetBoolProperty(container,vr::Prop_WillDriftInYaw_Bool,false);
        props->SetBoolProperty(container,vr::Prop_DeviceIsWireless_Bool,false);
        props->SetBoolProperty(container,vr::Prop_ContainsProximitySensor_Bool,false);
        props->SetBoolProperty(container,vr::Prop_HasDisplayComponent_Bool,true);
        props->SetBoolProperty(container,vr::Prop_IsOnDesktop_Bool,false);
        props->SetBoolProperty(container,vr::Prop_DisplayDebugMode_Bool,true);
        props->SetFloatProperty(container,vr::Prop_UserIpdMeters_Float,display.ipdMm/1000.0f);
        props->SetFloatProperty(container,vr::Prop_DisplayFrequency_Float,static_cast<float>(display.hz));
        props->SetFloatProperty(container,vr::Prop_UserHeadToEyeDepthMeters_Float,0.0f);
        props->SetFloatProperty(container,vr::Prop_SecondsFromVsyncToPhotons_Float,0.0f);
        props->SetUint64Property(container,vr::Prop_CurrentUniverseId_Uint64,42);
        vr::HmdMatrix34_t left{},right{};
        for(int i=0;i<3;++i) { left.m[i][i]=1; right.m[i][i]=1; }
        left.m[0][3]=-(display.ipdMm/2000.0f); right.m[0][3]=(display.ipdMm/2000.0f);
        if(display.cant) {
            // OpenVR looks down -Z. Positive yaw turns the left eye outward.
            const float c=static_cast<float>(std::cos(display.cant*kPi/180));
            const float s=static_cast<float>(std::sin(display.cant*kPi/180));
            left.m[0][0]=left.m[2][2]=right.m[0][0]=right.m[2][2]=c;
            left.m[0][2]=right.m[2][0]=s;
            right.m[0][2]=left.m[2][0]=-s;
            vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD requested five degrees outward per eye.");
        }
        vr::VRServerDriverHost()->SetDisplayEyeToHead(index_,left,right);
        if(!vsync_.Start(display.hz,
            [](double offsetSeconds) {
                if(auto* host=vr::VRServerDriverHost()) host->VsyncEvent(offsetSeconds);
            },
            []() {
                auto* host=vr::VRServerDriverHost();
                return !host || host->IsExiting();
            })) {
            vsync_.Stop();
            index_=vr::k_unTrackedDeviceIndexInvalid;
            vr::VRDriverLog()->Log("DIAGNOSTIC SIMULATED HMD failed to start vsync clock.");
            return vr::VRInitError_Driver_Failed;
        }
        PublishBrokerSessionIdentity(props, container);
        vr::VRDriverLog()->Log(privatePose_.empty()
            ? "DIAGNOSTIC SIMULATED HMD activated. Pose file: " TEST_HMD_POSE_PATH
            : "DIAGNOSTIC SIMULATED HMD activated. Pose file: private VR_CONFIG_PATH pose.txt");
        RunFrame(false);
        return vr::VRInitError_None;
    }
    void Deactivate() override {
        if(index_!=vr::k_unTrackedDeviceIndexInvalid) {
            if(auto* props=vr::VRProperties()) {
                const auto container=props->TrackedDeviceToPropertyContainer(index_);
                props->EraseProperty(container,static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerSessionNonceString));
                props->EraseProperty(container,static_cast<vr::ETrackedDeviceProperty>(ugevr::test_hmd::kPropBrokerServerPidInt32));
            }
        }
        vsync_.Stop();
        index_=vr::k_unTrackedDeviceIndexInvalid;
    }
    void EnterStandby() override {}
    void* GetComponent(const char* name) override {
        return name && std::strcmp(name,vr::IVRDisplayComponent_Version)==0 ? static_cast<vr::IVRDisplayComponent*>(this):nullptr;
    }
    void DebugRequest(const char*,char* response,uint32_t size) override { if(response && size) response[0]=0; }
    vr::DriverPose_t GetPose() override { return pose_; }
    void RunFrame(bool trackingLost) {
        if(index_==vr::k_unTrackedDeviceIndexInvalid) return;
        std::ifstream file;
        if (privatePose_.empty()) file.open(TEST_HMD_POSE_PATH);
        else file.open(privatePose_.c_str());
        std::string line;
        if(std::getline(file,line) && line!=last_line_) {
            std::istringstream stream(line);
            InputPose candidate;
            if(line.rfind("motion ",0)==0) { candidate.motion=true; stream.str(line.substr(7)); }
            if(stream>>candidate.x>>candidate.y>>candidate.z>>candidate.yaw>>candidate.pitch>>candidate.roll) {
                if(std::isfinite(candidate.x)&&std::isfinite(candidate.y)&&std::isfinite(candidate.z)&&
                   std::isfinite(candidate.yaw)&&std::isfinite(candidate.pitch)&&std::isfinite(candidate.roll)) {
                    input_=candidate; last_line_=line;
                    const std::string log="Simulated runtime pose input: "+line;
                    vr::VRDriverLog()->Log(log.c_str());
                }
            }
        }
        InputPose value=input_;
        if(value.motion) {
            const double t=(GetTickCount64()-start_)*0.001;
            value.x+=0.20*std::sin(t); value.y+=0.10*std::sin(t*0.7); value.z+=0.15*std::sin(t*0.5);
            value.yaw+=20*std::sin(t*0.6); value.pitch+=10*std::sin(t*0.4); value.roll+=5*std::sin(t*0.3);
        }
        pose_={};
        pose_.qWorldFromDriverRotation.w=1; pose_.qDriverFromHeadRotation.w=1;
        pose_.qRotation=Rotation(value.yaw,value.pitch,value.roll);
        pose_.vecPosition[0]=value.x; pose_.vecPosition[1]=value.y; pose_.vecPosition[2]=value.z;
        pose_.poseIsValid=!trackingLost; pose_.deviceIsConnected=true;
        pose_.result=trackingLost?vr::TrackingResult_Running_OutOfRange:vr::TrackingResult_Running_OK;
        pose_.shouldApplyHeadModel=false;
        vr::VRServerDriverHost()->TrackedDevicePoseUpdated(index_,pose_,sizeof(pose_));
    }
    void GetWindowBounds(int32_t* x,int32_t* y,uint32_t* w,uint32_t* h) override { *x=0; *y=0; *w=2*display.width; *h=display.height; }
    bool IsDisplayOnDesktop() override { return true; }
    bool IsDisplayRealDisplay() override { return false; }
    void GetRecommendedRenderTargetSize(uint32_t* w,uint32_t* h) override { *w=display.width; *h=display.height; }
    void GetEyeOutputViewport(vr::EVREye eye,uint32_t* x,uint32_t* y,uint32_t* w,uint32_t* h) override {
        *x=eye==vr::Eye_Left ? 0:display.width; *y=0; *w=display.width; *h=display.height;
    }
    void GetProjectionRaw(vr::EVREye,float* l,float* r,float* t,float* b) override { *l=-1; *r=1; *t=-1; *b=1; }
    vr::DistortionCoordinates_t ComputeDistortion(vr::EVREye,float u,float v) override {
        vr::DistortionCoordinates_t d{};
        d.rfRed[0]=d.rfGreen[0]=d.rfBlue[0]=u; d.rfRed[1]=d.rfGreen[1]=d.rfBlue[1]=v;
        return d;
    }
    bool ComputeInverseDistortion(vr::HmdVector2_t* result,vr::EVREye,uint32_t,float u,float v) override {
        result->v[0]=u; result->v[1]=v; return true;
    }
};
class Provider final : public vr::IServerTrackedDeviceProvider {
    SimulatedHmd hmd_;
    HandHaptics haptics_;
    DiagnosticHand left_{haptics_,false},right_{haptics_,true};
    std::wstring handsPath_;
    std::wstring lossRequest_;
    bool testPause_=false;
    ULONGLONG lostUntil_=0;
public:
    vr::EVRInitError Init(vr::IVRDriverContext* context) override {
        VR_INIT_SERVER_DRIVER_CONTEXT(context);
        vr::VRDriverLog()->Log("Loading diagnostic simulated HMD driver, no physical hardware.");
        // Named profile fingerprints cover only the original input bindings.
        const bool record=vr::VRSettings()->GetBool("driver_unityvrtest","recordHandHaptics");
        const bool hands=vr::VRSettings()->GetBool("driver_unityvrtest","simulateHands");
        if((record && !hands) || !hmd_.Configure(record))
            return vr::VRInitError_Driver_Unknown;
        auto host=vr::VRServerDriverHost();
        if(!host->TrackedDeviceAdded(kSerial,vr::TrackedDeviceClass_HMD,&hmd_)) return vr::VRInitError_Driver_Unknown;
        if(hands) {
            wchar_t config[MAX_PATH]{};
            auto length=GetEnvironmentVariableW(L"VR_CONFIG_PATH",config,MAX_PATH);
            if(!length || length>=MAX_PATH) return vr::VRInitError_Driver_Unknown;
            handsPath_=std::wstring(config)+L"\\hands.txt";
            if(vr::VRSettings()->GetBool("driver_unityvrtest","testTrackingLoss"))
                lossRequest_=std::wstring(config)+L"\\tracking-loss.once";
            testPause_=vr::VRSettings()->GetBool("driver_unityvrtest","testTrackingPause");
            haptics_.Start(record);
            for(auto hand:{&left_,&right_})
                if(!host->TrackedDeviceAdded(hand->Serial(),vr::TrackedDeviceClass_Controller,hand))
                    return vr::VRInitError_Driver_Unknown;
        }
        return vr::VRInitError_None;
    }
    void Cleanup() override {
        lossRequest_.clear(); lostUntil_=0;
        handsPath_.clear(); left_.Deactivate(); right_.Deactivate();
        if(haptics_.Enabled()) haptics_.Finish(*vr::VRDriverLog());
        hmd_.Deactivate(); VR_CLEANUP_SERVER_DRIVER_CONTEXT();
    }
    const char* const* GetInterfaceVersions() override { return vr::k_InterfaceVersions; }
    void RunFrame() override {
        // One bounded dropout per isolated runtime. Keep controller poses live.
        if(!lossRequest_.empty() && GetFileAttributesW(lossRequest_.c_str())!=INVALID_FILE_ATTRIBUTES) {
            lostUntil_=GetTickCount64()+(testPause_?6500:1200);
            lossRequest_.clear();
        }
        hmd_.RunFrame(lostUntil_!=0 && GetTickCount64()<lostUntil_);
        if(!handsPath_.empty()) {
            const auto state=ReadHands(handsPath_);
            left_.Update(state); right_.Update(state);
            if(haptics_.Enabled()) haptics_.Poll(*vr::VRServerDriverHost(),*vr::VRDriverLog(),GetTickCount64);
        }
    }
    bool ShouldBlockStandbyMode() override { return false; }
    void EnterStandby() override {}
    void LeaveStandby() override {}
};
Provider provider;
}
extern "C" __declspec(dllexport) void* HmdDriverFactory(const char* name,int* error) {
    if(name && std::strcmp(name,vr::IServerTrackedDeviceProvider_Version)==0) {
        if(error) *error=vr::VRInitError_None;
        return &provider;
    }
    if(error) *error=vr::VRInitError_Init_InterfaceNotFound;
    return nullptr;
}
