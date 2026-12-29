using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Host = Ugevr.OpenXRD3D11Host;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // Single Unity producer. Keep this object and its borrowed textures alive until TryDrain succeeds.
    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal delegate bool RecordEyes(CommandBuffer commands, Prediction prediction,
            out RenderTexture left, out RenderTexture right);
        internal enum Pass { Tick, Submitted, Skipped, Refused, Pending }

        // Only a failed snapshot observed before recording is safe to hand back
        // for recovery. Never infer the cause of an exception from a later read.
        internal sealed class HostFailed : InvalidOperationException
        {
            internal readonly Host.Status Snapshot;
            internal HostFailed(Host.Status status) : base("OpenXR host failed. " + status)
            {
                Snapshot = status;
            }
        }

        delegate void RecordEvent(CommandBuffer commands, IntPtr callback, int ticket, IntPtr token);
        readonly RecordEvent record;
        readonly Action<CommandBuffer> execute;
        readonly Host.Issue issueDelegate;
        readonly Host host;
        readonly ColorSpace? scene;
        CommandBuffer activeCommands, reusableCommands;
        Texture bootstrap;
        RenderTexture left, right;
        bool active, stopping, released;
        int issuedTick;
        int subRectWidth, subRectHeight;
        Host.Status finalStatus;
#if UGEVR_OPENXR_DEPTH
        readonly bool depthSubmissionRequested;
        OpenXrSpaceWarpAdaptiveController warpController;
        OpenXRD3D11Handoff.Frame lastPredictedFrame;
        long lastSubmittedTimestamp;
        long renderStartTicks;
        ulong lastObservedWarpGeneration;
        ulong lastObservedWarpFrame;
        int loggedWarpVersion = -1;

        internal bool DepthSubmissionRequired { get { return depthActive && depthSubmissionRequested; } }
        internal bool WarpEngaged { get { return WarpActive && warpController != null && warpController.IsEngaged; } }
        internal OpenXrSpaceWarpAdaptiveController SpaceWarpController { get { return warpController; } }

        internal OpenXrSpaceWarpDiagnostics ReadSpaceWarpDiagnostics()
        {
            return warpController != null ? warpController.ReadDiagnostics() : default(OpenXrSpaceWarpDiagnostics);
        }

        void LogSpaceWarpTransitionIfChanged()
        {
            if (warpController == null || warpController.StateVersion == loggedWarpVersion) return;
            loggedWarpVersion = warpController.StateVersion;
            Debug.Log("OPENXR_SPACE_WARP_ADAPTIVE " + warpController.ReadDiagnostics().FormatSummary());
        }

        void ConfigureSpaceWarp(OpenXrSpaceWarpMode mode, string unavailableReason)
        {
            string effectiveReason = unavailableReason;
            if (mode != OpenXrSpaceWarpMode.Off && String.IsNullOrEmpty(effectiveReason) &&
                host != null && host.DepthCheck != null && host.DepthCheck.Adjusted)
                effectiveReason = "depth_range_adjusted";
            warpController = new OpenXrSpaceWarpAdaptiveController(mode, effectiveReason);
            loggedWarpVersion = -1;
        }

        void BeginAdaptiveWarp(Prediction prediction)
        {
            if (warpController == null) return;
            warpController.BeginFrame();
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            warpController.SetRuntimeAvailability(WarpActive, WarpActive ? null : "runtime_extension_unavailable");
            if (wasActive && warpController.State != OpenXrSpaceWarpState.Active)
            {
                InvalidateWarp();
                if (warp != null) warp.ResetHistory();
            }
            if (lastPredictedFrame.Generation != 0 && lastPredictedFrame.Generation != prediction.Id.Generation)
                warpController.ResetObservedRefreshPeriod();
            double periodMs;
            if (OpenXRD3D11Handoff.TryComputeDisplayPeriodMs(lastPredictedFrame, prediction.Id, out periodMs))
                warpController.ObserveDisplayPeriodMs(periodMs);
            lastPredictedFrame = prediction.Id;
            if (warpController.Mode == OpenXrSpaceWarpMode.Auto &&
                (!(Time.timeScale > 0f) || !Application.isFocused))
                NotifyWarpPause("vr_paused");
            PollNativeWarpOutcome();
            LogSpaceWarpTransitionIfChanged();
        }

        internal void ObserveNativeWarpOutcome(Host.WarpFrameOutcome outcome, ulong generation, ulong frameNumber)
        {
            if (warpController == null || generation == 0 || frameNumber == 0) return;
            if (generation == lastObservedWarpGeneration && frameNumber == lastObservedWarpFrame) return;
            lastObservedWarpGeneration = generation;
            lastObservedWarpFrame = frameNumber;
            if (outcome == Host.WarpFrameOutcome.Rejected)
                InvalidateWarpFrame("native_motion_rejected");
        }

        internal void PollNativeWarpOutcome()
        {
            if (warpController == null) return;
            Host.WarpFrameOutcome outcome;
            ulong generation, frameNumber;
            if (host.TryReadWarpFrameOutcome(out outcome, out generation, out frameNumber))
                ObserveNativeWarpOutcome(outcome, generation, frameNumber);
        }

        internal void SampleAdaptiveWarp(RigidPose anchor, TrackingOrigin origin, double scale, bool tilt, long selection)
        {
            SampleWarp(anchor, origin, scale, tilt, selection);
            if (warpController == null || warp == null) return;
            if (sample.Continuity == 0)
            {
                string failReason = warp.LastDiscontinuityReason ?? "vr_paused";
                if (warpController.Mode == OpenXrSpaceWarpMode.Auto)
                    InvalidateWarpFrame(failReason);
                else
                    warpController.RecordFallbackOnly(failReason);
                return;
            }
            if (warp.LastSampleWasDiscontinuity && warpController.Mode == OpenXrSpaceWarpMode.Auto)
                InvalidateWarpFrame(warp.LastDiscontinuityReason ?? "camera_cut");
        }

        internal void InvalidateWarpFrame(string reason)
        {
            InvalidateWarp();
            if (warpController == null) return;
            warpController.FailClosed(reason, true);
            if (!warpController.IsEngaged && warp != null) warp.ResetHistory();
            LogSpaceWarpTransitionIfChanged();
        }

        internal void NotifyWarpPause(string reason)
        {
            if (warpController == null || warpController.Mode != OpenXrSpaceWarpMode.Auto) return;
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            warpController.FailClosed(reason ?? "vr_paused", wasActive);
            if (wasActive)
            {
                InvalidateWarp();
                if (warp != null) warp.ResetHistory();
            }
            LogSpaceWarpTransitionIfChanged();
        }

        internal void NotifyWarpFault(string reason)
        {
            InvalidateWarpFrame(reason ?? "submission_fault");
        }

        internal void ResetWarpFaultCircuitBreaker()
        {
            if (warpController == null) return;
            warpController.ResetFaultCircuitBreaker();
            LogSpaceWarpTransitionIfChanged();
        }

        partial void OverrideWarpFrameTimingMs(ref double effectiveMs);

        internal void ObserveWarpFrameTiming(double frameDurationMs, double refreshPeriodMs = 0.0)
        {
            if (warpController == null) return;
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            var nextState = warpController.EvaluateFrame(frameDurationMs, refreshPeriodMs);
            if (wasActive && nextState != OpenXrSpaceWarpState.Active)
            {
                InvalidateWarp();
                if (warp != null) warp.ResetHistory();
            }
            LogSpaceWarpTransitionIfChanged();
        }
