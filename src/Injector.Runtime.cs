using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using Ugevr;
using UnityEngine;

// Unity owns the callback cadence. Each adapter owns its native resources
// and supplies the retirement operation for this activation.
public partial class Injector
{
    readonly EngineCallbacks callbacks = new EngineCallbacks();

#if UGEVR_UNITY52
    // A callback may arrive inside Camera.Render. Invalidate the token now,
    // then let the owner unwind and revalidate before submitting either eye.
    void OnLevelWasLoaded(int level) => SceneManager.LevelLoaded();
#endif

    void Awake()
    {
        try
        {
            PreserveManager();
            var args = Environment.GetCommandLineArgs();
            eyeFarClip = EyeFarClipLimit.Parse(args);
            singleViewScript = SingleViewScript.Parse(args);
            StartRuntime(args);
            // DREDGE can terminate its own process before every component receives
            // OnApplicationQuit. Listen for Unity's non-cancellable notification too.
            if (IntPtr.Size == 4 && Application.productName == "DREDGE" &&
                Environment.GetEnvironmentVariable("UGEVR_FRAME_STANDALONE") == "1")
            {
                quitEvent = typeof(Application).GetEvent("quitting");
                if (quitEvent != null) quitEvent.AddEventHandler(null, new Action(OnApplicationQuit));
            }
        }
        catch (Exception error) { Logger.LogError(error); }
    }

    RuntimeAutoDetect.Srp srpSelection;
    bool automaticHud;
    readonly RuntimeAutoDetect.Telemetry autoTelemetry = new RuntimeAutoDetect.Telemetry();

    string Preference(string section, string key, string description) =>
        Config.Bind(section, key, "auto", description).Value.Trim();

    ResolvedSession ResolveSession(SessionRoute route)
    {
        bool gamePreset = route.Name == SessionRoute.OpenVr && !String.IsNullOrEmpty(RuntimeSettings.Read(GamePreset.EnvironmentKey));
        bool eyeTracked = RuntimeAutoDetect.Enabled(RuntimeSettings.Read("UGEVR_FOVEATED_EYE_TRACKED") ??
            Preference("FoveatedRendering", "EyeTracked",
            "auto, true or false. Use OpenXR gaze with active foveation, otherwise use centered fixed shading."), true);
        float gazeDirtyThreshold = Config.Bind("FoveatedRendering", "DirtyThreshold", FoveatedRenderingConfig.DefaultDirtyThreshold,
            "Minimum UV distance from the last shading-rate image center before updating it (0 to 0.1).").Value;
        var options = new ResolvedSession(route,
            (kind, frame) => BindPerformancePreset(route, kind, frame, gamePreset),
            eyeTracked, gazeDirtyThreshold, log: message => Logger.LogInfo(message));
        frameTimeMetricsPath = options.MetricsPath;
        return options;
    }


    bool QuickSettingsEnabled()
    {
        return resolved.QuickSettings ||
            Config.Bind("Input", "EnableQuickSettings", false,
                "Open Quick Settings with F10, both OpenXR primary buttons or OpenVR left stick click + right menu.").Value;
    }

    EyeClipLimits BindEyeClips(string requested, bool gamePreset, out string report)
    {
        float configured = Config.Bind("Rendering", "EyeNearClipLimitMeters", 0f,
            "Optional upper limit for the eye near clip in meters. Zero keeps the game's plane. Smaller distances can reduce depth precision.").Value;
        return new EyeClipLimits(EyeClipLimit.Select(requested, gamePreset, configured, out report),
            eyeFarClip == null ? 0 : eyeFarClip.Meters);
    }

    ConfigEntry<float> trackingScale;
    ConfigEntry<bool> trackingTilt;

    void BindTracking()
    {
        trackingScale = Config.Bind("Tracking", "UnitsPerMeter", 1f, "Game world units per physical meter.");
        trackingTilt = Config.Bind("Tracking", "RetainGamePitchAndRoll", openXRRequested,
            "Keep game camera pitch and roll in the tracking anchor.");
        unitsPerMeter = trackingScale.Value;
        retainGameTilt = trackingTilt.Value;
        if (!(unitsPerMeter > 0 && unitsPerMeter <= float.MaxValue))
            throw new ArgumentException("UnitsPerMeter must be finite and greater than zero.");
    }

