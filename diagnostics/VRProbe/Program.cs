using System;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Valve.VR;

bool windowWorker = args.Length > 0 && args[0] == "--controller-window-worker";
if (windowWorker) args = args[1..];
ProbeOptions options;
try { options = ProbeOptions.Parse(args); }
catch (ArgumentException error) {
    Console.WriteLine(JsonSerializer.Serialize(new { error = error.Message }));
    Environment.ExitCode = 2;
    return;
}

if (windowWorker && !options.ControllerWindow) {
    Environment.ExitCode = 2;
    return;
}
if (options.ControllerWindow && !windowWorker) {
    Environment.ExitCode = await WindowSupervisor.Run(WindowSupervisor.WorkerStart(args), Console.Out, Console.Error, TimeSpan.FromSeconds(WindowSupervisor.WholeDeadlineSeconds));
    return;
}
var windowClock = options.ControllerWindow ? new WindowClock() : null;
var identity = options.ControllerWindow ? new ProcessIdentity() : null;
if (options.ControllerWindow && identity.StartUtcTicks(options.ExpectedScenePid.Value) != options.ExpectedProcessStartUtcTicks) {
    Console.WriteLine(JsonSerializer.Serialize(new { type = "rejected", status = "process_identity_mismatch", inputReceipt = "unknown", gateEligible = false }));
    Environment.ExitCode = 3;
    return;
}