#endif

        internal void SetSubRect(int width, int height)
        {
            subRectWidth = width > 0 && height > 0 ? width : 0;
            subRectHeight = width > 0 && height > 0 ? height : 0;
        }

        static Delegate Bind(Type owner, string name, bool isStatic, Type signature, params Type[] parameters)
        {
            var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
            var method = owner.GetMethod(name, flags, null, parameters, null);
            if (method == null || method.ReturnType != typeof(void))
                throw new NotSupportedException("OpenXR D3D11 requires Unity " + owner.Name + "." + name +
                    ". Use a Unity version with command-buffer plugin event data and immediate execution.");
            return Delegate.CreateDelegate(signature, method);
        }

        internal OpenXRD3D11Scheduler(string trustedLoader, Texture deviceTexture, int dxgiFormat,
            bool allowSrgbFallback = false
#if UGEVR_OPENXR_DEPTH
            , DepthSettings? depth = null
#endif
            , bool spaceWarp = false)
#if UGEVR_OPENXR_DEPTH
            : this(trustedLoader, deviceTexture, dxgiFormat, allowSrgbFallback, depth,
                spaceWarp ? OpenXrSpaceWarpMode.Always : OpenXrSpaceWarpMode.Off, null)
        {
        }

        internal OpenXRD3D11Scheduler(string trustedLoader, Texture deviceTexture, int dxgiFormat,
            bool allowSrgbFallback, DepthSettings? depth, OpenXrSpaceWarpMode spaceWarpMode,
            string spaceWarpUnavailableReason = null)