    CameraViewport BindViewport()
    {
        return CameraViewport.Parse(Config.Bind("Rendering","CameraViewport","",
            "Optional exact display,x,y,width,height in normalized desktop coordinates. Empty uses automatic selection. Restart required.").Value,
            Config.Bind("Rendering","CameraStack","",
            "Optional scene,viewmodel camera names. Requires CameraViewport and a depth-only child. Restart required.").Value);
    }

    SrpCameraPass BindCameraPass()
    {
        bool urp = srpSelection.Universal, hdrp = srpSelection.HighDefinition;
        if (!urp && !hdrp && resolved.Route.Name == SessionRoute.OpenVr) return null;
        // The dedicated SRP 7 passes are version-pinned. Other OpenVR
        // players use the coordinator's general SRP stereo path.
        bool automatic = srpSelection.AutomaticPass;
        if (automatic && !openXRRequested && Application.unityVersion != SessionRoute.CameraUnityVersion)
            return null;
        var selected = viewport ?? (automatic ? CameraViewport.Parse("0,0,0,1,1") : null);
        string refusal = SessionRoute.CameraPassRefusal(resolved.Route.Name, urp, hdrp, selected != null,
            viewport != null && viewport.Stacked, (portalMode == null && overlaySettings.CaptureOverlayCanvases) || useEyeCullingMatrix ||
            restoreBorrowedCameraCurrent || useDesktopJitter || outerTaa != null, portal: portalMode != null);
        if (automatic && !openXRRequested && refusal.Length != 0) return null;
        if (refusal.Length != 0) throw new InvalidOperationException(refusal);
        if (selected != null && selected.Stacked && Application.unityVersion != SessionRoute.CameraUnityVersion)
            throw new InvalidOperationException("Stacked camera rendering requires Unity " + SessionRoute.CameraUnityVersion + ".");
        SrpCameraPass pass;
        try { pass = CreateCameraPass(urp); }
        catch (Exception error) when (automatic && !openXRRequested)
        {
            Logger.LogWarning("Dedicated SRP camera pass unavailable. Using general stereo path. " + error.Message);
            return null;
        }
        viewport = selected;
        viewport.UniversalStack = urp;
        return pass;
    }

    SrpCameraPass CreateCameraPass(bool urp)
    {
        if (urp) return new UniversalCameraPass();
        return new HighDefinitionCameraPass
        {
            ResetHistoryOnFrameGap = Config.Bind("Rendering","ResetHdrpHistoryOnFrameGap",false,
                "Restart HDRP post-processing histories on private TAA cameras after missed Unity frames. Can reduce temporal smoothing and reset exposure.").Value
        };
    }

    void BindStereoHud()
    {
        bool eligible = resolved.Pipeline.IsBuiltIn && !srpSelection.Universal && !srpSelection.HighDefinition &&
            !overlaySettings.DepthSlice && !overlaySettings.CopyPanelOnly && overlaySettings.PanelClipping == UiPanelClipping.None &&
            singleViewScript == null && eyeFarClip == null && !resolved.Route.DisableEyeHdr &&
            OverlayStartup.CanCopyTextures;
        var hud = new RuntimeAutoDetect.Hud(
            Preference("UI", "CaptureScreenUiMode", "auto, on or off. Project safe Built-in screen-space HUDs into both eyes."),
            Preference("UI", "CaptureOverlayCanvases", "auto, true or false. Borrow screen overlay canvases and restore desktop state."),
            Preference("UI", "CaptureScreenCameraCanvases", "auto, true or false. Project screen-space Canvas roots and dedicated orthographic NGUI cameras in a cropped Built-in stereo UI pass."),
            OverlayStartup.AutomaticHudEligible(eligible, portalMode != null));
        // Portal passes render directly into the window sources on every pipeline.
        // The isolated stereo screen-camera pass is only used outside a portal.
        portalScreenCanvases = portalMode != null && hud.Screen;
        automaticHud = hud.Automatic;
        overlaySettings.CaptureScreenCameraCanvases = portalMode == null && hud.Screen;
        overlaySettings.CaptureOverlayCanvases = hud.Overlay && (portalMode != null || !openXRRequested || hud.Screen);
        overlaySettings.OverlayAfterImageEffects |= overlaySettings.CaptureScreenCameraCanvases;
        overlaySettings.OverlayPlaneMeters=Config.Bind("UI","OverlayPlaneDistanceMeters",2f,"Experimental overlay camera plane distance in physical meters; bounded by game camera clipping.").Value;
        overlaySettings.OverlayWidthMeters=Config.Bind("UI","OverlayPanelWidthMeters",1.8f,"Experimental common physical panel width; desktop aspect/layout retained independently of game FOV.").Value;
        if (openXRRequested && !overlaySettings.CaptureScreenCameraCanvases) return;
        overlaySettings.OverlayIsolationLayer=Config.Bind("UI","OverlayIsolationLayer",-1,"-1 selects an unused unnamed layer. Explicit 8..31 may borrow a named layer only while no loaded scene object, including inactive objects, occupies it.").Value;
        overlaySettings.OverlaySceneScanLimit=Config.Bind("UI","OverlaySceneScanLimit",OverlayLayerInventory.DefaultScanLimit,"Per-query object inspection bound for UI layer inventory and exclusivity. Explicit range 100000..1000000; incomplete inventories reject borrowing. Unity still allocates each complete query result.").Value;
    }

