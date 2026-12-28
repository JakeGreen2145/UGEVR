using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)]
    static extern ulong GetFencedDrainGeneration();

    SessionCommand resizing;

    // Update runs on the frame owner, outside camera borrowing, input routing and pose callbacks.
    // Keep the command pending across Event 3 so disable and newer revisions can supersede it.
    bool ApplyHotReload()
    {
        if (pending.RenderScale == null && pending.Components == null) return false;
        // Finish a queued pose and its stereo submission before changing native frame state.
        if (draining || (pending.RenderScale!=null && phase!=0)) return true;
        try
        {
            if (!active || quitting || !callbacks.Running || tracking.Paused)
                throw new InvalidOperationException("Live reload requires an active VR session.");
            if (pending.Components != null) ReloadComponents(pending.Components);
            else
            {
                uint width=0, height=0;
                system.GetRecommendedRenderTargetSize(ref width,ref height);
                var next=new EyeTargetSize(width,height,pending.RenderScale,Math.Min(16384,SystemInfo.maxTextureSize));
                if (dynamicEyes != null) DisableDynamicEyes("live render scale reload");
                if (targets.Request(next,TargetsIntact(targets.Current,targets.Size),generation+1,true))
                {
                    resizing=pending;
                    renderActivity.Interrupt();
                    if (runtimePacing!=null) runtimePacing.Suspend();
                    BeginDrain();
                    Publish(true);
                    return true;
                }
                renderScale=next.Scale;
                session.EyeTarget=next;
            }
        }
        catch (Exception error)
        {
            // A failure while issuing the drain itself leaves native ownership uncertain.
            if (resizing!=null) { Fail(error); return true; }
            FinishReload(error);
            return true;
        }
        FinishReload(null);
        return true;
    }

    void FinishReload(Exception error)
    {
        session.AcknowledgeReload(pending,error);
        pending=null;
        Publish(true);
    }

    bool CompleteLiveResize(ulong acknowledged)
    {
        if (resizing==null) return false;
        var command=resizing;
        resizing=null;
        ++generation;
        frameId=0;
        skippedSkewedPairs=0;
        mirrorQueued=handoffQueued=claimHandoff=false;
        waitedLeft=waitedRight=IntPtr.Zero;
        // Even an allocation failure resumes the old eyes in a fresh render generation.
        if (active && !quitting) NotifyEyeResize(acknowledged-1);
        if (pending!=command || !active || quitting)
        {
            targets.Cancel();
            return true;
        }
        Exception failure=null;
        try
        {
            // Older bridges acknowledge native release only. They can still swap back
            // to the retained pair, but may never free it without a matching GPU fence.
            Action<EyeTargetSet> release=null;
            try { if (GetFencedDrainGeneration()==acknowledged) release=ReleaseTargets; }
            catch (EntryPointNotFoundException) { }
            if (!targets.Complete(acknowledged,AllocateLiveTargets,TargetsIntact,release))
                throw new InvalidOperationException("Eye target drain generation mismatch.");
            session.EyeTarget=targets.Size;
            renderScale=targets.Size.Scale;
        }
        catch (Exception error)
        {
            targets.Cancel();
            if (!TargetsIntact(targets.Current,targets.Size)) { Fail(error); return true; }
            failure=error;
        }
        nextSizeCheck=Time.realtimeSinceStartup+1;
        FinishReload(failure);
        return true;
    }

    EyeTargetSet AllocateLiveTargets(EyeTargetSize size)
    {
        var set=AllocateTargets(size);
        try
        {
            if (!TargetsIntact(set,size)) throw new InvalidOperationException("Invalid replacement eye targets.");
            return set;
        }
        catch { ReleaseTargets(set); throw; }
    }

    bool TargetsIntact(EyeTargetSet set,EyeTargetSize size)
    {
        for (int i=0;i<2;i++)
        {
            if (!Intact(set.Eyes[i],size) ||
                (overlaySettings.CaptureBeforeUi && !Intact(set.BeforeUi[i],size)) ||
                (overlaySettings.CaptureUncroppedUi && !Intact(set.Uncropped[i],size))) return false;
        }
        if (captureOpaqueLeft && !Intact(set.Opaque,size)) return false;
        var left=set.Eyes[0].GetNativeTexturePtr();
        var right=set.Eyes[1].GetNativeTexturePtr();
        return left!=IntPtr.Zero && right!=IntPtr.Zero && left!=right;
    }

    static void ReleaseTargets(EyeTargetSet set)
    {
        foreach (var eye in set.Eyes) if (eye!=null) { eye.Release(); Destroy(eye); }
        foreach (var copy in set.BeforeUi) if (copy!=null) { copy.Release(); Destroy(copy); }
        foreach (var copy in set.Uncropped) if (copy!=null) { copy.Release(); Destroy(copy); }
        if (set.Opaque!=null) { set.Opaque.Release(); Destroy(set.Opaque); }
    }

    void BindProfileOverlay()
    {
        if (!session.Available) return;
        var settings=new Dictionary<string,string>();
        foreach (string key in LiveComponents.Overlay)
        {
            string value=Environment.GetEnvironmentVariable("UGEVR_"+key);
            if (value!=null) settings.Add(key,LiveComponents.Validate(key,value));
        }
        if (settings.Count!=0) ReloadComponents(settings);
    }

    void ReportLiveComponents()
    {
        var values=session.LiveSettings;
        values.Clear();
        if (overlaySettings.CaptureOverlayCanvases)
        {
            ReportMeters("Rendering_OverlayPlaneDistanceMeters",overlaySettings.OverlayPlaneMeters);
            ReportMeters("Rendering_OverlayPanelWidthMeters",overlaySettings.OverlayWidthMeters);
            if (universal==null && highDefinition==null && ViewmodelPass.BuiltIn && !overlaySettings.DepthSlice &&
                !overlaySettings.CopyPanelOnly && overlaySettings.PanelClipping==UiPanelClipping.None)
                values["Rendering_OverlayFollow"]=(quickHudPlacement ?? overlayPlacement)?.Fixed==true ? "fixed" : "head";
        }
        if (motionFault || nativeInputHost==null || !nativeInputHost.Active) return;
        if (motion.Movement!="off" && nativeInputHost.Motion!=null) values["Motion_Movement"]=motion.Movement;
        var comfort=QuickComfort;
        if (comfort==null || !comfort.Enabled) return;
        values["Motion_Turn"]=comfort.TurnMode.ToString().ToLowerInvariant();
        values["Motion_SnapDegrees"]=comfort.Config.SnapAngleDegrees.ToString("R",CultureInfo.InvariantCulture);
        values["Motion_SmoothDegreesPerSecond"]=comfort.Config.SmoothTurnDegreesPerSecond.ToString("R",CultureInfo.InvariantCulture);
    }

    void ReportMeters(string key,double meters)
    {
        if (meters>=.25 && meters<=5)
            session.LiveSettings[key]=((float)meters).ToString("R",CultureInfo.InvariantCulture);
    }

    void ReloadComponents(Dictionary<string,string> changes)
    {
        ReportLiveComponents();
        double plane=overlaySettings.OverlayPlaneMeters, width=overlaySettings.OverlayWidthMeters;
        var placement=quickHudPlacement;
        var comfort=QuickComfort;
        var config=comfort==null ? default(NativeInputLocomotionComfortConfig) : comfort.Config;
        string movement=motion.Movement;
        bool input=false;
        foreach (var pair in changes)
        {
            if (!session.LiveSettings.ContainsKey(pair.Key))
                throw new InvalidOperationException("Adapter unavailable for "+pair.Key);
            var value=LiveComponents.Validate(pair.Key,pair.Value);
            switch (pair.Key)
            {
                case "Rendering_OverlayFollow":
                    placement=new OverlayPanelPlacement(value=="fixed" ? OverlayPanelFollow.Fixed : OverlayPanelFollow.HeadFollow);
                    break;
                case "Rendering_OverlayPlaneDistanceMeters": plane=float.Parse(value,CultureInfo.InvariantCulture); break;
                case "Rendering_OverlayPanelWidthMeters": width=float.Parse(value,CultureInfo.InvariantCulture); break;
                case "Motion_Movement":
                    if (value=="off") throw new InvalidOperationException("Changing movement ownership requires restart.");
                    movement=value;
                    input=true;
                    break;
                case "Motion_Turn":
                    config.TurnMode=value=="snap" ? NativeInputTurnMode.Snap :
                        value=="smooth" ? NativeInputTurnMode.Smooth : NativeInputTurnMode.Off;
                    input=true;
                    break;
                case "Motion_SnapDegrees": config.SnapAngleDegrees=float.Parse(value,CultureInfo.InvariantCulture); input=true; break;
                case "Motion_SmoothDegreesPerSecond": config.SmoothTurnDegreesPerSecond=float.Parse(value,CultureInfo.InvariantCulture); input=true; break;
            }
        }
        // Stage everything before releasing the old input sample. A new owner must
        // observe neutral controls before it may emit a turn or movement.
        if (input)
        {
            var next=new MotionSettings(motion,movement,
                motion.Turn=="off" || config.TurnMode==NativeInputTurnMode.Off ? motion.Turn :
                config.TurnMode==NativeInputTurnMode.Snap ? "snap" : "smooth",
                comfort==null ? motion.SnapDegrees : config.SnapAngleDegrees,
                comfort==null ? motion.SmoothDegreesPerSecond : config.SmoothTurnDegreesPerSecond);
            // A standalone comfort controller must never acquire motion routing.
            var adapter=nativeInputHost.Motion==null ? null : new MotionInput(next);
            SuspendMotion();
            if (nativeInputHost==null || !nativeInputHost.Active)
                throw new InvalidOperationException("Input adapter stopped while releasing the prior sample.");
            if (comfort!=null) { comfort.Reset(); comfort.UpdateConfig(config); }
            nativeInputHost.Motion=adapter;
            motion=next;
        }
        overlaySettings.OverlayPlaneMeters=plane;
        overlaySettings.OverlayWidthMeters=width;
        quickHudPlacement=placement;
    }
}