#endif
        {
            // Resolve both entry points before reserving the module's only host slot.
            record = (RecordEvent)Bind(typeof(CommandBuffer), "IssuePluginEventAndData", false,
                typeof(RecordEvent), typeof(IntPtr), typeof(int), typeof(IntPtr));
            execute = (Action<CommandBuffer>)Bind(typeof(Graphics), "ExecuteCommandBuffer", true,
                typeof(Action<CommandBuffer>), typeof(CommandBuffer));
            issueDelegate = IssueActive;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new NotSupportedException("OpenXR D3D11 requires Unity running on Direct3D 11.");
            if (!deviceTexture) throw new ArgumentException("A live D3D11 bootstrap texture is required.");
            bootstrap = deviceTexture;
            // A non-sRGB render target alone says nothing about the project's scene values.
            if (allowSrgbFallback && dxgiFormat == 28)
            {
                var activeSpace = QualitySettings.activeColorSpace;
                if (activeSpace == ColorSpace.Linear || activeSpace == ColorSpace.Gamma) scene = activeSpace;
            }
#if UGEVR_OPENXR_DEPTH
            var resolvedDepth = depth ?? new DepthSettings(Environment.GetCommandLineArgs());
            depthSubmissionRequested = dxgiFormat == 28 && resolvedDepth.Requested;
            bool requestHostWarp = spaceWarpMode != OpenXrSpaceWarpMode.Off && String.IsNullOrEmpty(spaceWarpUnavailableReason);
#endif
            host = new Host(trustedLoader, bootstrap.GetNativeTexturePtr(), dxgiFormat,
                scene == ColorSpace.Linear, scene == ColorSpace.Gamma
#if UGEVR_OPENXR_DEPTH
                , resolvedDepth
                , requestHostWarp);
            ConfigureSpaceWarp(spaceWarpMode, spaceWarpUnavailableReason);
#else
                , spaceWarp);