    void RefuseAutomaticHud(Exception error)
    {
        automaticHud = false;
        overlaySettings.CaptureOverlayCanvases = overlaySettings.CaptureScreenCameraCanvases = false;
        Logger.LogWarning("Automatic HUD capture unavailable. " + error.Message);
    }

    void Update()
    {
#if UGEVR_MONO_D3D12
        if (mono12 != null) { callbacks.Update(); return; }
#endif
        if (!callbacks.Update() || !callbacks.EnterWork()) return;
        try
        {
            PrepareDesktop();
            if (openXRRequested)
            {
                if (!stopXR && openXR != null)
                {
                    ReadOpenXrKeyboard();
                    if (!stopXR) UpdateAutoXrInput();
                }
            }
            else UpdateOpenVr();
            TickAgentContext();
        }
        catch (Exception error)
        {
            if (openXRRequested) FailStandalone(error);
            else Fail(error);
        }
        finally { callbacks.LeaveWork(); }
    }

    void ReportAutoDetection()
    {
        string shading = RuntimeAutoDetect.VrsMode(vrsCamera?.Host, resolved.Pipeline.Supported);
        if (!autoTelemetry.Update(resolved.Pipeline, srpCoordinator?.Active == true,
            HasActiveInput ? nativeInputHost.Profile : NativeInputRoutingProfile.Disabled, overlaySettings, shading)) return;
        if (shading != "pending") resolved.ReportVrs(shading != "off", vrsPolicy?.Active == true);
        Logger.LogInfo("SESSION_AUTO " + autoTelemetry.Fields);
        var reporter = session ?? frameOpenXr;
        if (reporter != null) reporter.FeatureSummary = AutoSummary;
    }

    string AutoSummary() => autoTelemetry.Summary(resolved.Summary());