var initError = EVRInitError.None;
var vr = OpenVR.Init(ref initError, EVRApplicationType.VRApplication_Background);
if (vr == null || initError != EVRInitError.None) {
    Console.WriteLine(JsonSerializer.Serialize(new { initError = initError.ToString() }));
    Environment.Exit(1);
}
int windowSamples = 0;
try {
    if (options.ControllerWindow) {
        Console.WriteLine(JsonSerializer.Serialize(new { type = "begin", timestamp = DateTime.UtcNow, elapsedSeconds = windowClock.ElapsedSeconds,
            durationSeconds = ControllerWindow.Duration(options.ShortPulse), maximumSamples = ControllerWindow.MaximumSamples,
            expectedScenePid = options.ExpectedScenePid.Value, expectedProcessStartUtcTicks = options.ExpectedProcessStartUtcTicks.Value,
            observerProcessId = Environment.ProcessId, inputReceipt = "unknown", gateEligible = false }));
        Console.Out.Flush();
        windowSamples = ControllerWindow.Run(new OpenVrControllerReadback(vr, OpenVR.Compositor), identity, windowClock,
            options.ExpectedScenePid.Value, options.ExpectedProcessStartUtcTicks.Value,
            sample => { Console.WriteLine(JsonSerializer.Serialize(sample, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })); Console.Out.Flush(); }, options.HeadPose, options.ShortPulse);
    }
    else {
    if (options.Controllers) {
        var snapshot = ControllerProbe.CaptureOneShot(new OpenVrControllerReadback(vr, OpenVR.Compositor),
            options.ExpectedScenePid.Value, new WindowClock());
        Console.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Environment.ExitCode = snapshot.Status == "observed" ? 0 : 3;
        return;
    }
    string Property(ETrackedDeviceProperty property, uint device = 0) {
        var value = new StringBuilder(256); var error = ETrackedPropertyError.TrackedProp_Success;
        vr.GetStringTrackedDeviceProperty(device, property, value, 256, ref error);
        return value.ToString();
    }
    // Keep one background connection for a stationary window. Repeated OpenVR
    // initialization and shutdown would perturb the intervals under observation.
    int countSamples = options.TimingWindow ? 15 : 1;
    for (int i = 0; i < countSamples; ++i) {
        if (i != 0) System.Threading.Thread.Sleep(500);
        Console.WriteLine(ReadSnapshot());
    }

    string ReadSnapshot() {
        var poses = new TrackedDevicePose_t[OpenVR.k_unMaxTrackedDeviceCount];
        vr.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0, poses);
        var p = poses[0]; var m = p.mDeviceToAbsoluteTracking;
        uint width=0, height=0; vr.GetRecommendedRenderTargetSize(ref width, ref height);
        var eyeL = vr.GetEyeToHeadTransform(EVREye.Eye_Left);
        var eyeR = vr.GetEyeToHeadTransform(EVREye.Eye_Right);
        float[] Matrix(HmdMatrix34_t value) => new[]{value.m0,value.m1,value.m2,value.m3,value.m4,value.m5,value.m6,value.m7,value.m8,value.m9,value.m10,value.m11};
        float[] ProjectionMatrix(HmdMatrix44_t value) => new[]{value.m0,value.m1,value.m2,value.m3,value.m4,value.m5,value.m6,value.m7,value.m8,value.m9,value.m10,value.m11,value.m12,value.m13,value.m14,value.m15};
        object Projection(EVREye eye) {
            float left=0,right=0,top=0,bottom=0;
            vr.GetProjectionRaw(eye,ref left,ref right,ref top,ref bottom);
            // These normalized near-plane bounds match Injector.Projection's Unity
            // Frustum(left*n,right*n,top*n,bottom*n,n,f) call. OpenVR's raw
            // top/bottom names are reversed; the values already describe -Y/+Y.
            // Actual clipping
            // and applied matrices are recorded by opt-in injector diagnostics.
            return new {eye=eye.ToString(),left,right,top,bottom,
                unityFrustumAtUnitNear=new[]{left,right,top,bottom},
                runtimeMatrixAtNear1Far2500=ProjectionMatrix(vr.GetProjectionMatrix(eye,1,2500)),
                convention="OpenVR tangents; Unity frustum ordered left,right,bottom,top at near=1"};
        }
        var compositor = OpenVR.Compositor;
        var timing = new Compositor_FrameTiming(); timing.m_nSize = (uint)Marshal.SizeOf(typeof(Compositor_FrameTiming));
        bool timingValid = compositor != null && compositor.GetFrameTiming(ref timing, 0);
        // Keep the original latest sample independent from the historical read.
        object[] timingHistory = null;
        if (options.TimingHistory && compositor != null) {
            var frames = new Compositor_FrameTiming[64];
            frames[0].m_nSize = timing.m_nSize;
            uint count = compositor.GetFrameTimings(frames);
            if (count > frames.Length) throw new InvalidOperationException("Invalid timing history length");
            timingHistory = new object[count];
            for (int i = 0; i < count; ++i) {
                var f = frames[i];
                timingHistory[i] = new {
                    f.m_nFrameIndex, f.m_nNumFramePresents, f.m_nNumDroppedFrames, f.m_nNumMisPresented,
                    f.m_flTotalRenderGpuMs, f.m_flClientFrameIntervalMs, f.m_flPreSubmitGpuMs,
                    f.m_flPostSubmitGpuMs, f.m_flCompositorRenderGpuMs,
                    f.m_flSystemTimeInSeconds, f.m_flWaitGetPosesCalledMs, f.m_flNewPosesReadyMs,
                    f.m_flNewFrameReadyMs, f.m_flSubmitFrameMs, f.m_nReprojectionFlags
                };
            }
        }
        uint[] Viewport(EVREye eye) {
            uint x=0,y=0,w=0,h=0;
            OpenVR.ExtendedDisplay?.GetEyeOutputViewport(eye,ref x,ref y,ref w,ref h);
            return new[]{x,y,w,h};
        }
        string Controller(ETrackedControllerRole role) {
            var device = vr.GetTrackedDeviceIndexForControllerRole(role);
            return device < poses.Length && poses[device].bDeviceIsConnected
                ? Property(ETrackedDeviceProperty.Prop_ControllerType_String, device) : "";
        }
        object Layout(ETrackedControllerRole role) {
            var device = vr.GetTrackedDeviceIndexForControllerRole(role);
            if (device >= poses.Length || !poses[device].bDeviceIsConnected) return null;
            int Axis(ETrackedDeviceProperty key) {
                var status = ETrackedPropertyError.TrackedProp_Success;
                int value = vr.GetInt32TrackedDeviceProperty(device, key, ref status);
                return status == ETrackedPropertyError.TrackedProp_Success ? value : -1;
            }
            return new {
                model = Property(ETrackedDeviceProperty.Prop_ModelNumber_String, device),
                axes = new[]{Axis(ETrackedDeviceProperty.Prop_Axis0Type_Int32),
                             Axis(ETrackedDeviceProperty.Prop_Axis1Type_Int32),
                             Axis(ETrackedDeviceProperty.Prop_Axis2Type_Int32)}
            };
        }
        var error = ETrackedPropertyError.TrackedProp_Success;
        var refreshHz = vr.GetFloatTrackedDeviceProperty(0, ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref error);
        var fade = compositor?.GetCurrentFadeColor(false);
        return JsonSerializer.Serialize(new {
            timestamp = DateTime.UtcNow, serial = Property(ETrackedDeviceProperty.Prop_SerialNumber_String),
            model = Property(ETrackedDeviceProperty.Prop_ModelNumber_String), valid=p.bPoseIsValid,
            connected=p.bDeviceIsConnected, trackingResult=p.eTrackingResult.ToString(),
            viewports = new[]{Viewport(EVREye.Eye_Left),Viewport(EVREye.Eye_Right)},
            controllerLayout = new[]{Layout(ETrackedControllerRole.LeftHand), Layout(ETrackedControllerRole.RightHand)},
            refreshHz, hands = new[]{Controller(ETrackedControllerRole.LeftHand),Controller(ETrackedControllerRole.RightHand)},
            width, height, eyeOffsetX=new[]{eyeL.m3,eyeR.m3},
            eyeToHead = new[]{Matrix(eyeL),Matrix(eyeR)},
            projectionRaw=new[]{Projection(EVREye.Eye_Left),Projection(EVREye.Eye_Right)},
            focusProcess=compositor?.GetCurrentSceneFocusProcess(), lastRenderer=compositor?.GetLastFrameRenderer(),
            canRender=compositor?.CanRenderScene(), fullscreen=compositor?.IsFullscreen(),
            gridAlpha=compositor?.GetCurrentGridAlpha(), fade=fade.HasValue ? new[]{fade.Value.r,fade.Value.g,fade.Value.b,fade.Value.a} : null,
            timingValid, timingHistory, timing = new { timing.m_nFrameIndex,timing.m_nNumFramePresents,timing.m_nNumDroppedFrames,timing.m_nNumMisPresented,timing.m_flTotalRenderGpuMs,timing.m_flClientFrameIntervalMs },
            transform = new[]{m.m0,m.m1,m.m2,m.m3,m.m4,m.m5,m.m6,m.m7,m.m8,m.m9,m.m10,m.m11}
        });
    }
    }
} finally { OpenVR.Shutdown(); }
if (options.ControllerWindow) {
    Console.WriteLine(JsonSerializer.Serialize(new { type = "end", samples = windowSamples, elapsedSeconds = windowClock.ElapsedSeconds,
        shutdownConfirmed = true, inputReceipt = "unknown", gateEligible = false }));
}