#endif
        }

        internal bool Read(out Host.Status status)
        {
            if (!released) return host.Read(out status);
            status = finalStatus;
            return true;
        }

        // LateUpdate may race either event in the previous command buffer.
        // Bound the rendezvous in case Unity has buffered or dropped that work.
        internal bool ReadForPump(out Host.Status status)
        {
            bool ready = Read(out status);
            if (issuedTick == 0 || stopping || released ||
                (ready && (status.State == Host.Phase.Failed || status.Tick >= issuedTick))) return ready;
            host.WaitTick(issuedTick);
            return Read(out status) && (status.State == Host.Phase.Failed || status.Tick >= issuedTick);
        }

        static IntPtr Pointer(RenderTexture eye, Prediction prediction)
        {
            if (!eye || !eye.IsCreated() || eye.width != prediction.Width || eye.height != prediction.Height)
                return IntPtr.Zero;
            return eye.GetNativeTexturePtr();
        }

        void IssueActive(IntPtr callback, int ticket, IntPtr data)
        {
            record(activeCommands, callback, ticket, data);
        }

        void TickAndExecute(CommandBuffer commands, Host.Issue issue)
        {
            if (!host.Tick(issue))
                throw new InvalidOperationException("OpenXR tick refused. Read host status and drain.");
            ++issuedTick;
            execute(commands);
        }

        Pass RecordFrame(CommandBuffer commands, Host.Issue issue, RecordEyes render)
        {
            Prediction prediction;
            if (!host.Take(out prediction)) return Pass.Tick;

            // A new prediction proves the previous pair has been resolved or abandoned.
            left = right = null;
            subRectWidth = subRectHeight = 0;
            IntPtr l = IntPtr.Zero, r = IntPtr.Zero;
            try
            {
#if UGEVR_OPENXR_DEPTH
                BeginDepth(prediction);
                BeginAdaptiveWarp(prediction);
                renderStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                if (render != null && render(commands, prediction, out left, out right))
                {
                    l = Pointer(left, prediction);
                    r = Pointer(right, prediction);
                }
            }
            catch
            {
#if UGEVR_OPENXR_DEPTH
                InvalidateWarpFrame("render_exception");
#endif
                commands.Clear();
                host.Skip(issue, prediction.Id);
                TickAndExecute(commands, issue);
                throw;
            }

            if (l == IntPtr.Zero || r == IntPtr.Zero || l == r)
            {
#if UGEVR_OPENXR_DEPTH
                NotifyWarpPause("frame_skipped");
#endif
                commands.Clear();
                return host.Skip(issue, prediction.Id) ? Pass.Skipped : Pass.Refused;
            }
            // Unity may back a linear ARGB32 view with RGBA8 typeless storage.
            bool linearRGBA8 = left.format == RenderTextureFormat.ARGB32 && !left.sRGB &&
                               right.format == RenderTextureFormat.ARGB32 && !right.sRGB;
            bool validScene = !scene.HasValue || (linearRGBA8 && QualitySettings.activeColorSpace == scene.Value);
#if UGEVR_OPENXR_DEPTH
            if (depthActive)
            {
                if (linearRGBA8 && validScene &&
                    SubmitDepth(issue, prediction.Id, l, r)) return Pass.Submitted;
            }
            else
#endif
            if (validScene &&
                host.Submit(issue, prediction.Id, l, r, linearRGBA8, subRectWidth, subRectHeight)) return Pass.Submitted;
#if UGEVR_OPENXR_DEPTH
            InvalidateWarpFrame("submission_refused");
#endif
            commands.Clear();
            return Pass.Refused;
        }

        internal Pass Pump(RecordEyes render)
        {
            if (active || stopping) throw new InvalidOperationException("Cannot pump during a pass or shutdown.");
            // A later tick abandons any unresolved prediction. Do not queue it
            // while the previous buffer (including its final tick) is in flight.
            Host.Status observed;
            if (issuedTick != 0)
            {
                if (!ReadForPump(out observed)) return Pass.Pending;
                if (observed.State == Host.Phase.Failed)
                    throw new HostFailed(observed);
                if (observed.Tick != issuedTick)
                    throw new InvalidOperationException("OpenXR tick owner changed.");
#if UGEVR_OPENXR_DEPTH
                PollNativeWarpOutcome();
#endif
            }
            active = true;
            try
            {
                if (reusableCommands == null) reusableCommands = new CommandBuffer();
                else reusableCommands.Clear();
                activeCommands = reusableCommands;
                try
                {
                    var result = RecordFrame(reusableCommands, issueDelegate, render);
                    TickAndExecute(reusableCommands, issueDelegate);
#if UGEVR_OPENXR_DEPTH
                    if (result == Pass.Submitted && warpController != null)
                    {
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        double ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        double activeMs = renderStartTicks > 0 && now > renderStartTicks ? (now - renderStartTicks) * ticksToMs : 0.0;
                        double pairMs = lastSubmittedTimestamp > 0 && now > lastSubmittedTimestamp ? (now - lastSubmittedTimestamp) * ticksToMs : 0.0;
                        lastSubmittedTimestamp = now;
                        double effectiveMs = OpenXrSpaceWarpAdaptiveController.CombineFrameTimingMs(
                            activeMs, pairMs, warpController.RefreshPeriodMs);
                        OverrideWarpFrameTimingMs(ref effectiveMs);
                        ObserveWarpFrameTiming(effectiveMs);
                    }
                    else if (result == Pass.Skipped || result == Pass.Refused)
                    {
                        lastSubmittedTimestamp = 0;
                    }
#endif
                    return result;
                }
                finally { activeCommands = null; }
            }
            catch
            {
                // Never replay an uncertain execute. The caller can still request a fresh drain.
                stopping = true;
                throw;
            }
            finally { active = false; }
        }

        // Call once per shutdown pass. A dropped drain can be retried without replaying frame work.
        internal bool TryDrain()
        {
            if (active) throw new InvalidOperationException("Cannot drain inside a scheduler pass.");
            if (released) return true;
            stopping = active = true;
            try
            {
                Host.Status status;
#if UGEVR_OPENXR_DEPTH
                bool available = host.Read(out status);
                if (available && status.State == Host.Phase.CleanupFailed) host.RefuseCleanup(status);
                if (available && status.State == Host.Phase.Drained)
#else
                if (host.Read(out status) && status.State == Host.Phase.Drained)
#endif
                {
#if UGEVR_OPENXR_DEPTH
                    host.VerifyDepthDrain();
#endif
                    if (!host.Release()) return false;
                    finalStatus = status;
                    released = true;
                    bootstrap = left = right = null;
                    if (reusableCommands != null)
                    {
                        reusableCommands.Dispose();
                        reusableCommands = null;
                    }
                    return true;
                }
                using (var commands = new CommandBuffer())
                {
                    activeCommands = commands;
                    try
                    {
                        if (!host.Stop(issueDelegate))
                            throw new InvalidOperationException("OpenXR stop refused. Keep host and plugin resident.");
                        execute(commands);
                    }
                    finally { activeCommands = null; }
                }
                return false;
            }
            finally { active = false; }
        }
    }
}
