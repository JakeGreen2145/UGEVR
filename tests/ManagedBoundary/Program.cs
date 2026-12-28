using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Ugevr;
using UnityEngine;

class Program
{
    static int checks;
    static void Assert(bool value,string message) { if (!value) throw new Exception(message); ++checks; }
    static void Near(double actual,double expected,string message) { Assert(Math.Abs(actual-expected)<1e-8,message+": actual="+actual+", expected="+expected); }
    static Orientation XRotation(double degrees) { double angle=degrees*Math.PI/360; return new Orientation(Math.Sin(angle),0,0,Math.Cos(angle)); }
    static RigidPose Rigid(Position position,Orientation rotation) { return new RigidPose(position,rotation); }
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--calibration-producer")
        {
            CalibrationProducer.Run();
            return;
        }
        if (args.Length == 1 && args[0] == "--eye-controls")
        {
            ProjectionChecks();
            Console.WriteLine("Eye projection and clip checks passed: "+checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--session-checks")
        {
            var timer = Stopwatch.StartNew();
            SessionChecks();
            Console.WriteLine($"Session checks passed in {timer.ElapsedMilliseconds} ms ({checks} assertions)");
            return;
        }
        if (args.Length == 1 && args[0] == "--taa-history")
        {
            var timer = Stopwatch.StartNew();
            TaaHistoryChecks.Run(Assert);
            Console.WriteLine($"TAA history passed in {timer.ElapsedMilliseconds} ms ({checks} assertions)");
            return;
        }
        if (args.Length == 1 && args[0] == "--eye-jitter")
        {
            EyeJitterChecks.Run(Assert);
            Console.WriteLine("Eye jitter checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--eye-culling")
        {
            EyeCullingChecks.Run(Assert);
            Console.WriteLine("Eye culling checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--srp-coordinator")
        {
            SrpCoordinatorRuntimeHostChecks.Run(Assert);
            SrpVolumePostFxChecks.Run(Assert);
            SrpLightFingerprintAndShadowSinkChecks.Run(Assert);
            SrpBuiltInAndRendererFeatureChecks.Run(Assert);
            SrpCoordinatorDiagnosticsChecks.Run(Assert);
            SrpCombinedPostFxRescanChecks.Run(Assert);
            SrpHdrpFrameSettingsChecks.Run(Assert);
            SrpLegacyPostProcessChecks.Run(Assert);
            SrpShadowMapHandoffChecks.Run(Assert);
            SrpRightEyeCullConsumerChecks.Run(Assert);
            SrpEyeTargetParityChecks.Run(Assert);
            SrpCameraStackClassifierChecks.Run(Assert);
            SrpDynamicResolutionGuardChecks.Run(Assert);
            SrpRenderScaleAndViewportGuardChecks.Run(Assert);
            SrpStereoProjectionParityGuardChecks.Run(Assert);
            SrpShaderKeywordAndGlobalStateGuardChecks.Run(Assert);
            SrpStereoQualityPresetControllerChecks.Run(Assert);
            SrpStereoFoveationPolicyAdapterChecks.Run(Assert);
            SrpVrsFoveationPolicyBridgeChecks.Run(Assert);
            SrpVrsPolicyWiringChecks.Run(Assert);
            SrpStereoDynamicResolutionAdapterChecks.Run(Assert);
            Console.WriteLine("SRP coordinator, volume, light/shadow, Built-in, renderer-feature, HDRP FrameSettings, PPv2, shadow-handoff, right-eye cull, eye-target parity, camera-stack, dynres-guard & diagnostics checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--eye-target-recovery")
        {
            EyeTargetRecoveryChecks.Run(Assert);
            Console.WriteLine("Eye target recovery checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--movement")
        {
            GamepadBindingChecks.CheckMovement(Assert);
            RewiredFiveChecks.CheckMovement(Assert);
            RewiredFiveChecks.Run(Assert);
            Console.WriteLine("Movement and paired Rewired checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--gamepad")
        {
            OwnedGamepadChecks.Run(Assert);
            DualGamepadChecks.Run(Assert);
            GamepadBindingChecks.Run(Assert);
            Console.WriteLine("Gamepad checks passed: " + checks);
            return;
        }
        if (args.Length>=1 && args.Length<=2 && args[0]=="--cooperative-hud-input")
        {
            CooperativeHudConfirmChecks.Run(Assert,args.Length==2?args[1]:null);
            Console.WriteLine("Cooperative HUD input checks passed: " + checks);
            return;
        }
        if (args.Length>=1 && args.Length<=2 && args[0]=="--cooperative-hud-recovery")
        {
            CooperativeHudFrameChecks.Run(Assert,args.Length==2?args[1]:null);
            Console.WriteLine("Cooperative HUD recovery checks passed: " + checks);
            return;
        }
        if (args.Length>=1 && args.Length<=2 && args[0]=="--cooperative-imgui")
        {
            CooperativeImguiChecks.Run(Assert,args.Length==2?args[1]:null);
            Console.WriteLine("Cooperative IMGUI checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--world-canvas-isolation")
        {
            WorldCanvasIsolationChecks.Run(Assert);
            Console.WriteLine("World Canvas isolation checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--screen-camera-hud")
        {
            ScreenCameraHudChecks.Run(Assert);
            Console.WriteLine("Screen-camera HUD checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--overlay-presentation")
        {
            OverlayPresentationChecks.Run(Assert);
            Console.WriteLine("Overlay presentation checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--camera-lifetime")
        {
            CameraLifetimeChecks.Run(Assert);
            DesktopRenderSuppressionChecks.Run(Assert);
            BaseMotionChecks();
            GamepadBindingChecks.Run(Assert);
            Console.WriteLine("Camera lifetime checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--engine-callbacks")
        {
            EngineCallbackChecks.Run(Assert);
            Console.WriteLine("Engine callback checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--replay-tracking")
        {
            TrackingReplay.Run();
            return;
        }
        if (args.Length == 1 && args[0] == "--overlay-pair")
        {
            OverlayPairPreparationChecks.Run(Assert);
            Console.WriteLine("Overlay pair checks passed: " + checks);
            return;
        }
        if (args.Length == 1 && args[0] == "--display-transitions")
        {
            FlatDisplayChecks.Run(Assert);
            Console.WriteLine("Display transition checks passed: " + checks);
            return;
        }
        if (args.Length>0 && args[0]=="producer") { Produce(args[1],Convert.FromBase64String(args[2])); return; }
        if (args.Length>0 && args[0]=="lock-status") { LockStatus(args[1],args[2]); return; }
        if (args.Length == 1 && args[0] == "--replay-eyes")
        {
            var timer = Stopwatch.StartNew();
            string failure = null;
            try { EyePositionChecks.Replay(Assert); }
            catch (Exception error) { failure = error.Message; Environment.ExitCode = 1; }
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
                scenario = "outer-eye-replay", passed = failure == null, checks,
                elapsedMs = timer.Elapsed.TotalMilliseconds, failure
            }));
            return;
        }
        var suite = Stopwatch.StartNew();
        FlatDisplayChecks.Run(Assert);
        EngineCallbackChecks.Run(Assert);
        EyeTargetRecoveryChecks.Run(Assert);
        FrameTimeChecks.Run(Assert);
        CameraLifetimeChecks.Run(Assert);
        DesktopRenderSuppressionChecks.Run(Assert);
        BaseMotionChecks();
        EyeCullingChecks.Run(Assert);
        SrpCoordinatorRuntimeHostChecks.Run(Assert);
        SrpVolumePostFxChecks.Run(Assert);
        SrpLightFingerprintAndShadowSinkChecks.Run(Assert);
        SrpBuiltInAndRendererFeatureChecks.Run(Assert);
        SrpCoordinatorDiagnosticsChecks.Run(Assert);
        SrpCombinedPostFxRescanChecks.Run(Assert);
        SrpHdrpFrameSettingsChecks.Run(Assert);
        SrpLegacyPostProcessChecks.Run(Assert);
        SrpShadowMapHandoffChecks.Run(Assert);
        SrpRightEyeCullConsumerChecks.Run(Assert);
        SrpEyeTargetParityChecks.Run(Assert);
        SrpCameraStackClassifierChecks.Run(Assert);
        SrpOverlayStackStereoCoordinatorChecks.Run(Assert);
        SrpDynamicResolutionGuardChecks.Run(Assert);
        SrpMsaaAndHdrTargetGuardChecks.Run(Assert);
        SrpSinglePassStereoCapabilityDetectorChecks.Run(Assert);
        SrpStereoDiagnosticTelemetryExporterChecks.Run(Assert);
        SrpPostFxStereoSafetyGuardChecks.Run(Assert);
        SrpRenderScaleAndViewportGuardChecks.Run(Assert);
        SrpStereoProjectionParityGuardChecks.Run(Assert);
        SrpShaderKeywordAndGlobalStateGuardChecks.Run(Assert);
        SrpStereoQualityPresetControllerChecks.Run(Assert);
        SrpStereoFoveationPolicyAdapterChecks.Run(Assert);
        SrpVrsFoveationPolicyBridgeChecks.Run(Assert);
        SrpVrsPolicyWiringChecks.Run(Assert);
        SrpStereoDynamicResolutionAdapterChecks.Run(Assert);
        NativeInputCoordinatorBridgeChecks.Run(Assert);
        NativeInputRuntimeHostChecks.Run(Assert);
        NativeInputOpenXrSourceChecks.Run(Assert);
        NativeInputV5SourceChecks.Run(Assert);
        NativeInputHapticsRouterChecks.Run(Assert);
        NativeInputHapticsSinkChecks.Run(Assert);
        NativeInputSixDofPoseProviderChecks.Run(Assert);
        NativeInputRuntimeHostSixDofChecks.Run(Assert);
        NativeInputHapticsWiringChecks.Run(Assert);
        NativeInputSixDofWiringChecks.Run(Assert);
        NativeInputWeaponMountControllerChecks.Run(Assert);
        NativeInputTwoHandedAimSolverChecks.Run(Assert);
        NativeInputRuntimeHostWeaponMountChecks.Run(Assert);
        NativeInputWeaponMountWiringChecks.Run(Assert);
        NativeInputHeightCalibratorChecks.Run(Assert);
        NativeInputLocomotionComfortControllerChecks.Run(Assert);
        NativeInputRuntimeHostHeightCalibrationChecks.Run(Assert);
        NativeInputHeightCalibrationWiringChecks.Run(Assert);
        NativeInputRuntimeHostComfortChecks.Run(Assert);
        NativeInputPointerRayRouterChecks.Run(Assert);
        NativeInputComfortWiringChecks.Run(Assert);
        NativeInputControllerProfileChecks.Run(Assert);
        NativeInputRuntimeHostPointerRayChecks.Run(Assert);
        NativeInputPointerRayWiringChecks.Run(Assert);
        NativeInputControllerProfileWiringChecks.Run(Assert);
        OpenXrDepthMotionBridgeChecks.Run(Assert);
        D3D12FoveatedVrsBridgeChecks.Run(Assert);
        EyeJitterChecks.Run(Assert);
        StereoOpticsChecks.Run(Assert);
        CooperativeHudConfirmChecks.Run(Assert);
        CooperativeHudFrameChecks.Run(Assert);
        CooperativeImguiChecks.Run(Assert);
        WorldCanvasIsolationChecks.Run(Assert);
        ScreenCameraHudChecks.Run(Assert);
        OverlayPresentationChecks.Run(Assert);
        TaaHistoryChecks.Run(Assert);
        GameCompatibilityChecks.Run(Assert);
        SessionFilesChecks.Run(Assert);
        RawBitmapStorageChecks.Run(Assert);
        EyeCaptureWriterChecks.Run(Assert);
        EyePositionChecks.Run(Assert);
        // The Unity 2017 fixture exposes Equals(object) and an approximate operator.
        var origin = new Vector3(0, 0, 0);
        var shifted = new Vector3(0.000001f, 0, 0);
        Assert(origin == shifted && !UnityValue.Same(origin, shifted), "Preserve small position edits");
        Assert(UnityValue.Same(origin, new Vector3(0, 0, 0)), "Exact position equality");
        var identity = new Quaternion(0, 0, 0, 1);
        var rotated = new Quaternion(0, 0.000001f, 0, 1);
        Assert(identity == rotated && !UnityValue.Same(identity, rotated), "Preserve small rotation edits");
        RootEyeChecks.Run(Assert);
        var legacySize=new EyeTargetSize(2400,1800,"auto",4096);
        Assert(legacySize.Width==1400 && legacySize.Height==1050,"Automatic sizing preserves legacy cap and aspect");
        var recommended=new EyeTargetSize(2400,1800,"1",4096);
        Assert(recommended.Width==2400 && recommended.Height==1800,"Explicit one preserves the complete runtime recommendation");
        foreach (uint width in new uint[]{0,1,16386,uint.MaxValue})
        {
            bool rejected=false;
            try { new EyeTargetSize(width,1800,"0.25",4096); }
            catch(ArgumentException) { rejected=true; }
            Assert(rejected,"Refuse zero, rounded-zero or oversized target before allocation: "+width);
        }
        MathChecks(); ProjectionChecks(); RestoreChecks(); TrackingReacquisitionChecks(); OverlayChecks(); PanelGeometryChecks(); RotationRoundoffChecks(); AfterEffectsChecks(); CameraRectOrderChecks(); InactiveCanvasChecks(); SessionChecks(); TimelineChecks(); KeyboardProbeChecks();
        UiLayoutDiagnosticChecks.Run(Assert);
        TrackingMatrixOracleChecks.Run(Assert);
        GuardedCameraRestorationChecks.Run(Assert);
        CameraOverlayOwnershipChecks.Run(Assert);
        OverlayPairPreparationChecks.Run(Assert);
        var cloud=new Transform();
        var moon=new MoonFixture();
        var field=typeof(MoonFixture).GetField("Cloud");
        var one=new UnityEngine.Object[]{moon};
        Assert(OuterCloudGuard.QuitTarget(one,typeof(MoonFixture),field)==null,"No ordered quit without an assigned cloud");
        moon.Cloud=cloud;
        Assert(OuterCloudGuard.QuitTarget(one,typeof(MoonFixture),field)==moon,"Select the single active moon with a live cloud");
        Assert(OuterCloudGuard.QuitTarget(new UnityEngine.Object[]{moon,moon},typeof(MoonFixture),field)==null,
            "Ambiguous moons cannot be disabled");
        Assert(OuterCloudGuard.QuitTarget(one,typeof(Behaviour),field)==null,"Require exact moon type");
        moon.isActiveAndEnabled=false;
        Assert(OuterCloudGuard.QuitTarget(one,typeof(MoonFixture),field)==null,"Do not touch an inactive moon");
        moon.isActiveAndEnabled=true;
        Assert(!OuterCloudGuard.AlreadyDestroyed(null),"A missing serialized reference still reaches the game callback");
        Assert(!OuterCloudGuard.AlreadyDestroyed(cloud),"A live cloud still reaches the game callback");
        UnityEngine.Object.Destroy(cloud);
        Assert(OuterCloudGuard.QuitTarget(one,typeof(MoonFixture),field)==null,"Never order disable on a destroyed cloud");
        Assert(OuterCloudGuard.AlreadyDestroyed(cloud),"A destroyed cloud wrapper is distinct from an unassigned reference");
        GuardedCameraFailureChecks.Run(Assert);GuardedAlreadyRestoredChecks.Run(Assert); CameraEvidenceFailureStageChecks.Run(Assert);
        CameraRestorationPoseChecks.Run(Assert);
        CameraLocalRestorationChecks.Run(Assert);
        CameraComparisonChecks.Run(Assert);
        CameraPoseCaptureRequestChecks.Run(Assert);
        DualCancelChecks.Run(Assert);
        OverlayIsolationChecks.Run(Assert);
        HierarchyInventoryChecks.Run(Assert);
        NativeUiDiagnosticsChecks.Run(Assert);
        NativeUiGraphicChecks.Run(Assert);
        UiPanelClipChecks.Run(Assert);
        CameraCurrentChecks.Run(Assert);
        EngineInputExperimentChecks.Run(Assert);
        OwnedGamepadChecks.Run(Assert);
        DualGamepadChecks.Run(Assert);
        GamepadBindingChecks.Run(Assert);
        LegacyControllerChecks.Run(Assert);
        RewiredInputChecks.Run(Assert);
        GamepadBindingChecks.CheckMovement(Assert);
        RewiredFiveChecks.CheckMovement(Assert);
        RewiredFiveChecks.Run(Assert);
        RewiredFailureChecks.Run(Assert);
        RewiredMapFactoryChecks.Run(Assert);
        RewiredRuntimeChecks.Run(Assert);
        RewiredCallbackFailureChecks.Run(Assert);
        RewiredJoystickInventoryChecks.Run(Assert);
        RewiredMapActivationChecks.Run(Assert);
        RewiredPairSourceChecks.Run(Assert);
        PairReadinessChecks.Run(Assert);
        ObservedRewiredChecks.Run(Assert);
        RewiredSourceObservationChecks.Run(Assert);
        Console.WriteLine($"Managed boundary suite passed in {suite.ElapsedMilliseconds} ms ({checks} assertions)");
    }
    static void ProjectionChecks()
    {
        RuntimePacingChecks.Run(Assert);
        DelayedStereoChecks.Run(Assert);
        BinocularGridChecks.Run(Assert);
        EyeFarClipChecks.Run(Assert);
        SingleViewChecks.Run(Assert);
        EyeShadowChecks.Run(Assert);
        EyeHdrChecks.Run(Assert);
        var clipCamera=new Camera {nearClipPlane=.3f,farClipPlane=3000};
        var prior=Environment.GetEnvironmentVariable(EyeClipLimit.EnvironmentKey);
        float cap;
        try
        {
            Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey,"0.04");
            string report;
            cap=EyeClipLimit.Select(true,false,.2f,out report);
            Assert(cap==.04f && report=="0.04","Selected profile limit overrides plugin");
            Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey,"0");
            Assert(EyeClipLimit.Select(true,false,.2f,out report)==0 && report=="0","Explicit zero overrides plugin");
            Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey,null);
            Assert(EyeClipLimit.Select(true,true,.2f,out report)==0 && report=="0","Game preset keeps original plane");
            Assert(EyeClipLimit.Select(true,false,.01f,out report)==.01f && report=="0.01","Plugin fallback");
        }
        finally { Environment.SetEnvironmentVariable(EyeClipLimit.EnvironmentKey,prior); }
        using(var scope=new EyeNearClipScope(clipCamera,cap,3))
        {
            scope.Apply();
            Assert(clipCamera.nearClipPlane==.12f && clipCamera.farClipPlane==3000,"Scale cap for this pair only");
        }
        Assert(clipCamera.nearClipPlane==.3f,"Restore original plane on success");
        try
        {
            using(var scope=new EyeNearClipScope(clipCamera,cap,2))
            {
                scope.Apply();
                scope.Apply();
                Assert(clipCamera.nearClipPlane==.08f,"Eye clip uses world units for both eyes");
                throw new ApplicationException("render failed");
            }
        }
        catch(ApplicationException) {}
        Assert(clipCamera.nearClipPlane==.3f,"Restore clip after render failure");
        using(var scope=new EyeNearClipScope(clipCamera,.4,1))
        {
            scope.Apply();
            Assert(clipCamera.nearClipPlane==.3f,"Do not push an existing near plane farther out");
        }
        bool clipConflict=false;
        try {using(var scope=new EyeNearClipScope(clipCamera,.05,1)) {scope.Apply();clipCamera.nearClipPlane=.2f;}}
        catch(InvalidOperationException) {clipConflict=true;}
        Assert(clipConflict && clipCamera.nearClipPlane==.2f,"Preserve conflicting near clip writes");
        var lens=new Camera();
        var square=EyeProjection.FromOpenVrRaw(-1,1,-1,1,.3,1000);
        try
        {
            using(var scope=new CameraFieldOfViewScope(lens))
            {
                scope.Apply(square);
                Assert(lens.fieldOfView==90,"Square headset sets 90 degree scalar camera FOV");
                scope.Apply(EyeProjection.FromOpenVrRaw(-1,1,-1.7561004,1.157068,1,2500));
                Assert(Math.Abs(lens.fieldOfView-360/Math.PI*Math.Atan(1.7561004))<.0001,"Asymmetric eye covers the larger vertical tangent");
                throw new IOException("render failed");
            }
        }
        catch(IOException) {}
        Assert(lens.fieldOfView==55,"Failed render restores the desktop FOV");
        bool conflict=false;
        try { using(var scope=new CameraFieldOfViewScope(lens)) {scope.Apply(square);lens.fieldOfView=61;} }
        catch(InvalidOperationException) {conflict=true;}
        Assert(conflict && lens.fieldOfView==61,"External camera FOV changes survive a refused restore");
        lens.usePhysicalProperties=true;
        bool refused=false;
        try { using(var scope=new CameraFieldOfViewScope(lens)) scope.Apply(square); }
        catch(InvalidOperationException) {refused=true;}
        Assert(refused && lens.fieldOfView==61,"Physical lens cameras are not modified");
        // Independent Steam Frame GetProjectionMatrix observations at near=1,
        // far=2500. XY coefficients do not depend on depth API conventions.
        double[][] observations={
            new[]{-1.667044,1.2121416,-1.7561004,1.157068,.6946409,-.15799691,.68653774,-.20562917},
            new[]{-1.2105896,1.6695673,-1.7206812,1.177319,.69440657,.15935856,.69013107,-.18749554}
        };
        foreach (double[] data in observations)
        {
            EyeFrustum f=EyeProjection.FromOpenVrRaw(data[0],data[1],data[2],data[3],1,2500);
            double sx=2*f.Near/(f.Right-f.Left), ox=(f.Right+f.Left)/(f.Right-f.Left);
            double sy=2*f.Near/(f.Top-f.Bottom), oy=(f.Top+f.Bottom)/(f.Top-f.Bottom);
            Assert(Math.Abs(sx-data[4])<1e-7 && Math.Abs(ox-data[5])<1e-7,"Asymmetric horizontal projection matches independent runtime matrix");
            Assert(Math.Abs(sy-data[6])<1e-7 && Math.Abs(oy-data[7])<1e-7,"Asymmetric vertical projection matches independent runtime matrix");
            Assert(Math.Abs(-oy+data[7])<1e-7,"Head-forward ray has the runtime's vertical NDC location");
            Near(sy*f.Bottom/f.Near-oy,-1,"Lower clipping edge maps to NDC -1");
            Near(sy*f.Top/f.Near-oy,1,"Upper clipping edge maps to NDC +1");
            EyeFrustum scaled=EyeProjection.FromOpenVrRaw(data[0],data[1],data[2],data[3],.3,100);
            Near((scaled.Top+scaled.Bottom)/(scaled.Top-scaled.Bottom),oy,"Game near clip preserves vertical asymmetry");
        }
        EyeFrustum symmetric=EyeProjection.FromOpenVrRaw(-1,1,-1,1,.5,50);
        Near(symmetric.Bottom,-.5,"Symmetric headset lower bound is unchanged");
        Near(symmetric.Top,.5,"Symmetric headset upper bound is unchanged");
        foreach (double[] bad in new[]{new[]{Double.NaN,1.0,-1,1,.3,100},new[]{-1.0,1,Double.PositiveInfinity,1,.3,100},new[]{1.0,1,-1,1,.3,100},new[]{-1.0,1,1,-1,.3,100},new[]{-1.0,1,-1,1,0,100},new[]{-1.0,1,-1,1,.3,.3},new[]{-1e38,1e38,-1,1,1e38,2e38}})
        {
            bool rejected=false;
            try { EyeProjection.FromOpenVrRaw(bad[0],bad[1],bad[2],bad[3],bad[4],bad[5]); } catch(ArgumentException) { rejected=true; }
            Assert(rejected,"Invalid projection bounds fail before camera rendering");
        }
    }
    sealed class ProbeReader : IKeyboardEReader
    {
        public int Reads;
        public string UnavailableReason { get; set; }
        public bool ThrowOnRead;
        public KeyboardESample Read()
        {
            ++Reads;
            if (ThrowOnRead) throw new InvalidOperationException("controlled read failure");
            return new KeyboardESample { DevicePresent=true,DeviceEnabled=true,Down=Reads==1,Press=Reads==1,Release=Reads==2 };
        }
    }
    static void KeyboardProbeChecks()
    {
        string root=Path.Combine(Path.GetTempPath(),"ugevr-keyboard-probe-"+Guid.NewGuid().ToString("N"));
        string evidence=Path.Combine(root,"UnityVR-evidence"); Directory.CreateDirectory(evidence);
        string request=Path.Combine(evidence,"input-probe-request");
        DateTime utc=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        string run=Guid.NewGuid().ToString("D");
        var reader=new ProbeReader(); int factories=0;
        var probe=new KeyboardEProbe(root,run,17,1000,delegate { ++factories; return reader; });
        try
        {
            File.WriteAllText(request,"duration_seconds=4\n");
            probe.Tick(false,true,utc,0);
            Assert(factories==0 && reader.Reads==0 && File.Exists(request),"Input probe opt-out leaves sentinel untouched and executes no engine getter");
            probe.Tick(true,false,utc,0);
            Assert(factories==1 && probe.Active && reader.Reads==0,"Unfocused input probe starts a bounded window without observing keys");
            probe.Tick(true,true,utc.AddSeconds(1),1000);
            probe.Tick(true,true,utc.AddSeconds(2),2000);
            probe.Tick(true,false,utc.AddSeconds(3),3000);
            probe.Tick(true,true,utc.AddSeconds(4),4000);
            string result=File.ReadAllText(Path.Combine(evidence,"input-probe-result-1.yaml"));
            Assert(!probe.Active && reader.Reads==2 && probe.RequestsConsumed==1,"Four-second deadline excludes a fifth sample and clears reader state");
            Assert(result.Contains("run_id: '"+run+"'") && result.Contains("process_id: 17") && result.Contains("monotonic_deadline_ticks: 4000") && result.Contains("frame_count: 4") && result.Contains("focused_frame_count: 2"),"Probe result correlates identity and actual bounded frame window");
            Assert(result.Contains("down_seen: true") && result.Contains("press_seen: true") && result.Contains("release_seen: true") && result.Contains("input_receipt: 'unknown'") && result.Contains("application_focused_all_frames: false"),"Probe aggregates only focused fixed-key observations without claiming game receipt");
            probe.Tick(true,true,utc.AddSeconds(5),5000);
            Assert(reader.Reads==2 && factories==1,"Consumed request never replays and idle updates execute no input getters");
            File.WriteAllText(request,"duration_seconds=4\nkey=Space\n");
            probe.Tick(true,true,utc.AddSeconds(6),6000);
            string invalid=File.ReadAllText(Path.Combine(evidence,"input-probe-result-2.yaml"));
            Assert(invalid.Contains("status: 'invalid_request'") && factories==1,"Arbitrary key or field request is rejected before reader construction");
            File.WriteAllText(request,"duration_seconds=4\n");
            probe.Tick(true,true,utc.AddSeconds(7),7000);
            int beforeCancel=reader.Reads;
            probe.Cancel(utc.AddMilliseconds(7500),7500);
            probe.Tick(true,true,utc.AddSeconds(8),8000);
            Assert(!probe.Active && reader.Reads==beforeCancel && File.ReadAllText(Path.Combine(evidence,"input-probe-result-3.yaml")).Contains("status: 'cancelled'"),"Lifecycle cancellation writes partial result and stops getter calls");
            File.WriteAllText(request,"duration_seconds=4\n");
            probe.Tick(true,true,utc.AddSeconds(9),9000);
            probe.Tick(false,true,utc.AddMilliseconds(9500),9500);
            Assert(!probe.Active && File.ReadAllText(Path.Combine(evidence,"input-probe-result-4.yaml")).Contains("capture_opt_in_removed"),"Removing capture opt-in cancels the active window");
            File.WriteAllText(request,"duration_seconds=4\n"); int count=reader.Reads;
            probe.Tick(true,true,utc.AddSeconds(10),10000);
            Assert(reader.Reads==count && File.Exists(request) && probe.RequestsConsumed==4,"Four-request run limit preserves later sentinel without observing input");
            var restarted=new KeyboardEProbe(root,run,17,1000,delegate { ++factories; return reader; });
            restarted.Tick(true,true,utc.AddSeconds(11),11000);
            Assert(restarted.RequestsConsumed==4 && File.Exists(request) && reader.Reads==count,"Component restart preserves the same run's request limit");
            Assert(Directory.GetFiles(evidence,"*.tmp").Length==0,"Atomic input result writes leave no temporary file");
        }
        finally { Directory.Delete(Path.GetFullPath(root),true); }

        string unavailableRoot=Path.Combine(Path.GetTempPath(),"ugevr-keyboard-probe-unavailable-"+Guid.NewGuid().ToString("N"));
        string unavailableEvidence=Path.Combine(unavailableRoot,"UnityVR-evidence"); Directory.CreateDirectory(unavailableEvidence);
        try
        {
            var unavailableReader=new ProbeReader { UnavailableReason="assembly_not_loaded" };
            var unavailable=new KeyboardEProbe(unavailableRoot,run,17,1000,delegate { return unavailableReader; });
            File.WriteAllText(Path.Combine(unavailableEvidence,"input-probe-request"),"duration_seconds=4\n");
            unavailable.Tick(true,true,utc,0);
            Assert(!unavailable.Active && unavailableReader.Reads==0 && File.ReadAllText(Path.Combine(unavailableEvidence,"input-probe-result-1.yaml")).Contains("status: 'unavailable'"),"Missing InputSystem is a diagnostic result without key calls or VR failure");
            var throwingReader=new ProbeReader { ThrowOnRead=true };
            var throwing=new KeyboardEProbe(unavailableRoot,run,17,1000,delegate { return throwingReader; });
            File.WriteAllText(Path.Combine(unavailableEvidence,"input-probe-request"),"duration_seconds=4\n");
            throwing.Tick(true,true,utc,0);
            Assert(!throwing.Active && throwingReader.Reads==1 && File.ReadAllText(Path.Combine(unavailableEvidence,"input-probe-result-2.yaml")).Contains("status: 'error'"),"Public getter failure ends only the diagnostic and records a bounded error");
            int oversizedFactories=0;
            var oversized=new KeyboardEProbe(unavailableRoot,run,17,1000,delegate { ++oversizedFactories; return throwingReader; });
            File.WriteAllText(Path.Combine(unavailableEvidence,"input-probe-request"),new string('x',65536));
            oversized.Tick(true,true,utc,0);
            Assert(oversizedFactories==0 && File.ReadAllText(Path.Combine(unavailableEvidence,"input-probe-result-3.yaml")).Contains("status: 'invalid_request'"),"Oversized sentinel is rejected with a bounded read before engine getter resolution");
            var malformed=new KeyboardEProbe(unavailableRoot,run,17,1000,delegate { ++oversizedFactories; return throwingReader; });
            File.WriteAllText(Path.Combine(unavailableEvidence,"input-probe-request"),"duration_seconds=5");
            malformed.Tick(true,true,utc,0);
            Assert(oversizedFactories==0 && File.ReadAllText(Path.Combine(unavailableEvidence,"input-probe-result-4.yaml")).Contains("status: 'invalid_request'"),"Requested duration cannot extend the four-second window");
        }
        finally { Directory.Delete(Path.GetFullPath(unavailableRoot),true); }
        Guid verified=new Guid("eb31f34a-975f-46d1-9e8a-f468772f04b5");
        Assert(PublicKeyboardEReader.MatchesIdentity(new AssemblyName("Unity.InputSystem, Version=1.4.1.0"),verified),"Receiver identity accepts only verified InputSystem package artifact");
        Assert(!PublicKeyboardEReader.MatchesIdentity(new AssemblyName("Unity.InputSystem, Version=1.5.0.0"),verified) && !PublicKeyboardEReader.MatchesIdentity(new AssemblyName("Game.InputManager, Version=1.4.1.0"),verified) && !PublicKeyboardEReader.MatchesIdentity(new AssemblyName("Unity.InputSystem, Version=1.4.1.0"),Guid.Empty),"Different version, game assembly or unverified artifact is unavailable");
    }
    static void TrackingReacquisitionChecks()
    {
        var standalone=new TrackingReacquisition(5,true);
        standalone.Observe(true,0,NativePoseCallbackStatus.InvalidPose,0);
        Assert(standalone.Observe(true,0,NativePoseCallbackStatus.Success,30)==PoseCallbackDisposition.ReadPose,
            "Frame can acquire an initial pose after putting on the headset");
        standalone.ConfirmValidPose();
        standalone.Observe(true,0,NativePoseCallbackStatus.InvalidPose,31);
        Assert(standalone.Observe(true,0,NativePoseCallbackStatus.Success,36)==PoseCallbackDisposition.PauseTracking,
            "After acquisition Frame has the ordinary five-second deadline");
        standalone=new TrackingReacquisition(5,true);
        standalone.Observe(true,0,NativePoseCallbackStatus.InvalidPose,0);
        Assert(standalone.Observe(true,0,NativePoseCallbackStatus.InvalidPose,60)==PoseCallbackDisposition.PauseTracking,
            "Frame startup also has a bounded pause");
        var tracking=new TrackingReacquisition(5);
        Assert(tracking.Observe(false,101,NativePoseCallbackStatus.InvalidPose,0)==PoseCallbackDisposition.AwaitCallback,"Errors from an unacknowledged old frame are not classified as the current pose");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,10)==PoseCallbackDisposition.RetryPose,"Successful wait with invalid HMD starts fresh-pose reacquisition");
        Assert(tracking.Recovering && !tracking.Paused,"Reacquisition retains the runtime and remains distinct from pause");
        Assert(!tracking.BeginCommand(true) && !tracking.BeginCommand(true) && tracking.Recovering,
            "Repeated enable and recenter requests cannot extend tracking recovery");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,12)==PoseCallbackDisposition.RetryPose,"Repeated invalid poses permit fresh frames within one deadline");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.Success,14)==PoseCallbackDisposition.ReadPose,"A native valid result permits reading before the deadline");
        Assert(tracking.Recovering,"Native validity alone does not reset recovery before managed pose validation");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,14.9)==PoseCallbackDisposition.RetryPose,"Managed invalid flags after a valid native wait keep the original deadline");
        Assert(tracking.Observe(false,0,NativePoseCallbackStatus.Success,15)==PoseCallbackDisposition.PauseTracking,"Recovery deadline pauses even while a callback is still pending");
        Assert(tracking.Paused && tracking.Observe(true,0,NativePoseCallbackStatus.Success,15.1)==PoseCallbackDisposition.PauseTracking,"Late valid poses cannot restart a paused window without explicit retry");
        bool prematureConfirmation=false;
        try { tracking.ConfirmValidPose(); } catch (InvalidOperationException) { prematureConfirmation=true; }
        Assert(prematureConfirmation,"Paused state cannot promote a sample into rendering or recentering");
        Assert(tracking.BeginCommand(true) && !tracking.Paused && !tracking.Recovering,"An explicit retry opens a fresh tracking window");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.Success,20)==PoseCallbackDisposition.ReadPose,"Explicit retry can accept restored tracking");
        tracking.ConfirmValidPose();
        Assert(!tracking.Recovering,"Both valid samples complete recovery");
        tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,30);
        tracking.Observe(true,0,NativePoseCallbackStatus.Success,31); tracking.ConfirmValidPose();
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.InvalidPose,40)==PoseCallbackDisposition.RetryPose,"A later independent interruption starts its own deadline");
        Assert(tracking.Observe(true,0,NativePoseCallbackStatus.Success,45)==PoseCallbackDisposition.PauseTracking,"A valid callback arriving at the bounded deadline requires manual retry");
        foreach(int error in new[] {-1,-2,-10,-11,-12,-14,-15,-16,-17,101})
        {
            tracking.Reset();
            Assert(tracking.Observe(true,0,(NativePoseCallbackStatus)error,0)==PoseCallbackDisposition.Fail,"Non-pose bridge error retains rejection: "+error);
        }
        tracking.Reset();
        Assert(tracking.Observe(true,101,NativePoseCallbackStatus.InvalidPose,0)==PoseCallbackDisposition.Fail,"Invalid-pose status cannot hide an actual OpenVR wait error");
        Assert(tracking.Observe(true,-1,NativePoseCallbackStatus.InvalidPose,0)==PoseCallbackDisposition.Fail,"Invalid-pose status cannot hide a wait that was not performed");
        Assert(!tracking.Recovering,"Rejected runtime errors do not enter reacquisition");
        bool invalidTimeout=false;
        try { new TrackingReacquisition(Double.NaN); } catch (ArgumentOutOfRangeException) { invalidTimeout=true; }
        Assert(invalidTimeout,"Tracking deadline requires a finite positive interval");
    }
    static void BaseMotionChecks()
    {
        var filter=new BaseCameraMotion(100,-1,0,100);
        var start=Rigid(new Position(1,2,3),Orientation.Yaw(170*Math.PI/180));
        var moved=Rigid(new Position(11,12,13),Orientation.Yaw(-170*Math.PI/180)*XRotation(30));
        filter.Sample(start,1,1,0);
        var anchor=filter.Sample(moved,1,1,.1);
        Near(anchor.Position.X,6,"Horizontal half-life");
        Near(anchor.Position.Y,2,"Vertical freeze");
        Near(anchor.Position.Z,13,"Unfiltered depth");
        var forward=anchor.Rotation.Rotate(new Position(0,0,1));
        Near(forward.Z,-Math.Cos(Math.PI/6),"Shortest heading arc across 180");
        Near(forward.Y,-.5,"Heading filter retains current game pitch");
        var origin=new TrackingOrigin();
        origin.RecenterPosition(new Position(1,0,0));
        var head=Rigid(new Position(1,1,0),Orientation.Yaw(Math.PI/2));
        var eye=TrackingMath.ComposeEye(anchor,head,Rigid(new Position(.03,0,0),Orientation.Identity),origin,2,false);
        Near(eye.Position.Y,4,"Live head height reaches a frozen camera at calibrated scale");
        Near(eye.Position.Z,13.06,"Live head yaw rotates eye offset before base yaw");
        Near(eye.Rotation.Rotate(new Position(0,0,1)).X,-1,"Head rotation is not smoothed");
        var reset=filter.Sample(moved,2,1,.11);
        Near(reset.Position.Y,12,"New camera discards frozen position");
        Near(filter.Sample(start,2,2,.12).Position.Y,2,"New generation discards frozen position");
        filter.Reset();
        Near(filter.Sample(moved,2,2,.13).Position.Y,12,"Tracking interruption resets filter");
        var freeze=new BaseCameraMotion(0,0,0,-1);
        freeze.Sample(Rigid(new Position(),Orientation.Identity),1,1,1);
        Near(freeze.Sample(moved,1,1,2).Rotation.Rotate(new Position(0,0,1)).Z,Math.Cos(Math.PI/6),
            "Frozen heading keeps live game pitch");
        foreach(int bad in new[]{-2,10001})
        {
            try { new BaseCameraMotion(0,0,0,bad); }
            catch(ArgumentOutOfRangeException) { continue; }
            throw new Exception("Invalid camera half-life accepted");
        }
    }

    static void MathChecks()
    {
        var identity=Orientation.Identity;
        var origin=new TrackingOrigin();
        origin.RecenterPosition(new Position(2,1,3)); origin.RecenterYaw(identity);
        var head=Rigid(new Position(3,2,5),identity);
        var anchor=Rigid(new Position(10,0,20),Orientation.Yaw(Math.PI/2)*XRotation(30));
        double cant=10*Math.PI/180;
        var eye=Rigid(new Position(.03,0,0),Orientation.Yaw(cant));
        var composed=TrackingMath.ComposeEye(anchor,head,eye,origin,2,false);
        Near(composed.Position.X,14,"Yaw-only anchor translates Z into X");
        Near(composed.Position.Y,2,"Game pitch does not tilt physical translation");
        Near(composed.Position.Z,17.94,"Eye separation and head translation use the same scale");
        var forward=composed.Rotation.Rotate(new Position(0,0,1));
        Near(forward.X,Math.Cos(cant),"Full canted eye rotation reaches world orientation");
        Near(forward.Y,0,"Game pitch removed"); Near(forward.Z,-Math.Sin(cant),"Canted eye sign");
        var opposite=TrackingMath.ComposeEye(anchor,head,Rigid(new Position(-.03,0,0),Orientation.Yaw(-cant)),origin,2,false);
        Near(opposite.Position.Z-composed.Position.Z,.12,"IPD scales in meters");
        Near(opposite.Rotation.Rotate(new Position(0,0,1)).Z,Math.Sin(cant),"Opposite cant stays distinct");
        var tiltedHead=Rigid(new Position(2,1,3),XRotation(20));
        var live=TrackingMath.ComposeEye(anchor,tiltedHead,Rigid(new Position(0,0,0),identity),origin,1,false);
        Near(live.Rotation.Rotate(new Position(0,0,1)).Y,-Math.Sin(20*Math.PI/180),"Tracked head pitch remains live");
        var retained=TrackingMath.ComposeEye(anchor,tiltedHead,Rigid(new Position(0,0,0),identity),origin,1,true);
        Near(retained.Rotation.Rotate(new Position(0,0,1)).Y,-Math.Sin(50*Math.PI/180),"Explicit game tilt composes");
        origin.RecenterHeight(new Position(9,7,8));
        Near(origin.Center.X,2,"Height recenter preserves X"); Near(origin.Center.Y,7,"Height recenter changes Y"); Near(origin.Center.Z,3,"Height recenter preserves Z");
        origin.RecenterYaw(Orientation.Yaw(Math.PI/2));
        Near(origin.Center.Y,7,"Yaw recenter preserves position");
        var recentered=TrackingMath.ComposeEye(Rigid(new Position(0,0,0),identity),Rigid(origin.Center,Orientation.Yaw(Math.PI/2)),Rigid(new Position(0,0,0),identity),origin,1,false);
        Near(recentered.Rotation.Rotate(new Position(0,0,1)).Z,1,"Recenter yaw cancels reference yaw");
        var pitch30=new Orientation(Math.Sin(Math.PI/12),0,0,Math.Cos(Math.PI/12));
        var roll45=new Orientation(0,0,Math.Sin(Math.PI/8),Math.Cos(Math.PI/8));
        var sample=Rigid(new Position(9,4,6),pitch30*roll45);
        origin.Recenter("horizontal",sample);
        Near(origin.Center.X,9,"Horizontal sets X"); Near(origin.Center.Z,6,"Horizontal sets Z");
        Near(origin.Center.Y,7,"Horizontal leaves height alone");
        origin.Recenter("horizon",sample);
        var unitForward=new Position(0,0,1);
        var up=new Position(0,1,0);
        var corrected=origin.Rotation.Inverse()*sample.Rotation;
        Near(corrected.Rotate(up).Y,1,"Horizon levels pitch and roll");
        Near(corrected.Rotate(unitForward).X,-1,"Horizon retains previous ninety degree heading");
        origin.Recenter("yaw",sample);
        Near((origin.Rotation.Inverse()*sample.Rotation).Rotate(up).Y,1,"Yaw preserves tilt correction");
        Near((origin.Rotation.Inverse()*sample.Rotation).Rotate(unitForward).Z,1,"Yaw uses leveled sample");
        origin.Recenter("rotation",Rigid(new Position(),Orientation.Yaw(.5)*pitch30*roll45));
        Near(origin.Center.X,9,"Rotation leaves X"); Near(origin.Center.Y,7,"Rotation leaves height");
        Near(origin.Center.Z,6,"Rotation leaves Z");
        var moved=Rigid(origin.Center,Orientation.Yaw(.5)*pitch30*roll45);
        var replacement=TrackingMath.ComposeEye(Rigid(new Position(8,7,6),Orientation.Yaw(Math.PI/2)),moved,
            Rigid(new Position(.032,0,0),identity),origin,2,true);
        Near(replacement.Position.Z,5.936,"Calibrated eye offset follows replacement camera");
        Near(replacement.Rotation.Rotate(unitForward).X,1,"All rotation axes canceled in new camera");
        foreach (var item in new[] { "1:100,0,0", "2:0,150,0", "3:0,0,-200", "custom:-50,30,110", "0:0,0,0" })
        {
            origin.Offset=CameraOffset.Parse(item);
            var view=TrackingMath.ComposeEye(Rigid(new Position(8,7,6),Orientation.Yaw(Math.PI/2)),moved,
                Rigid(new Position(.032,0,0),identity),origin,2,true);
            Near(view.Position.X,8+origin.Offset.Z*.002,"Camera forward follows game anchor "+item);
            Near(view.Position.Y,7+origin.Offset.Y*.002,"Camera up scaled once "+item);
            Near(view.Position.Z,5.936-origin.Offset.X*.002,"Right offset independent of calibration "+item);
        }
        origin.Recenter("reset-horizon",sample);
        Near(origin.Rotation.Rotate(unitForward).X,Math.Sin(.5),"Reset horizon restores native tilt and keeps yaw");
        double s=Math.Sin(Math.PI/6),c=Math.Cos(Math.PI/6);
        var converted=TrackingMath.FromOpenVr(new[] {c,0,s,1,0,1,0,2,-s,0,c,3});
        Near(converted.Position.Z,-3,"OpenVR position basis conversion");
        Near(converted.Rotation.Rotate(new Position(0,0,1)).X,-s,"OpenVR rotation basis conversion");
        var halfTurn=TrackingMath.FromOpenVr(new double[] {-1,0,0,0,0,1,0,0,0,0,-1,0});
        Near(halfTurn.Rotation.Rotate(new Position(0,0,1)).Z,-1,"Matrix conversion handles 180-degree branch");
        bool badScale=false;
        try { TrackingMath.ComposeEye(anchor,head,eye,origin,Double.NaN,false); } catch (ArgumentOutOfRangeException) { badScale=true; }
        Assert(badScale,"Nonfinite scale rejected");
    }
    static void RestoreChecks()
    {
        var camera=new Camera(); var target=new RenderTexture();
        camera.transform.position=new Vector3(4,5,6); camera.transform.rotation=new Quaternion(0,0,0,1);
        camera.targetTexture=target; camera.projectionMatrix=new Matrix4x4 {Marker=7}; camera.worldToCameraMatrix=new Matrix4x4 {Marker=8};
        camera.rect=new Rect {x=.1f,y=.2f,width=.3f,height=.4f}; camera.useOcclusionCulling=true;
        camera.backgroundColor=new Color {r=.2f,g=.3f,b=.4f,a=.5f}; camera.clearFlags=CameraClearFlags.Skybox;
        CameraState scope=null;
        try
        {
            using (scope=new CameraState(camera))
            {
                camera.transform.position=new Vector3(9,9,9); camera.transform.rotation=new Quaternion(1,0,0,0);
                camera.targetTexture=new RenderTexture(); camera.projectionMatrix=new Matrix4x4 {Marker=99}; camera.worldToCameraMatrix=new Matrix4x4 {Marker=98};
                camera.rect=new Rect(); camera.useOcclusionCulling=false; camera.backgroundColor=new Color(); camera.clearFlags=CameraClearFlags.Nothing;
                throw new InvalidOperationException("Simulated eye-render failure");
            }
        }
        catch (InvalidOperationException) { }
        Assert(camera.transform.position.x==4 && camera.transform.position.y==5 && camera.transform.position.z==6,"Position restored after failed render");
        Assert(camera.transform.rotation.w==1,"Rotation restored"); Assert(System.Object.ReferenceEquals(camera.targetTexture,target),"Target restored");
        Assert(camera.projectionMatrix.Marker==7 && camera.worldToCameraMatrix.Marker==8,"Projection and view restored");
        Assert(camera.rect.x==.1f && camera.rect.y==.2f && camera.rect.width==.3f && camera.rect.height==.4f,"Viewport restored");
        Assert(camera.useOcclusionCulling,"Occlusion restored"); Assert(camera.backgroundColor.a==.5f && camera.backgroundColor.b==.4f,"Background restored");
        Assert(camera.clearFlags==CameraClearFlags.Skybox,"Clear flags restored");
        camera.transform.position=new Vector3(100,0,0); scope.Dispose(); Assert(camera.transform.position.x==100,"Repeated Dispose does not undo subsequent game state");
        var automatic=new Camera();
        using (new CameraState(automatic))
        {
            automatic.projectionMatrix=new Matrix4x4 {Marker=99}; automatic.worldToCameraMatrix=new Matrix4x4 {Marker=98};
        }
        Assert(automatic.AutomaticProjection && automatic.AutomaticView,"Automatic camera matrices remain automatic after restoration");
        automatic.transform.position=new Vector3(42,0,0);
        Assert(automatic.worldToCameraMatrix.Marker==54,"Restored automatic view still follows subsequent game movement");
    }
    static void TimelineChecks()
    {
        var dir=Path.Combine(Path.GetTempPath(),"UGEVR timeline "+Guid.NewGuid().ToString("N"));
        var id=Guid.NewGuid().ToString("D");
        var now=DateTime.UtcNow;
        var session=new InjectorSession(id,dir,4321);
        var dest=Path.Combine(dir,"injector-timeline.yaml");
        var status=Path.Combine(dir,"injector-status.yaml");
        try
        {
            Directory.CreateDirectory(dest);
            session.Publish(now,"test",true,false,false,0,false);
            Assert(File.ReadAllText(status).Contains("timeline_write_failures: 1") &&
                Directory.GetFiles(dir,"*.tmp").Length==0,"Timeline failure isolated from status");
            Directory.Delete(dest);
            session.Publish(now.AddSeconds(1),"test",true,false,false,0,false);
            var initial=File.ReadAllText(dest);
            Assert(initial.Contains("total: 1\n") && initial.Contains("write_failures: 1") &&
                initial.Contains(id) && initial.Contains("process_id: 4321") && initial.Contains("ticks_per_second: "),"Retry dirty snapshot");
            for(int i=0;i<300;i++) session.CameraSelected(i,2,10,4);
            session.GameplayInputState="active";
            session.AcknowledgedRevision=7;
            session.Publish(now.AddSeconds(1),"test",true,true,true,5,false,2,11);
            using(var doc=System.Text.Json.JsonDocument.Parse(session.CaptureCorrelationJson()))
            {
                var c=doc.RootElement;
                Assert(c.GetProperty("runId").GetString()==id && c.GetProperty("processId").GetInt32()==4321 &&
                    c.GetProperty("revision").GetInt64()==7 && c.GetProperty("ticks").GetInt64()>=0 &&
                    initial.Contains("capture_correlation_version: 1") &&
                    initial.Contains(c.GetProperty("startUtc").GetString()) &&
                    initial.Contains(c.GetProperty("adapterMvid").GetString()) &&
                    c.GetProperty("ticksPerSecond").GetInt64()==Stopwatch.Frequency,"Capture shares the timeline identity and clock");
            }
            session.UnityException("NullReferenceException: private message",2,12,6);
            session.UnityException("private message",2,12,6);
            session.GameplayInputState="private input";
            Assert(File.ReadAllText(dest)==initial,"Callbacks and throttled publish avoid writes");
            session.Publish(now.AddSeconds(2),"test",true,true,true,6,false,2,12);
            var result=File.ReadAllText(dest);
            Assert(result.Length<65536 && result.Contains("total: 306\n") && result.Contains("dropped: 178\n") &&
                File.ReadAllText(status).Contains("timeline_written: 306"),"Bounded timeline and loss counters");
            var matches=System.Text.RegularExpressions.Regex.Matches(result,@"sequence: (\d+)\n    ticks: (\d+)");
            Assert(matches.Count==128,"Only latest entries retained");
            long previous=0;
            Series.Check(Assert, "Ring order and monotonic ticks", 0, matches.Count, i =>
            {
                long ticks = long.Parse(matches[i].Groups[2].Value);
                bool ordered = int.Parse(matches[i].Groups[1].Value) == 179 + i && ticks >= previous;
                previous = ticks;
                return ordered;
            });
            Assert(result.Contains("value: 'active'") && result.Contains("value: 'NullReferenceException'") &&
                result.Contains("value: 'other'") && result.Contains("value: 'unavailable'") && !result.Contains("private") &&
                result.Contains("generation: 2\n    frame: 12\n    submitted_pairs: 6\n    revision: 7"),"Transition context and privacy");
        }
        finally { Directory.Delete(dir,true); }
    }

    static void SessionChecks()
    {
        RecenterPanelChecks.Run(Assert);
        string directory=Path.Combine(Path.GetTempPath(),"UGEVR managed boundary "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string id=Guid.NewGuid().ToString("D");
            var consumer=new InjectorSession(id,directory,4321);
            string oldBudget=Environment.GetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey);
            try
            {
                Environment.SetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey,null);
                Assert(consumer.ApplyStartupPoseWait(9)==9,"Missing profile wait retains plugin configuration");
                Environment.SetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey,"16");
                bool refused=false;
                try { consumer.ApplyStartupPoseWait(0); } catch(FormatException) { refused=true; }
                Assert(refused && consumer.PoseCompletionWaitMs==9,"Invalid startup wait cannot replace accepted budget");
                Assert(new InjectorSession(null,null,4321).ApplyStartupPoseWait(4)==4,
                       "Standalone plugin ignores inherited launch override");
                Environment.SetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey,"0");
                Assert(consumer.ApplyStartupPoseWait(9)==0,"Explicit zero overrides plugin wait");
                Environment.SetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey,"15");
                Assert(consumer.ApplyStartupPoseWait(0)==15,"Maximum wait overrides preset default");
            }
            finally { Environment.SetEnvironmentVariable(PoseCompletionBudget.EnvironmentKey,oldBudget); }
            DateTime now=DateTime.UtcNow;
            ExternalProducer(directory,"run_id="+id+"\nrevision=1\nenabled=true\nrecenter=yaw\n");
            var command=consumer.Poll(now); Assert(command!=null && command.Revision==1 && command.Enabled && command.Recenter=="yaw","External producer command received");
            Assert(consumer.AcknowledgedRevision==0,"Receive does not acknowledge actual application");
            consumer.Acknowledge(command); Assert(consumer.AcknowledgedRevision==1,"Actual apply acknowledges revision");
            Assert(consumer.Poll(now.AddSeconds(1))==null,"Repeated command has no side effect");
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+Guid.NewGuid()+"\nrevision=2\nenabled=false\n"));
            Assert(consumer.Poll(now.AddSeconds(2))==null && consumer.LastError.Contains("run_id"),"Wrong-run command rejected");
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+id+"\nrevision=2\nenabled=false\nexecute=anything\n"));
            Assert(consumer.Poll(now.AddSeconds(3))==null && consumer.LastError.Contains("Unsupported"),"Unknown command key rejected without acknowledgment");
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+id+"\nrevision=2\nenabled=maybe\n"));
            Assert(consumer.Poll(now.AddSeconds(4))==null && consumer.AcknowledgedRevision==1,"Invalid boolean remains pending");
            ExternalProducer(directory,"run_id="+id+"\nrevision=2\nenabled=false\n");
            var disable=consumer.Poll(now.AddSeconds(5)); Assert(disable!=null && !disable.Enabled,"External producer disable received"); consumer.Acknowledge(disable);
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+id+"\nrevision=1\nenabled=true\n"));
            Assert(consumer.Poll(now.AddSeconds(6))==null && consumer.AcknowledgedRevision==2,"Stale revision cannot reenable");
            consumer.LastError="failure's detail\nsecond line";
            consumer.Publish(now,"2017.4.40f1",true,true,false,9,true);
            string status=File.ReadAllText(Path.Combine(directory,"injector-status.yaml"));
            Assert(status.Contains("\npose_completion_wait_ms: 15\n"),"Status acknowledges applied startup wait");
            Assert(status.Contains("schema_version: 1\n") && status.Contains("process_id: 4321\n"),"Versioned process-associated status");
            Assert(status.Contains("run_id: '"+id+"'\n") && status.Contains("acknowledged_revision: 2\n"),"Status has actual run and acknowledgment");
            Assert(status.Contains("last_error: 'failure''s detail second line'\n"),"Diagnostic scalars cannot inject YAML keys");
            Assert(status.Contains("rendering_active: false\n") && status.Contains("submitted_pairs: 9\n"),"Disabled status still has heartbeat and counters");
            consumer.Publish(now.AddSeconds(2),"2017.4.40f1",true,true,false,10,false);
            Assert(File.ReadAllText(Path.Combine(directory,"injector-status.yaml")).Contains("submitted_pairs: 10\n"),"Disabled heartbeat refreshes");
            Assert(Directory.GetFiles(directory,"*.tmp").Length==0,"Atomic status leaves no temporary files");
            ContentionChecks(consumer,directory,now);
            Produce(directory,Encoding.UTF8.GetBytes(new string('x',4097)));
            Assert(consumer.Poll(now.AddSeconds(7))==null && consumer.LastError.Contains("4096"),"Oversized commands rejected");
            LiveTrackingChecks(id,directory,now);
            PanelPlacementChecks(id,directory,now);
        }
        finally { Directory.Delete(directory,true); }
    }
    static void PanelPlacementChecks(string id,string directory,DateTime now)
    {
        var session = new InjectorSession(id,directory,4321);
        SessionCommand Poll(long revision, string body)
        {
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+id+"\nrevision="+revision+"\n"+body+"\n"));
            now = now.AddSeconds(1);
            return session.Poll(now);
        }
        foreach (var invalid in new[] { "enabled=true\npanel_placement=wrist", "enabled=true\npanel_placement=Fixed",
            "enabled=false\npanel_placement=head-follow", "enabled=true\npanel_placement=head-follow\nrecenter=yaw",
            "enabled=true\npanel_placement=head-follow\npanel_placement=fixed" })
            Assert(Poll(1,invalid)==null && session.AcknowledgedRevision==0 &&
                session.AppliedPanelPlacement==ControlledPanelPlacement.Fixed,"invalid placement cannot change session");
        string oldUnits = Environment.GetEnvironmentVariable("UGEVR_TRACKING_UNITS");
        string oldTilt = Environment.GetEnvironmentVariable("UGEVR_TRACKING_TILT");
        try
        {
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS","1");
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT","false");
            double units = 1;
            bool tilt = false;
            Assert(session.ApplyStartupTracking(ref units,ref tilt),"profiled placement test");
        }
        finally
        {
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS",oldUnits);
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT",oldTilt);
        }
        foreach (var tracking in new[] { "units_per_meter=1.25", "retain_game_tilt=true" })
            Assert(Poll(1,"enabled=true\npanel_placement=head-follow\n"+tracking)==null &&
                session.LastError.Contains("placement-only") && session.AcknowledgedRevision==0 &&
                session.AppliedPanelPlacement==ControlledPanelPlacement.Fixed,
                "placement rejects raw tracking field "+tracking);
        var command = Poll(1,"enabled=true\npanel_placement=head-follow");
        Assert(command!=null && !command.NeedsPose && command.PanelPlacement==ControlledPanelPlacement.HeadFollow &&
            session.AppliedPanelPlacement==ControlledPanelPlacement.Fixed,"parse stages typed placement until acknowledgment");
        session.Acknowledge(command);
        Assert(session.AppliedPanelPlacement==ControlledPanelPlacement.HeadFollow &&
            Poll(1,"enabled=true\npanel_placement=fixed")==null,"stale revision cannot replace applied placement");
        // Startup HDR selection survives live placement changes between stereo pairs.
        var hdr = EyeHdrOverride.Requested(new[]{"player","-ugevrDisableEyeHDR"})
            ? new EyeHdrOverride(false,false,false,false) : null;
        var scene = new Camera {allowHDR=true};
        void DrawPair(ControlledPanelPlacement placement)
        {
            scene.RenderAction = () => Assert(!scene.allowHDR && session.AppliedPanelPlacement==placement,
                "scene callback sees temporary HDR suppression and acknowledged placement");
            for (int eye=0; eye<2; ++eye)
            {
                using (hdr?.Begin(scene)) scene.Render();
                Assert(scene.allowHDR && session.AppliedPanelPlacement==placement,
                    "HDR restore before panel draw preserves placement");
            }
        }
        DrawPair(ControlledPanelPlacement.HeadFollow);
        session.Acknowledge(Poll(2,"enabled=true\npanel_placement=fixed"));
        DrawPair(ControlledPanelPlacement.Fixed);
        session.Acknowledge(Poll(3,"enabled=true\npanel_placement=head-follow"));
        session.Acknowledge(Poll(4,"enabled=false"));
        Assert(session.AppliedPanelPlacement==ControlledPanelPlacement.HeadFollow,"unrelated command preserves placement");
    }

    static void LiveTrackingChecks(string id,string directory,DateTime now)
    {
        var session=new InjectorSession(id,directory,4321);
        SessionCommand Poll(string body)
        {
            // SessionChecks covers cross-process delivery. Parser cases only need the atomic write.
            Produce(directory,Encoding.UTF8.GetBytes("run_id="+id+"\n"+body+"\n"));
            now=now.AddSeconds(1);
            return session.Poll(now);
        }
        const string prefix="revision=1\nenabled=true\n";
        Assert(Poll(prefix+"units_per_meter=2")==null,"Unprofiled tracking edit rejected");
        string oldUnits=Environment.GetEnvironmentVariable("UGEVR_TRACKING_UNITS");
        string oldTilt=Environment.GetEnvironmentVariable("UGEVR_TRACKING_TILT");
        double units=0; bool tilt=false;
        try
        {
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS","1.25");
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT","true");
            Assert(session.ApplyStartupTracking(ref units,ref tilt),"Load tracking before edits");
        }
        finally
        {
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS",oldUnits);
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT",oldTilt);
        }
        foreach(string bad in new[]{"0","-1","NaN","Infinity","1e99","1,5","2\nunits_per_meter=1","2\nretain_game_tilt=TRUE"})
            Assert(Poll(prefix+"units_per_meter="+bad)==null,"Invalid compound edit rejected "+bad);
        Assert(Poll("revision=1\nenabled=false\nretain_game_tilt=false")==null,"Disabled edit rejected");
        foreach(string operation in new[]{"true","position","yaw","height","horizontal","horizon","rotation","reset-horizon"})
            Assert(Poll("revision=1\nenabled=false\nrecenter="+operation)==null &&
                session.LastError.Contains("Recenter requires enabled VR") && session.AcknowledgedRevision==0,
                "Disabled recenter rejected before admission "+operation);
        var disable=Poll("revision=1\nenabled=false\nrecenter=false");
        Assert(disable!=null && !disable.Enabled && !disable.NeedsPose,"Explicit false remains a valid disable");
        var head=Rigid(new Position(2,3,4),Orientation.Yaw(Math.PI/3));
        var shortcuts=new PoseCommands();
        var origin=shortcuts.Origin;
        bool keyboard;
        shortcuts.RequestShortcut(1,true,false);
        Assert(!shortcuts.ApplyShortcut(1.1,true,head,out keyboard),"F9 while disabled cannot survive enable");
        shortcuts.RequestShortcut(2,true,true);
        Assert(!shortcuts.ApplyShortcut(2.251,true,head,out keyboard),"Expired F9 cannot recenter");
        shortcuts.RequestShortcut(3,false,true);
        Assert(!shortcuts.ApplyShortcut(3.1,false,head,out keyboard) &&
            !shortcuts.ApplyShortcut(3.2,true,head,out keyboard),"Lost focus consumes the shortcut");
        shortcuts.RequestShortcut(4,true,true);
        shortcuts.CancelShortcut();
        Assert(!shortcuts.ApplyShortcut(4.1,true,head,out keyboard) && !origin.Initialized,
            "Tracking interruption drops local input");
        shortcuts.RequestShortcut(5,true,true);
        shortcuts.RequestShortcut(5.1,false,true);
        Assert(shortcuts.ApplyShortcut(5.25,true,head,out keyboard) && keyboard && origin.Center.Y==3 &&
            !shortcuts.HasShortcut,"F9 applies once at expiry and retains keyboard attribution");
        Near(origin.Yaw.Y,.5,"F9 records the current sixty-degree heading");
        shortcuts.RequestShortcut(6,false,true);
        Assert(shortcuts.ApplyShortcut(6.01,true,head,out keyboard) && !keyboard,
            "Controller shortcut retains its own attribution");
        var poseCommands=new PoseCommands();
        origin=poseCommands.Origin;
        disable.Recenter="true";
        Assert(!poseCommands.ApplySession(session,disable,true,head,ref units,ref tilt) &&
            !origin.Initialized && session.AcknowledgedRevision==0,"Malformed disable cannot consume a pose");
        var edit=Poll(prefix+"units_per_meter=0.75\nretain_game_tilt=false\nrecenter=yaw\ncamera=custom:10,0,0");
        Assert(edit.NeedsPose && edit.Camera.X==10 && edit.Recenter=="yaw" && units==1.25 && tilt && session.AcknowledgedRevision==0,"Compound edit waits for pose");
        Assert(!poseCommands.ApplySession(session,edit,false,head,ref units,ref tilt) &&
            session.AcknowledgedRevision==0 && units==1.25 && tilt,"No partial edit while paused");
        poseCommands.InitializeCalibration(session,Rigid(new Position(),Orientation.Identity));
        Assert(poseCommands.ApplySession(session,edit,true,head,ref units,ref tilt) &&
            session.AppliedCamera.X==10 && origin.Offset.X==10 && session.AcknowledgedRevision==1,
            "Apply camera and tracking before acknowledgment");
        Near(origin.Yaw.Y,.5,"Session yaw recenter records the current sixty-degree heading");
        Near(origin.Center.Y,0,"Yaw-only command leaves the previous height unchanged");
        Assert(units==.75 && !tilt && Poll(prefix+"units_per_meter=1")==null,"Applied edit rejects stale overwrite");
        edit=Poll("revision=2\nenabled=true\nretain_game_tilt=true");
        session.ApplyTracking(edit,ref units,ref tilt); session.Acknowledge(edit);
        Assert(units==.75 && tilt,"Tilt preserves live scale");
        session.Publish(now,"test",true,true,true,5,true);
        var report=File.ReadAllText(Path.Combine(directory,"injector-status.yaml"));
        Assert(report.Contains("tracking_revision: 2\n") && report.Contains("live_Tracking_UnitsPerMeter: '0.75'") &&
            report.Contains("\nTracking_UnitsPerMeter: '1.25'"),"Report both startup and live settings");
        edit=Poll("revision=3\nenabled=true\nrecenter=position");
        shortcuts.CancelShortcut();
        Assert(poseCommands.ApplySession(session,edit,true,head,ref units,ref tilt) &&
            origin.Center.X==2 && origin.Center.Y==3 && origin.Center.Z==4 && session.AcknowledgedRevision==3,
            "Session recenter survives local input cancellation");
        Assert(!poseCommands.ApplySession(session,edit,true,default,ref units,ref tilt) &&
            origin.Center.X==2,"Acknowledged recenter cannot replay");
        const string waiting="revision=4\nenabled=true\nrecenter=position\nunits_per_meter=2";
        edit=Poll(waiting);
        var delayed=edit;
        Assert(session.CancelPendingEnable(ref edit) && edit==null && session.AcknowledgedRevision==3,
            "Stopping during pose wait retires the request without acknowledging it");
        Assert(Poll(waiting)==null && Poll("revision=4\nenabled=true")==null &&
            Poll("revision=3\nenabled=true")==null,"Polling cannot restart a cancelled enable");
        Assert(!poseCommands.ApplySession(session,delayed,true,default,ref units,ref tilt) &&
            units==.75 && origin.Center.X==2,"Delayed pose cannot apply cancelled calibration");
        edit=Poll("revision=5\nenabled=false");
        Assert(edit!=null && !session.CancelPendingEnable(ref edit) && !edit.Enabled,
            "Cancellation preserves a pending drain");
        session.Acknowledge(edit);
        edit=Poll("revision=6\nenabled=true\nrecenter=position");
        Assert(poseCommands.ApplySession(session,edit,true,head,ref units,ref tilt) &&
            session.AcknowledgedRevision==6,"New explicit request works after cancellation");
    }
    static Canvas Overlay(string name,int layer)
    {
        var rect=new RectTransform {anchorMin=new Vector2(.1f,.2f),anchorMax=new Vector2(.8f,.9f),pivot=new Vector2(.3f,.4f),sizeDelta=new Vector2(3840,2160),
            anchoredPosition3D=new Vector3(2,3,4),localPosition=new Vector3(5,6,7),localScale=new Vector3(1,2,3),localRotation=new Quaternion(0,0,0,1)};
        var canvas=new Canvas {name=name,renderMode=RenderMode.ScreenSpaceOverlay,Rects=new[]{rect},Renderers=new[]{new CanvasRenderer()},planeDistance=100,
            sortingOrder=10,sortingLayerID=9,pixelPerfect=true,overridePixelPerfect=true,additionalShaderChannels=AdditionalCanvasShaderChannels.TexCoord1,overrideSorting=true,scaleFactor=2,referencePixelsPerUnit=200};
        canvas.gameObject.layer=layer;canvas.Renderers[0].gameObject.layer=layer;
        rect.gameObject=canvas.gameObject;
        Canvas.Instances.Add(canvas);return canvas;
    }
    static void OverlayChecks()
    {
        Canvas.Instances.Clear(); Canvas.ForceAction=null;
        var overlay=Overlay("menu",5); var second=Overlay("loading",8);
        var world=Overlay("world",6); world.renderMode=RenderMode.WorldSpace;
        var cameraUi=Overlay("background",7);cameraUi.renderMode=RenderMode.ScreenSpaceCamera;
        var disabled=Overlay("disabled",5);disabled.isActiveAndEnabled=false;
        var otherDisplay=Overlay("other display",5);otherDisplay.targetDisplay=1;
        var nonroot=Overlay("nested",5);nonroot.isRootCanvas=false;
        var camera=new Camera {cullingMask=~(1<<8)};
        var originalCamera=new Camera(); overlay.worldCamera=originalCamera;
        Canvas.ForceAction=delegate {
            if (overlay.renderMode==RenderMode.WorldSpace)
            {
                overlay.Rects[0].sizeDelta=new Vector2(1399,1399); overlay.Rects[0].localScale=new Vector3(99,99,99);
                overlay.scaleFactor=4;overlay.referencePixelsPerUnit=99;overlay.sortingOrder=99;
                overlay.overridePixelPerfect=false;overlay.additionalShaderChannels=AdditionalCanvasShaderChannels.Normal;
            }
        };
        var scope=PanelScope(camera,1,2,false);
        try
        {
            using (scope) { scope.ApplyEye(); Assert(scope.SelectedCount==2,"Only active root overlays on the selected display are borrowed");
                Assert(overlay.renderMode==RenderMode.WorldSpace && overlay.worldCamera==camera,"Overlay common world panel binding applied");
                Assert(overlay.planeDistance==2,"Physical UI plane distance applied");Assert(camera.cullingMask==~(1<<8),"Excluded UI layers are not implicitly included");
                Assert(world.renderMode==RenderMode.WorldSpace && cameraUi.renderMode==RenderMode.ScreenSpaceCamera,"World and existing camera UI modes unchanged");
                throw new InvalidOperationException("Failed second-eye render"); }
        }
        catch (InvalidOperationException) { }
        Assert(overlay.renderMode==RenderMode.ScreenSpaceOverlay && overlay.worldCamera==originalCamera && overlay.planeDistance==100,"Canvas mode/camera/distance restored after render failure");
        Assert(overlay.scaleFactor==2 && overlay.referencePixelsPerUnit==200 && overlay.sortingOrder==10 && overlay.sortingLayerID==9 && overlay.pixelPerfect && overlay.overrideSorting,"Canvas scale and sort state restored");
        Assert(overlay.overridePixelPerfect && overlay.additionalShaderChannels==AdditionalCanvasShaderChannels.TexCoord1,"Canvas pixel override and shader channels restored");
        Assert(overlay.Rects[0].sizeDelta.Equals(new Vector2(3840,2160)) && overlay.Rects[0].localScale.Equals(new Vector3(1,2,3)),"Conversion layout changes restored");
        Assert(overlay.Rects[0].anchorMin.Equals(new Vector2(.1f,.2f)) && overlay.Rects[0].localPosition.Equals(new Vector3(5,6,7)) && overlay.Rects[0].localRotation.w==1,"RectTransform anchors and local pose restored");
        Assert(scope.RestorationConflicts==0,"Restoration verifies saved values");
        Assert(scope.DiagnosticJson().Contains("\"excludedOverlayLayers\":256"),"Excluded layer selection recorded");
        Canvas.ForceAction=null;
        using (var include=PanelScope(camera,1,2,true)) { include.ApplyEye(); Assert(camera.cullingMask==-1,"Explicit layer remedy includes selected renderer layers"); }
        Assert(camera.cullingMask==~(1<<8),"Explicit layer remedy restores camera mask");
        using (var clipped=PanelScope(camera,1,.1,false)) {Assert(clipped.PlaneDistance>camera.nearClipPlane && clipped.PlaneDistance<camera.farClipPlane,"UI plane is strictly inside clipping");}
        var failScope=PanelScope(camera,1,2,false);failScope.ApplyEye();
        overlay.ModeSetter=delegate(RenderMode value) {if (value==RenderMode.ScreenSpaceOverlay) throw new Exception("Restoration setter failure");};
        failScope.Dispose();
        Assert(failScope.RestorationConflicts>0 && failScope.RestorationError.Contains("setter failure"),"Restoration conflict reported");
        Assert(second.renderMode==RenderMode.ScreenSpaceOverlay && second.planeDistance==100,"One setter failure does not stop other canvas restoration");
        Assert(overlay.worldCamera==originalCamera && overlay.planeDistance==100,"One setter failure does not stop remaining properties");
        overlay.ModeSetter=null;overlay.renderMode=RenderMode.ScreenSpaceOverlay;
        var destroyed=PanelScope(camera,1,2,false);destroyed.ApplyEye();second.Destroyed=true;second.Rects[0].Destroyed=true;destroyed.Dispose();
        Assert(destroyed.DestroyedObjects==2,"Destroyed native objects skipped and reported");
        Assert(overlay.renderMode==RenderMode.ScreenSpaceOverlay,"Destroyed objects do not prevent surviving state restoration");
        int updates=0;
        Canvas.ForceAction=delegate {if (++updates==1) {overlay.Rects[0].sizeDelta=new Vector2(7,7);throw new Exception("Canvas update callback failed");}};
        var updateFailure=PanelScope(camera,1,2,false);
        try {using (updateFailure) updateFailure.ApplyEye();} catch (Exception) { }
        Assert(overlay.renderMode==RenderMode.ScreenSpaceOverlay && overlay.Rects[0].sizeDelta.Equals(new Vector2(3840,2160)),"Canvas update failure still restores mode and layout");
        Assert(updateFailure.RestorationConflicts==0,"Successful restoration after callback failure is distinct from failed rendering");
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        for (int i=0;i<65;++i) Overlay("root"+i,5);
        bool limited=false;
        try {new OverlayCanvasScope(camera,1,2,false);} catch (InvalidOperationException) {limited=true;}
        Assert(limited,"Oversized root selection fails before conversion");
        Assert(Canvas.Instances.TrueForAll(canvas=>canvas.renderMode==RenderMode.ScreenSpaceOverlay),"Limit failure leaves original modes intact");
        Canvas.Instances.Clear();
    }
    static OverlayCanvasScope PanelScope(Camera camera,double units,double distance,bool layers)
    {
        var scope=new OverlayCanvasScope(camera,units,distance,layers);
        scope.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
        return scope;
    }
    static void CheckPanelRuns(Position[] quad)
    {
        var coverage=new PanelCoverage();
        coverage.Set(quad,20,16,true);
        var included=new bool[20,16];
        foreach(var run in coverage.Runs)
            for(int x=run.Left;x<run.Left+run.Width;x++)
                for(int y=run.Bottom;y<run.Bottom+run.Height;y++)
                {
                    if(included[x,y]) throw new Exception("Overlapping panel spans");
                    included[x,y]=true;
                }
        bool exact=true;
        for(int x=0;x<20;x++) for(int y=0;y<16;y++)
        {
            bool inside=true;
            for(int i=0;i<4;i++)
            {
                var a=quad[i];var b=quad[(i+1)%4];
                for(int u=x;u<=x+1;u++) for(int v=y;v<=y+1;v++)
                    if((b.X-a.X)*(v-a.Y)>(b.Y-a.Y)*(u-a.X)) inside=false;
            }
            exact &= inside==included[x,y];
        }
        Assert(exact,"Projected runs cover exactly the fully enclosed pixels");
    }

    static void PanelGeometryChecks()
    {
        var trapezoid=new[]{new Position(-3,3,2),new Position(-3,13,2),new Position(17,18,2),new Position(17,-2,2)};
        CheckPanelRuns(trapezoid);
        CheckPanelRuns(new[]{new Position(4,1,2),new Position(0,11,2),new Position(16,15,2),new Position(19,6,2)});
        CheckPanelRuns(new[]{new Position(9,-3,2),new Position(-1,7,2),new Position(9,17,2),new Position(19,7,2)});
        var coverage=new PanelCoverage();
        var other=new PanelCoverage();
        coverage.Set(trapezoid,20,16,true);
        other.Set(trapezoid,20,16,true);
        Assert(coverage.SameRegion(other) && coverage.Runs.Count<10,"Merge adjacent equal columns");
        trapezoid[0].Y+=1;
        other.Set(trapezoid,20,16,true);
        Assert(!coverage.SameRegion(other),"Changed footprint invalidates a copied panel");
        trapezoid[0]=trapezoid[2];
        bool refused=false;
        try {other.Set(trapezoid,20,16,true);} catch(InvalidOperationException) {refused=true;}
        Assert(refused,"Reject folded or degenerate panel");
        var symmetric=EyeProjection.FromOpenVrRaw(-1,1,-1,1,.1,100);
        Assert(Math.Abs(OverlayPanelGeometry.CoverWidth(symmetric,new Position(.032,0,0),2,16.0/9)-4.04*16/9)<1e-9,"fade covers vertical extent at desktop aspect");
        var wide=EyeProjection.FromOpenVrRaw(-2,1,-1,1,.25,100);
        Assert(Math.Abs(OverlayPanelGeometry.CoverWidth(wide,new Position(-.04,0,-.1),2,1)-2.02*4.24)<1e-9,"fade covers asymmetric outer edge and eye offsets");
        var headPose=new RigidPose(new Position(15,502,-7),Orientation.Yaw(.7));
        foreach(double dx in new[]{-.032,.032})
        {
            var sliceEye=new RigidPose(headPose.Position+headPose.Rotation.Rotate(new Position(dx,0,.01)),headPose.Rotation);
            var corner=OverlayPanelGeometry.Place(headPose,2,3.6,2,1,1);
            var shifted=headPose.Rotation.Inverse().Rotate(OverlayPanelGeometry.SlicePoint(headPose,corner.Position,2)-
                OverlayPanelGeometry.SlicePoint(headPose,sliceEye.Position,2));
            Assert(Math.Abs(shifted.Z-OverlayPanelGeometry.SliceDepth(headPose,sliceEye,2))<1e-10 &&
                Math.Abs(shifted.X/shifted.Z-(1.8-dx)/1.99)<1e-10 && Math.Abs(shifted.Y/shifted.Z-.9/1.99)<1e-10,
                "Slice preserves each eye's projected panel corner");
        }
        bool cantRejected=false;
        try {OverlayPanelGeometry.SliceDepth(headPose,new RigidPose(headPose.Position,Orientation.Yaw(.75)),2);}
        catch(InvalidOperationException) {cantRejected=true;}
        Assert(cantRejected,"Rectangular slice rejects canted eye views");
        foreach(double angle in new[]{-.0872664626,.0872664626})
        {
            var cant=Orientation.Yaw(angle);
            var eye=new RigidPose(headPose.Position,headPose.Rotation*cant);
            Position normal;
            double depth=OverlayPanelGeometry.SliceDepth(headPose,eye,2,true,out normal);
            double slope=OverlayPanelGeometry.ClipSlope(normal,wide);
            double width=OverlayPanelGeometry.CoverWidth(wide,new Position(0,0,0),cant,2,1);
            foreach(double x in new[]{-2d,1d})
            {
                var ray=cant.Rotate(new Position(x,1,1));
                double dot=normal.X*x+normal.Y+normal.Z;
                Assert(Math.Abs(dot-ray.Z)<1e-10 && Math.Abs(depth-.25)<1e-10,
                    "Cant composes relative to a rotated head");
                Assert(Math.Abs(2*ray.X/ray.Z)<width/2 && Math.Abs(2*ray.Y/ray.Z)<width/2,
                    "Canted corner covered by shared fade");
                Assert(Math.Abs(slope*(dot*(depth/dot)-depth))<1e-10 && slope*dot>=101-1e-10,
                    "Oblique slice centers the panel and bounds depth");
            }
        }
        Near(OverlayPanelGeometry.TrackedDepth(2.5,.0125),.3109375,"Tracked clip depth includes nonzero axial offsets");
        bool badOffset=false;
        try {OverlayPanelGeometry.TrackedDepth(2.5,double.NaN);} catch(InvalidOperationException) {badOffset=true;}
        Assert(badOffset,"Invalid tracked offset rejected");
        bool grazing=false;
        try {OverlayPanelGeometry.ClipSlope(new Position(.8,0,.6),wide);}
        catch(InvalidOperationException) {grazing=true;}
        Assert(grazing,"Reject grazing views");
        var corners=new[]{new Position(-3,4.2,2),new Position(-3,18.8,2),new Position(12.8,18.8,2),new Position(12.8,4.2,2)};
        var pixels=new PanelPixels(corners,20,20);
        Assert(pixels.Left==0 && pixels.Bottom==5 && pixels.Width==12 && pixels.Height==13,"Only visible whole panel pixels are copied");
        Assert(!pixels.SameRegion(new PanelPixels(corners,10,16)),"Different panel extents are detected");
        foreach(var invalid in new[]{new Position(-2,4.2,2),new Position(-3,4.2,-1),new Position(double.NaN,4.2,2)})
        {
            corners[0]=invalid;
            bool rejected=false;
            try {new PanelPixels(corners,20,20);}
            catch(InvalidOperationException error)
            {
                rejected=true;
                Assert((error is PanelSkewException)==(invalid.X==-2),"Only skew is eligible for a fresh pose");
            }
            Assert(rejected,"Reject skew, behind-camera or invalid projections");
        }
        var center=OverlayPanelGeometry.Place(new RigidPose(new Position(0,0,0),Orientation.Identity),2,1.8,16.0/9,.5,.5);
        Near(center.Position.X,0,"Common panel center X");Near(center.Position.Y,0,"Common panel center Y");Near(center.Position.Z,2,"Common panel physical distance");
        Near(OverlayPanelGeometry.PixelScale(1.8,1920,2),.00046875,"Panel scale accounts for logical pixel width and uniform parent");
        double leftRay=.028803436/2,rightRay=-.028803436/2;
        double uLeft=(leftRay+1.667044)/(1.21214163+1.667044);
        double uRight=(rightRay+1.21058965)/(1.66956735+1.21058965);
        Assert(uLeft>.58 && uRight<.42,"One shared center projects to different normalized pixels with asymmetric frustums");
        Near((uLeft*(1.21214163+1.667044)-1.667044)*2-.028803436,0,"Left projection reconstructs shared panel center");
        Near((uRight*(1.66956735+1.21058965)-1.21058965)*2+.028803436,0,"Right projection reconstructs same shared panel center");
        var offsetPivot=OverlayPanelGeometry.Place(new RigidPose(new Position(10,0,0),Orientation.Yaw(Math.PI/2)),2,1.8,16.0/9,0,0);
        Near(offsetPivot.Position.X,12,"Head-forward panel follows yaw");Near(offsetPivot.Position.Y,-.50625,"Panel pivot retains desktop aspect");Near(offsetPivot.Position.Z,.9,"Pivot uses head-local horizontal extent");
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var overlay=Overlay("coupled",5);
        var rect=overlay.Rects[0]; rect.name="SpecialFeaturesMask";rect.AnchorReference=new Vector3(0,24.6f,0);rect.anchoredPosition3D=new Vector3(0,2.3f,0);
        var canonical=rect.anchoredPosition3D;var local=rect.localPosition;
        rect.localPosition=local;
        Assert(rect.anchoredPosition3D.y!=canonical.y,"Fixture reproduces float cancellation when localPosition overwrites anchoredPosition");
        Near(rect.anchoredPosition3D.y,2.299999237060547,"Fixture reproduces observed Firewatch mismatch");
        rect.anchoredPosition3D=canonical;
        var originalWorld=rect.position;
        var camera=new Camera();var scope=PanelScope(camera,1,2,false);
        using (scope)
        {
            scope.ApplyEye(0);var first=rect.position;var firstSize=rect.sizeDelta;var firstScale=rect.localScale;
            camera.transform.position=new Vector3(.03f,0,0);scope.ApplyEye(1);
            scope.RecordAfterRender(1);
            Assert(scope.UnexpectedGeometryChanges==0,"Stable post-render root state is recorded separately");
            rect.sizeDelta=new Vector2(1,1);scope.RecordAfterRender(1);
            Assert(scope.UnexpectedGeometryChanges==1 && scope.DiagnosticJson().Contains("\"afterRenderEyes\""),"Changed root geometry during rendering is observable");
            rect.sizeDelta=firstSize;
            using(var report=System.Text.Json.JsonDocument.Parse(scope.DiagnosticJson()))
            {
                var before=report.RootElement.GetProperty("appliedEyes")[1][0];
                var after=report.RootElement.GetProperty("afterRenderEyes")[1][0];
                Assert(before.GetProperty("rootSize")[0].GetSingle()==firstSize.x &&
                    after.GetProperty("rootSize")[0].GetSingle()==1,
                    "Delayed reporting preserves both observations even after the live root changes");
            }
            Assert(rect.position.Equals(first) && rect.sizeDelta.Equals(firstSize) && rect.localScale.Equals(firstScale),"Both eyes observe identical root geometry");
            Assert(rect.sizeDelta.x==3840 && rect.sizeDelta.y==2160,"Common panel preserves desktop layout aspect");
        }
        Assert(rect.anchoredPosition3D.Equals(canonical),"Canonical anchoredPosition3D restores exact original value");
        Assert(rect.position.Equals(originalWorld),"Restoring canonical layout also restores root world position");
        Assert(scope.RestorationConflicts==0,"Coupled-field restoration does not introduce false failure");
        Canvas.ForceAction=delegate {if(overlay.renderMode==RenderMode.WorldSpace) rect.DerivedLocalReadOffset=new Vector3(0,.000002f,0);};
        var roundoff=PanelScope(camera,1,2,false);using(roundoff) roundoff.ApplyEye();
        Assert(roundoff.RestorationConflicts==0 && roundoff.DerivedPositionRoundoff==1,"A representational derived-position ULP is recorded separately");
        Assert(roundoff.DiagnosticJson().Contains("\"acceptedDerivedRoundoff\":true"),"Accepted derived roundoff retains exact diagnostic values");
        rect.DerivedLocalReadOffset=new Vector3();
        Canvas.ForceAction=delegate {if(overlay.renderMode==RenderMode.WorldSpace) rect.DerivedLocalReadOffset=new Vector3(0,1,0);};
        var changed=PanelScope(camera,1,2,false);using(changed) changed.ApplyEye();
        Assert(changed.RestorationConflicts>0 && changed.DiagnosticJson().Contains("\"field\":\"localPosition\""),"A real derived layout change beyond ULP tolerance fails with exact field diagnostics");
        rect.DerivedLocalReadOffset=new Vector3();Canvas.ForceAction=null;
        rect.parent=new Transform {lossyScale=new Vector3(1,2,1)};
        bool parentRejected=false;
        try {PanelScope(camera,1,2,false);} catch (InvalidOperationException) {parentRejected=true;}
        Assert(parentRejected && overlay.renderMode==RenderMode.ScreenSpaceOverlay,"Nonuniform parent rejects before mutation instead of stretching physical UI");
        Canvas.Instances.Clear();Canvas.ForceAction=null;
    }
    static Quaternion NormalizeQuaternion(Quaternion value)
    {
        double norm=Math.Sqrt((double)value.x*value.x+(double)value.y*value.y+(double)value.z*value.z+(double)value.w*value.w);
        return new Quaternion((float)(value.x/norm),(float)(value.y/norm),(float)(value.z/norm),(float)(value.w/norm));
    }
    static void RotationRoundoffChecks()
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var overlay=Overlay("menu",5);var rect=overlay.Rects[0];rect.name="spinner_save";
        var original=new Quaternion(0,0,-.651493669f,-.758654f);rect.localRotation=original;
        var camera=new Camera();var scope=PanelScope(camera,1,2,false);
        rect.LocalRotationSetter=NormalizeQuaternion;
        using(scope) scope.ApplyEye();
        Near(rect.localRotation.z,-.6514937281608582,"Quaternion setter reproduces observed spinner Z normalization");
        Near(rect.localRotation.w,-.7586540579795837,"Quaternion setter reproduces observed spinner W normalization");
        Assert(scope.RestorationConflicts==0 && scope.RotationRoundoff==1,"One-ULP unit-quaternion normalization accepted separately");
        Assert(scope.DiagnosticJson().Contains("\"acceptedRotationRoundoff\":true") && scope.DiagnosticJson().Contains("\"unitQuaternion\":true"),"Quaternion roundoff records raw values and unit checks");
        rect.LocalRotationSetter=null;rect.localRotation=original;
        var sign=PanelScope(camera,1,2,false);
        rect.LocalRotationSetter=value=>new Quaternion(-value.x,-value.y,-value.z,-value.w);
        using(sign) sign.ApplyEye();
        Assert(sign.RestorationConflicts==0 && sign.DiagnosticJson().Contains("\"hemisphereAligned\":true"),"Equivalent quaternion sign is not a real rotation change");
        foreach(var invalid in new[]{new Quaternion(0,0,0,0),new Quaternion(0,0,.5f,.5f),new Quaternion(float.NaN,0,0,1)})
        {
            rect.LocalRotationSetter=null;rect.localRotation=original;var rejected=PanelScope(camera,1,2,false);
            rect.LocalRotationSetter=value=>invalid;
            using(rejected) rejected.ApplyEye();
            Assert(rejected.RestorationConflicts>0 && rejected.RotationRoundoff==0,"Zero, nonunit and nonfinite quaternion are rejected");
            Assert(rejected.DiagnosticJson().Contains("\"acceptedRotationRoundoff\":false"),"Invalid quaternion remains a recorded restoration failure");
        }
        rect.LocalRotationSetter=null;rect.localRotation=original;var angle=PanelScope(camera,1,2,false);
        rect.LocalRotationSetter=value=>new Quaternion(0,0,(float)Math.Sin(.5),(float)Math.Cos(.5));
        using(angle) angle.ApplyEye();
        Assert(angle.RestorationConflicts>0 && angle.RotationRoundoff==0,"Real unit-quaternion angle change rejected");
        Canvas.Instances.Clear();Canvas.ForceAction=null;
    }
    static void AfterEffectsChecks()
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;Resources.Extras.Clear();LayerMask.Name=null;
        var overlay=Overlay("menu",5);var originalWorld=Overlay("world",7);originalWorld.renderMode=RenderMode.WorldSpace;
        var used=new Transform();used.gameObject.layer=31;Resources.Extras.Add(used);
        LayerMask.Name=layer=>layer==30?"Reserved":null;
        var scene=new Camera {enabled=true,targetTexture=new RenderTexture(),renderingPath=RenderingPath.DeferredShading,cullingMask=-1,clearFlags=CameraClearFlags.Skybox};
        var ui=new Camera();var originalTarget=scene.targetTexture;
        var unchanged=new RectTransform {localRotation=new Quaternion(0,0,0,1)};
        var changedRect=new RectTransform {localRotation=new Quaternion(0,0,0,1)};
        var previousRects=overlay.Rects;
        overlay.Rects=new[]{previousRects[0],unchanged,changedRect};
        var slice=PanelScope(scene,1,2,false);
        using(slice)
        {
            slice.UseDepthSlice(ui);
            slice.ApplyEye();
            Assert(slice.IsolatedMask==0 && slice.UiMask==slice.OverlayLayerMask && slice.UiMask!=0,"Slice uses original UI layers");
            Assert(scene.cullingMask==-1 && overlay.gameObject.layer==5,"Slice preserves scene mask and original object layer");
            changedRect.sizeDelta=new Vector2(.000001f,0);
        }
        Assert(unchanged.AnchoredWrites==0 && changedRect.AnchoredWrites==1 && changedRect.sizeDelta.x==0,"Only exactly unchanged rectangles skip writes");
        unchanged.sizeDelta=new Vector2(.000001f,0);
        slice.RebuildRestoredGeometry();
        Assert(slice.RestorationConflicts>0,"Final verification includes skipped descendants");
        overlay.Rects=previousRects;
        Assert(overlay.renderMode==RenderMode.ScreenSpaceOverlay,"Slice restores desktop UI");
        var scope=PanelScope(scene,1,2,false);scope.UseAfterEffectsCamera(ui);
        var order=new System.Collections.Generic.List<string>();
        using(scope)
        {
            scope.ApplyEye(0);
            Assert(scope.IsolatedMask==1<<29,"Private layer avoids loaded scene objects and named project layers");
            Assert(overlay.gameObject.layer==29 && overlay.Renderers[0].gameObject.layer==29,"Only selected root and UI renderer objects move to private layer");
            Assert(originalWorld.gameObject.layer==7 && originalWorld.renderMode==RenderMode.WorldSpace,"Original world-space UI remains unchanged");
            Assert(scene.cullingMask==~(1<<29),"Game eye excludes only unused private UI layer");
            scene.depthTextureMode=DepthTextureMode.DepthNormals|DepthTextureMode.MotionVectors;
            scene.allowHDR=scene.allowMSAA=true;
            OverlayCameraPass.Prepare(scene,ui,scope.IsolatedMask,true);
            Assert(!ui.allowHDR && !ui.allowMSAA && ui.depthTextureMode==DepthTextureMode.None,
                "Private UI can omit auxiliary scene buffers");
            Assert(scene.allowHDR && scene.allowMSAA && scene.depthTextureMode==(DepthTextureMode.DepthNormals|DepthTextureMode.MotionVectors),
                "Reduced UI pass leaves scene requirements untouched");
            OverlayCameraPass.Prepare(scene,ui,scope.IsolatedMask);
            Assert(ui.allowHDR && ui.allowMSAA && ui.depthTextureMode==scene.depthTextureMode,
                "Default pass restores copied camera settings after reuse");
            scene.RenderAction=delegate {order.Add("world-effects");};
            ui.RenderAction=delegate {
                order.Add("ui-no-effects");Assert(ui.targetTexture==originalTarget,"UI pass writes the same eye target");
                Assert(ui.clearFlags==CameraClearFlags.Depth && ui.renderingPath==RenderingPath.Forward && !ui.enabled,"Private UI camera clears depth and stays disabled for normal rendering");
                Assert(ui.cullingMask==1<<29 && !ui.useOcclusionCulling,"UI pass draws only private UI, without scene occlusion");
            };
            scene.Render();scope.ValidateLayerExclusive();OverlayCameraPass.Render(ui);scope.RecordAfterRender(0);
            Assert(order.Count==2 && order[0]=="world-effects" && order[1]=="ui-no-effects","UI follows the original game render and effects");
            Assert(ui.targetTexture==null && scene.targetTexture==originalTarget,"Private camera releases borrowed target without changing game target");
        }
        Assert(overlay.gameObject.layer==5 && overlay.Renderers[0].gameObject.layer==5 && scene.cullingMask==-1,"All owned layers and camera mask restore");
        Assert(scope.RestorationConflicts==0 && scope.DiagnosticJson().Contains("\"afterImageEffects\":true"),"After-effects ownership and scope are recorded");
        bool rebuilt=false;
        Canvas.ForceAction=delegate {rebuilt=true;Assert(overlay.renderMode==RenderMode.ScreenSpaceOverlay && overlay.gameObject.layer==5 && scene.cullingMask==-1,"Final rebuild runs in restored desktop/layer context");};
        scope.RebuildRestoredGeometry();
        Assert(rebuilt && scope.RestorationConflicts==0,"Restored layout rebuild is verified before returning to desktop input");
        Canvas.ForceAction=null;
        var failing=PanelScope(scene,1,2,false);failing.UseAfterEffectsCamera(ui);
        try {using(failing) {failing.ApplyEye();OverlayCameraPass.Prepare(scene,ui,failing.IsolatedMask);ui.RenderAction=delegate {throw new Exception("UI render failure");};OverlayCameraPass.Render(ui);}} catch(Exception) { }
        Assert(ui.targetTexture==null && overlay.gameObject.layer==5 && overlay.renderMode==RenderMode.ScreenSpaceOverlay,"UI render failure releases target and restores borrowed canvas/layers");
        var collision=PanelScope(scene,1,2,false);collision.UseAfterEffectsCamera(ui);
        bool rejected=false;
        using(collision)
        {
            collision.ApplyEye();var unowned=new Renderer();unowned.gameObject.layer=29;Resources.Extras.Add(unowned);
            try {collision.ValidateLayerExclusive();} catch(InvalidOperationException) {rejected=true;}
        }
        Assert(rejected && overlay.gameObject.layer==5,"Unowned renderer entering the private layer rejects UI pass with restoration");
        Resources.Extras.Clear();
        var changed=new OverlayLayerLease(new[]{overlay.gameObject});
        changed.Apply();overlay.gameObject.layer=12;changed.Dispose();
        Assert(overlay.gameObject.layer==12 && changed.Errors.Length==1,"Cleanup preserves and reports a newer game-owned layer change");
        overlay.gameObject.layer=5;
        var partial=PanelScope(scene,1,2,false);partial.UseAfterEffectsCamera(ui);
        overlay.Renderers[0].gameObject.LayerSetter=layer=>{if(layer==31) throw new Exception("layer assignment rejected");};
        bool layerFailed=false;
        try {using(partial) {partial.ApplyEye();}} catch(Exception) {layerFailed=true;}
        overlay.Renderers[0].gameObject.LayerSetter=null;
        Assert(layerFailed && overlay.gameObject.layer==5 && overlay.Renderers[0].gameObject.layer==5 && partial.RestorationConflicts==0,"Partial layer assignment failure restores already borrowed objects without inventing conflicts on untouched objects");
        var raced=PanelScope(scene,1,2,false);raced.UseAfterEffectsCamera(ui);
        var newcomer=new Transform();newcomer.gameObject.layer=31;Resources.Extras.Add(newcomer);
        bool layerRaced=false;
        try {using(raced) {raced.ApplyEye();}} catch(InvalidOperationException) {layerRaced=true;}
        Assert(layerRaced && overlay.gameObject.layer==5,"A new loaded object occupying the private layer before apply rejects before mutation");
        Resources.Extras.Clear();LayerMask.Name=layer=>"named";
        bool unavailable=false;
        try {var noLayer=PanelScope(scene,1,2,false);noLayer.UseAfterEffectsCamera(ui);} catch(InvalidOperationException) {unavailable=true;}
        Assert(unavailable && overlay.gameObject.layer==5,"No eligible layer fails before mutating game objects");
        overlay.NestedCanvases=new[]{overlay,originalWorld};
        bool mixedRejected=false;string mixedError="";
        try {PanelScope(scene,1,2,false);} catch(InvalidOperationException error) {mixedRejected=true;mixedError=error.Message;}
        Assert(mixedRejected && originalWorld.gameObject.layer==7 && originalWorld.renderMode==RenderMode.WorldSpace,"Independent world-space canvas inside a selected hierarchy requires an adapter before any mutation");
        Assert(mixedError.Contains("independent canvas world") && mixedError.Contains("mode=WorldSpace active=True display=0"),"Nested canvas guard names the offending engine object and bounded mode/activity/display context");
        overlay.NestedCanvases=null;
        Canvas.Instances.Clear();Canvas.ForceAction=null;Resources.Extras.Clear();LayerMask.Name=null;
    }
    static void CameraRectOrderChecks()
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;
        var overlay=Overlay("loading",5);
        var cameraRect=new RectTransform {name="LoadingCamera",WorldParentOffset=new Vector3(1920,1080,-935.307434f)};
        cameraRect.localRotation=new Quaternion(0,0,0,1);cameraRect.localScale=new Vector3(1,1,1);
        var original=new Vector3(.000183105469f,.0000305175781f,-935.307434f);
        cameraRect.anchoredPosition3D=original;
        overlay.Rects=new[]{overlay.Rects[0],cameraRect};
        var camera=new Camera {transform=cameraRect};
        Vector3 originalWorld=cameraRect.position;
        cameraRect.position=originalWorld;
        Assert(cameraRect.anchoredPosition3D.y==0 && original.y!=0,"Restoring a rounded 1080-unit world Y cancels the recorded tiny local offset");
        cameraRect.anchoredPosition3D=original;
        var scope=PanelScope(camera,1,2,false);
        using(var restore=new CameraState(camera))
        using(scope)
        {
            camera.transform.position=new Vector3(0,0,0);
            scope.ApplyEye();
        }
        Assert(scope.RestorationConflicts==0 && cameraRect.anchoredPosition3D.y==0,"Outer CameraState changes a descendant camera's local offset after the UI scope restored it exactly");
        scope.RebuildRestoredGeometry();
        Assert(scope.RestorationConflicts==0 && cameraRect.anchoredPosition3D.y==original.y,"Selected camera rectangle is restored canonically after outer camera restoration, without accepting a changed local value");
        Assert(cameraRect.position.y==originalWorld.y,"Canonical local restoration preserves the original rounded camera world position");
        Assert(scope.SelectedCameraRectRestorations==1 && scope.DerivedPositionRoundoff==0,"Shared camera/UI ownership repair is recorded separately from any tolerance allowance");
        var changed=PanelScope(camera,1,2,false);
        using(var restore=new CameraState(camera)) using(changed) {camera.transform.position=new Vector3(0,0,0);changed.ApplyEye();}
        Canvas.ForceAction=delegate {cameraRect.anchoredPosition3D=new Vector3(original.x,0,original.z);};
        changed.RebuildRestoredGeometry();
        Assert(changed.RestorationConflicts==2 && changed.DiagnosticJson().Contains("\"verificationPhase\":\"after-camera-restore\""),"A final canvas rebuild changing the canonical near-zero position still fails strict restoration and identifies its phase");
        Canvas.Instances.Clear();Canvas.ForceAction=null;
    }
    static void InactiveCanvasChecks()
    {
        Canvas.Instances.Clear();Canvas.ForceAction=null;Resources.Extras.Clear();LayerMask.Name=null;
        var root=Overlay("pause",5);var child=Overlay("Blocker",7);
        child.renderMode=RenderMode.WorldSpace;child.isActiveAndEnabled=false;child.worldCamera=new Camera();
        var originalChildCamera=child.worldCamera;var originalChildPosition=child.Rects[0].anchoredPosition3D;
        root.NestedCanvases=new[]{root,child};root.Rects=new[]{root.Rects[0],child.Rects[0]};root.Renderers=new[]{root.Renderers[0],child.Renderers[0]};
        var camera=new Camera();var ui=new Camera();
        var scope=PanelScope(camera,1,2,false);scope.UseAfterEffectsCamera(ui);
        using(scope)
        {
            scope.ApplyEye();scope.ValidateInactiveCanvases("after game render");scope.ValidateInactiveCanvases("after UI render");
            Assert(scope.SelectedCount==1 && child.renderMode==RenderMode.WorldSpace && child.worldCamera==originalChildCamera && !child.isActiveAndEnabled,"Inactive independent canvas is protected without conversion, reassignment or activation");
            Assert(child.gameObject.layer==31 && child.Renderers[0].gameObject.layer==31,"Inactive descendant objects share the selected ancestor's temporary layer ownership");
            scope.ApplyEye(1);scope.RecordAfterRender(1);
        }
        scope.RebuildRestoredGeometry();scope.ValidateInactiveCanvases("after desktop restoration");
        Assert(scope.RestorationConflicts==0 && child.gameObject.layer==7 && child.Renderers[0].gameObject.layer==7 && child.Rects[0].anchoredPosition3D.Equals(originalChildPosition),"Protected descendant layers and rectangle state restore exactly");
        Assert(scope.InactiveCanvasValidationPasses==4 && scope.DiagnosticJson().Contains("\"protectedInactiveCanvasCount\":1") && scope.DiagnosticJson().Contains("\"settingsRetained\":true"),"Protected inactive boundaries and validation passes are recorded once");
        foreach(string stage in new[]{"before UI borrowing","after game render","after UI render","after desktop restoration"})
        {
            child.isActiveAndEnabled=false;var activated=PanelScope(camera,1,2,false);activated.UseAfterEffectsCamera(ui);
            bool submitted=false,rejected=false;
            try
            {
                using(activated)
                {
                    if(stage=="before UI borrowing") child.isActiveAndEnabled=true;
                    activated.ApplyEye();
                    if(stage!="before UI borrowing" && stage!="after desktop restoration") child.isActiveAndEnabled=true;
                    if(stage!="after desktop restoration") activated.ValidateInactiveCanvases(stage);
                }
                activated.RebuildRestoredGeometry();
                if(stage=="after desktop restoration") child.isActiveAndEnabled=true;
                activated.ValidateInactiveCanvases(stage);submitted=true;
            }
            catch(InvalidOperationException) {rejected=true;}
            Assert(rejected && !submitted && activated.RestorationConflicts==1 && activated.RestorationError.Contains(stage),"Activation at "+stage+" rejects submission with a bounded diagnostic");
            Assert(root.renderMode==RenderMode.ScreenSpaceOverlay && child.renderMode==RenderMode.WorldSpace && child.isActiveAndEnabled && child.gameObject.layer==7,"Activation rejection restores owned state while preserving the game's newer activity");
        }
        child.isActiveAndEnabled=false;
        var settings=PanelScope(camera,1,2,false);
        bool settingsRejected=false;
        try {using(settings) {settings.ApplyEye();child.sortingOrder=11;settings.ValidateInactiveCanvases("after UI render");}} catch(InvalidOperationException) {settingsRejected=true;}
        Assert(settingsRejected && child.sortingOrder==11 && settings.RestorationConflicts==1,"Protected settings change rejects submission without overwriting a game-owned change");
        child.sortingOrder=10;
        child.WorldRenderers=new[]{new Renderer()};
        bool activeRendererRejected=false;
        try {PanelScope(camera,1,2,false);} catch(InvalidOperationException) {activeRendererRejected=true;}
        Assert(activeRendererRejected && root.renderMode==RenderMode.ScreenSpaceOverlay,"Disabled canvas with an active world renderer is rejected before borrowing");
        child.WorldRenderers[0].enabled=false;var rendererRace=PanelScope(camera,1,2,false);
        bool rendererRaceRejected=false;
        try {using(rendererRace) {rendererRace.ApplyEye();child.WorldRenderers[0].enabled=true;rendererRace.ValidateInactiveCanvases("after game render");}} catch(InvalidOperationException) {rendererRaceRejected=true;}
        Assert(rendererRaceRejected && child.WorldRenderers[0].enabled && root.renderMode==RenderMode.ScreenSpaceOverlay,"World renderer activation is rejected while preserving its newer enabled state");
        child.WorldRenderers=new Renderer[0];child.renderMode=RenderMode.ScreenSpaceCamera;child.isActiveAndEnabled=true;
        bool activeCameraRejected=false;
        try {PanelScope(camera,1,2,false);} catch(InvalidOperationException) {activeCameraRejected=true;}
        Assert(activeCameraRejected && child.renderMode==RenderMode.ScreenSpaceCamera,"Initially active camera-space nested canvas still requires an explicit adapter");
        child.isActiveAndEnabled=false;var resized=PanelScope(camera,1,2,false);
        bool lateQueryRejected=false;
        try {using(resized) {resized.ApplyEye();child.WorldRenderers=new Renderer[8193];resized.ValidateInactiveCanvases("after UI render");}} catch(InvalidOperationException) {lateQueryRejected=true;}
        Assert(lateQueryRejected && resized.RestorationConflicts==1 && root.renderMode==RenderMode.ScreenSpaceOverlay,"A renderer query growing beyond the bound after render rejects submission and records the validation failure");
        bool queryRejected=false;
        try {PanelScope(camera,1,2,false);} catch(InvalidOperationException) {queryRejected=true;}
        Assert(queryRejected && root.renderMode==RenderMode.ScreenSpaceOverlay,"Oversized inactive renderer inventory fails before mutation");
        root.NestedCanvases=new Canvas[66];root.NestedCanvases[0]=root;
        for(int i=1;i<66;++i) root.NestedCanvases[i]=new Canvas {name="inactive "+i,renderMode=RenderMode.WorldSpace,isActiveAndEnabled=false};
        bool boundaryLimit=false;
        try {PanelScope(camera,1,2,false);} catch(InvalidOperationException error) {boundaryLimit=error.Message.Contains("64 protected inactive canvas");}
        Assert(boundaryLimit && root.renderMode==RenderMode.ScreenSpaceOverlay,"More than 64 protected inactive boundaries fail before mutation");
        Canvas.Instances.Clear();Canvas.ForceAction=null;Resources.Extras.Clear();LayerMask.Name=null;
    }
    static void ExternalProducer(string directory,string content)
    {
        var start=new ProcessStartInfo("dotnet");
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("producer"); start.ArgumentList.Add(directory); start.ArgumentList.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));
        start.UseShellExecute=false; start.CreateNoWindow=true;
        using (var process=Process.Start(start)) { process.WaitForExit(); Assert(process.ExitCode==0,"External producer exited successfully"); }
    }
    static void Produce(string directory,byte[] content)
    {
        string target=Path.Combine(directory,"command.txt"),temporary=target+".producer.tmp";
        File.WriteAllBytes(temporary,content);
        File.Move(temporary,target,true);
    }
    static Process ExternalStatusLock(string directory,string mode)
    {
        var start=new ProcessStartInfo("dotnet");
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("lock-status"); start.ArgumentList.Add(directory); start.ArgumentList.Add(mode);
        start.UseShellExecute=false; start.CreateNoWindow=true; start.RedirectStandardOutput=true; start.RedirectStandardInput=true;
        var process=Process.Start(start);
        Assert(process.StandardOutput.ReadLine()=="locked","Separate process owns a status replacement lock");
        return process;
    }
    static void ContentionChecks(InjectorSession consumer,string directory,DateTime now)
    {
        if (Environment.OSVersion.Platform!=PlatformID.Win32NT) return;
        string path=Path.Combine(directory,"injector-status.yaml"),previous=File.ReadAllText(path);
        using (var blocker=ExternalStatusLock(directory,"hold"))
        {
            try
            {
                var timer=Stopwatch.StartNew();
                consumer.Publish(now.AddSeconds(3),"2017.4.40f1",true,true,false,11,true);
                timer.Stop();
                Assert(timer.ElapsedMilliseconds<500,"Replacement retries are bounded while another process retains its lock");
                Assert(consumer.LastError.StartsWith("status: "),"Exhausted rename retries report contention without throwing");
                Assert(File.ReadAllText(path)==previous,"Failed atomic replacement preserves prior complete heartbeat");
                Assert(Directory.GetFiles(directory,"*.tmp").Length==0,"Failed replacement removes temporary file");
            }
            finally { blocker.StandardInput.WriteLine("release"); blocker.WaitForExit(); }
        }
        consumer.Publish(now.AddSeconds(4),"2017.4.40f1",true,true,false,12,true);
        Assert(File.ReadAllText(path).Contains("submitted_pairs: 12\n") && consumer.LastError=="","Next heartbeat recovers after transient contention");
        using (var blocker=ExternalStatusLock(directory,"release-on-temp"))
        {
            consumer.Publish(now.AddSeconds(5),"2017.4.40f1",true,true,false,13,true);
            blocker.WaitForExit();
            Assert(blocker.ExitCode==0,"External reader releases lock after observing replacement temporary file");
            Assert(File.ReadAllText(path).Contains("submitted_pairs: 13\n") && consumer.LastError=="","Atomic retry succeeds when reader releases during retry window");
        }
    }
    static void LockStatus(string directory,string mode)
    {
        using (var input=new FileStream(Path.Combine(directory,"injector-status.yaml"),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Console.WriteLine("locked"); Console.Out.Flush();
            if (mode=="hold") Console.ReadLine();
            else
            {
                var timer=Stopwatch.StartNew();
                while (Directory.GetFiles(directory,"injector-status.yaml.*.tmp").Length==0)
                {
                    if (timer.ElapsedMilliseconds>2000) throw new TimeoutException("No replacement attempt observed.");
                    Thread.Sleep(1);
                }
                Thread.Sleep(10);
            }
        }
    }
}

sealed class MoonFixture : UnityEngine.Behaviour { public UnityEngine.Transform Cloud; }