    void LateUpdate()
    {
#if UGEVR_MONO_D3D12
        if (mono12 != null) { PumpD3D12(); return; }
#endif
        D3D11VrsCamera.PumpPendingCleanup();
        if (callbacks.Running)
        {
            ObserveFrameTime();
            ReportAutoDetection();
        }
        if (openXRRequested) { PumpOpenXR(); return; }
        if (!callbacks.EnterWork()) return;
        try
        {
            TryEarlyPose();
            if (pairTiming.Start != 0 && pairTiming.LateUpdateAt == 0)
                pairTiming.LateUpdateAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        catch (Exception error) { Fail(error); }
        finally { callbacks.LeaveWork(); }
    }

    partial void SetDesktopLoop(bool install);
#if !UGEVR_LEGACY_UNITY
    void SuppressDesktopAfterLateUpdate()
    {
        if (desktopSuppression == null || !desktopSuppression.Pending || !callbacks.EnterWork()) return;
        try
        {
            // Check once without waiting or advancing the pose scheduler.
            // On legacy runtimes without PlayerLoop, only suppress while EndFrames
            // is running so WaitForEndOfFrame restores camera.enabled before next FixedUpdate.
            if (openXRRequested ? (stopXR || !desktopLoopInstalled) :
                !active || !runtimeReady || tracking.Paused || draining || quitting ||
                (!desktopLoopInstalled && !endFramesRunning) ||
                (!schedule.AwaitingPose && (!schedule.AwaitingSubmit || !TryReadCompletedSubmit(out _))))
                desktopSuppression.Restore();
            else desktopSuppression.BeforeDesktop(SelectCamera(), displayTransitions.Flat);
        }
        catch (Exception error)
        {
            if (openXRRequested) FailStandalone(error);
            else Fail(error);
        }
        finally { callbacks.LeaveWork(); }
    }

    // MonoBehaviour execution order applies to both Update and LateUpdate.
    // Use the player loop on Unity 2019.3+ to run after all LateUpdates and before any FixedUpdates.
    // On older OpenVR runtimes without UnityEngine.LowLevel.PlayerLoop (e.g. Unity 2017.4),
    // fall back to Application.onBeforeRender (invoked strictly post-LateUpdate / pre-Camera.Render,
    // never by Canvas.ForceUpdateCanvases) paired with unconditional WaitForEndOfFrame restoration.
    bool desktopLoopInstalled, desktopLoopUnavailable, desktopBeforeRenderHooked, endFramesRunning;

    partial void SetDesktopLoop(bool install)
    {
        if (desktopSuppression == null) return;
        if (!install)
        {
            if (desktopBeforeRenderHooked)
            {
                Application.onBeforeRender -= SuppressDesktopAfterLateUpdate;
                desktopBeforeRenderHooked = false;
            }
            if (desktopLoopInstalled)
            {
                try { DesktopPlayerLoop.Set(false, null, null, Logger.LogWarning); }
                catch (Exception error) { Logger.LogWarning("Desktop player loop cleanup failed: " + error.Message); }
                desktopLoopInstalled = false;
            }
            return;
        }
        if (desktopLoopInstalled || desktopBeforeRenderHooked) return;
        if (!desktopLoopUnavailable)
        {
            try
            {
                if (DesktopPlayerLoop.Set(true, RestoreDesktopBeforeGameplay, SuppressDesktopAfterLateUpdate, Logger.LogWarning))
                {
                    desktopLoopInstalled = true;
                    return;
                }
            }
            catch (TypeLoadException) { desktopLoopUnavailable = true; }
            catch (MissingMethodException) { desktopLoopUnavailable = true; }
            catch (MissingFieldException) { desktopLoopUnavailable = true; }
            catch (FileNotFoundException) { desktopLoopUnavailable = true; }
            if (desktopLoopUnavailable && !openXRRequested)
                Logger.LogInfo("Desktop suppression PlayerLoop API unavailable on this Unity runtime; using Application.onBeforeRender fallback.");
        }
        if (!openXRRequested)
        {
            Application.onBeforeRender += SuppressDesktopAfterLateUpdate;
            desktopBeforeRenderHooked = true;
        }
    }

#endif
    void RestoreDesktopBeforeGameplay()
    {
        if (desktopSuppression == null) return;
        try { desktopSuppression.BeforeUpdate(); }
        catch (Exception error)
        {
            if (openXRRequested) FailStandalone(error);
            else Fail(error);
        }
    }

    IEnumerator EndFrames(long epoch)
    {
        var end = new WaitForEndOfFrame();
#if !UGEVR_LEGACY_UNITY
        endFramesRunning = true;
#endif
        try
        {
            while (callbacks.Running)
            {
                yield return end;
                RestoreDesktopBeforeGameplay();
                if (!callbacks.EndFrame(epoch) || !callbacks.EnterWork()) yield break;
                try { Tick(); }
                catch (Exception ex) { Fail(ex); }
                finally { callbacks.LeaveWork(); }
            }
        }
        finally
        {
#if !UGEVR_LEGACY_UNITY
            endFramesRunning = false;
#endif
            RestoreDesktopSuppressionSafely();
        }
    }

    void OnApplicationPause(bool paused)
    {
        if (paused)
        {
            RestoreStereoCamera();
            RestoreOpenXrHdrpSessionQuality();
        }
#if !UGEVR_NO_SHADOW_REUSE
        try { builtInShadowReuse?.InvalidateActiveCapture(); }
        catch(Exception error) { Logger.LogError(error); }
#endif
        try { desktopSuppression?.SetPaused(paused); }
        catch(Exception error) { Logger.LogError(error); }
        PausePerformance(paused);
    }

    System.Reflection.EventInfo quitEvent;

    void UnsubscribeQuit()
    {
        if (quitEvent == null) return;
        quitEvent.RemoveEventHandler(null, new Action(OnApplicationQuit));
        quitEvent = null;
    }

    void OnApplicationQuit()
    {
        UnsubscribeQuit();
        if (session != null && session.ApplicationQuit) return;
        if (session != null) session.ApplicationQuit = true;
        try
        {
            if(orderedCloudShutdown && cloudGuard!=null) cloudGuard.PrepareForQuit();
        }
        catch(Exception error) { Logger.LogError("Ordered Outer Wilds shutdown failed: "+error); }
        finally { StopOwnedWork(); }
    }
    void OnDestroy() { UnsubscribeQuit(); StopOwnedWork(); }
    void OnEnable()
    {
        // Only a suspended OpenVR session may resume. Standalone stops
        // are terminal, even if the render thread still owes a fence.
        bool resumed = callbacks.Resume();
        if (callbacks.Running) SetDesktopLoop(true);
        if (!resumed || !callbacks.EnterWork()) return;
        try
        {
            StartFrameServices(InitializeNativeInputHost);
            if (runtimeReady) StartCoroutine(EndFrames(callbacks.Epoch));
            Publish(true);
        }
        catch (Exception error) { Fail(error); }
        finally { callbacks.LeaveWork(); }
    }

    void OnDisable()
    {
#if UGEVR_UNITY55
        PlayerWindowFocus.Report(false);
#endif
        RestoreDesktopSuppressionSafely();
        SetDesktopLoop(false);
#if UGEVR_MONO_D3D12
        if (mono12 != null) { if (!callbacks.Stop()) callbacks.RetryDrain(); }
        else
#endif
        if (openXRRequested) StopOpenXR();
        else StopOpenVr(false);
    }

    void StopOpenVr(bool final)
    {
        if (callbacks.Running)
        {
            active = false;
            ClosePoseHost();
        }
        if (final) callbacks.Stop();
        else callbacks.Suspend();
    }

    void StopOwnedWork()
    {
        RestoreDesktopSuppressionSafely();
        SetDesktopLoop(false);
#if UGEVR_MONO_D3D12
        if (mono12 != null) { if (!callbacks.Stop()) callbacks.RetryDrain(); }
        else
#endif
        if (openXRRequested) StopOpenXR();
        else StopOpenVr(true);
        if (!FrameTimeTracker.DrainAsyncWrites(2000))
            Logger.LogWarning("Frame time async write pending at shutdown.");
    }
}

#if !UGEVR_LEGACY_UNITY
namespace Ugevr
{
    // Isolated in its own type so Unity 2017.4-2019.2 runtimes that lack
    // UnityEngine.LowLevel.PlayerLoop never fail JIT while compiling Injector.
    internal static class DesktopPlayerLoop
    {
        sealed class RestoreDesktopCamera { }
        sealed class SuppressDesktopCamera { }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Set(bool install, Action restore, Action suppress, Action<string> warn)
        {
            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            var phases = loop.subSystemList ?? new UnityEngine.LowLevel.PlayerLoopSystem[0];
            int early = Array.FindIndex(phases, phase => phase.type == typeof(UnityEngine.PlayerLoop.EarlyUpdate));
            int late = Array.FindIndex(phases, phase => phase.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate));
            if (install && (early < 0 || late < 0))
            {
                if (warn != null)
                    warn("Desktop suppression requires the EarlyUpdate and PreLateUpdate player loop phases.");
                return false;
            }
            if (early >= 0) SetPhase(ref phases[early], typeof(RestoreDesktopCamera),
                install && restore != null ? new UnityEngine.LowLevel.PlayerLoopSystem.UpdateFunction(restore) : null, true);
            if (late >= 0) SetPhase(ref phases[late], typeof(SuppressDesktopCamera),
                install && suppress != null ? new UnityEngine.LowLevel.PlayerLoopSystem.UpdateFunction(suppress) : null, false);
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
            return install;
        }

        static void SetPhase(ref UnityEngine.LowLevel.PlayerLoopSystem phase, Type type,
            UnityEngine.LowLevel.PlayerLoopSystem.UpdateFunction callback, bool first)
        {
            var steps = new List<UnityEngine.LowLevel.PlayerLoopSystem>(phase.subSystemList ?? new UnityEngine.LowLevel.PlayerLoopSystem[0]);
            steps.RemoveAll(step => step.type == type);
            if (callback != null)
                steps.Insert(first ? 0 : steps.Count, new UnityEngine.LowLevel.PlayerLoopSystem { type = type, updateDelegate = callback });
            phase.subSystemList = steps.ToArray();
        }
    }
}
#endif
