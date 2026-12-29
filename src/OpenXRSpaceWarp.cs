using System;
using System.Runtime.InteropServices;
#if UGEVR_OPENXR_DEPTH
using UnityEngine;
using UnityEngine.Rendering;
#endif

namespace Ugevr
{
#if UGEVR_OPENXR_DEPTH
    // Globals can outlive a camera and even point at a recycled temporary.
    // Require a fresh publication inside this one observed camera render.
    internal sealed class OpenXRSrpMotion
    {
        static readonly int motion = Shader.PropertyToID("_MotionVectorTexture");
        static readonly int cameraMotion = Shader.PropertyToID("_CameraMotionVectorsTexture");
        readonly Camera[] history = new Camera[2];
        Texture savedMotion, savedCameraMotion;
        bool saved;

        internal bool Begin()
        {
            try
            {
                savedMotion = Shader.GetGlobalTexture(motion);
                savedCameraMotion = Shader.GetGlobalTexture(cameraMotion);
                saved = true;
                Shader.SetGlobalTexture(motion, null);
                Shader.SetGlobalTexture(cameraMotion, null);
                return !Shader.GetGlobalTexture(motion) && !Shader.GetGlobalTexture(cameraMotion);
            }
            catch (Exception) { return false; }
        }

        internal void Restore()
        {
            if (!saved) return;
            saved = false;
            try { Shader.SetGlobalTexture(motion, savedMotion); }
            finally { Shader.SetGlobalTexture(cameraMotion, savedCameraMotion); }
            savedMotion = savedCameraMotion = null;
        }

        internal static RenderTexture FreshVectors(RenderTexture target)
        {
            var first = Shader.GetGlobalTexture(motion);
            var second = Shader.GetGlobalTexture(cameraMotion);
            if (first && second && first != second) return null;
            var vectors = (first ? first : second) as RenderTexture;
            if (!vectors || !vectors.IsCreated() || vectors == target || vectors.useMipMap ||
                vectors.dimension != TextureDimension.Tex2D || vectors.antiAliasing != 1 ||
                vectors.width != target.width || vectors.height != target.height ||
                (vectors.format != RenderTextureFormat.RGHalf && vectors.format != RenderTextureFormat.RGFloat))
                return null;
            return vectors;
        }

        internal bool Capture(OpenXRD3D11Scheduler scheduler, CommandBuffer commands, int index,
            Camera source, Camera rendered, RenderTexture target, Matrix4x4 projection)
        {
            try
            {
                const DepthTextureMode required = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                if (!rendered || rendered == source || rendered.enabled || rendered == history[1-index] ||
                    (rendered.depthTextureMode & required) != required ||
                    !UnityValue.Same(rendered.nonJitteredProjectionMatrix, projection) ||
                    !scheduler.DepthClipsMatch(rendered)) return false;
                if (history[index] != rendered)
                {
                    bool cameraCut = history[index] != null;
                    history[index] = rendered;
                    scheduler.RestartWarpHistory();
                    if (cameraCut && scheduler.SpaceWarpController != null &&
                        scheduler.SpaceWarpController.Mode == OpenXrSpaceWarpMode.Auto)
                        return false;
                }

                var vectors = FreshVectors(target);
                if (!vectors) return false;

                // Bind the same DSV cleared by PrepareSrpDepth. The render
                // thread checks its identity against the submitted eye and
                // copies motion before the next camera can reuse the texture.
                commands.Clear();
                commands.SetRenderTarget(vectors, target);
                scheduler.RecordWarp(commands, index);
                Graphics.ExecuteCommandBuffer(commands);
                return true;
            }
            catch (Exception) { return false; }
        }
    }
#endif

    [StructLayout(LayoutKind.Sequential)]
    internal struct WarpSample
    {
        internal float Qx, Qy, Qz, Qw, X, Y, Z;
        internal uint Continuity;
    }

    internal enum OpenXrSpaceWarpMode
    {
        Off = 0,
        Always = 1,
        Auto = 2
    }

    internal enum OpenXrSpaceWarpState
    {
        Unavailable = 0,
        Dormant = 1,
        Active = 2
    }

    internal struct OpenXrSpaceWarpDiagnostics
    {
        internal OpenXrSpaceWarpMode Mode;
        internal OpenXrSpaceWarpState State;
        internal string Reason;
        internal long Engagements;
        internal long Disengagements;
        internal long FallbackFrames;
        internal long EvaluatedFrames;
        internal double LastFrameMs;
        internal double RefreshPeriodMs;
        internal double EmaRatio;
        internal int ConsecutiveFaults;
        internal bool FaultLatched;

        internal string FormatSummary()
        {
            return "mode=" + Mode +
                " state=" + State +
                " reason=" + (String.IsNullOrEmpty(Reason) ? "none" : Reason) +
                " engagements=" + Engagements +
                " disengagements=" + Disengagements +
                " fallbackFrames=" + FallbackFrames;
        }
    }

    // Allocation-free hysteresis pressure controller for adaptive OpenXR Application SpaceWarp.
    // Keeps Auto sessions Dormant (zero motion-vector overhead) while GPU frame times stay within
    // refresh budget, engages under sustained pressure, enforces dwell/cooldown against thrashing,
    // and fails closed immediately on invalid motion, cuts/teleports, pause, resize, or faults.
    internal sealed class OpenXrSpaceWarpAdaptiveController
    {
        internal const double DefaultRefreshRateHz = 90.0;
        internal const double DefaultRefreshPeriodMs = 1000.0 / DefaultRefreshRateHz;
        internal const double MinRefreshPeriodMs = 1000.0 / 240.0;
        internal const double MaxRefreshPeriodMs = 1000.0 / 45.0;

        internal const double DefaultEngageRatioThreshold = 0.92;
        internal const int DefaultEngageConsecutiveFrames = 20;
        internal const double DefaultEngageEmaThreshold = 0.95;
        internal const int DefaultEngageEmaWindowFrames = 30;
        internal const double DefaultDisengageRatioThreshold = 0.72;
        internal const int DefaultDisengageConsecutiveFrames = 120;
        internal const int DefaultMinDwellFrames = 180;
        internal const int DefaultWarmupFrames = 30;
        internal const int DefaultMaxConsecutiveEngagementFaults = 3;
        internal const int DefaultHealthyRunFrames = 30;
        internal const double EmaSampleRatioCap = 2.5;
        internal const double PacedIntervalTolerance = 1.08;

        readonly OpenXrSpaceWarpMode mode;
        readonly int warmupFrames;
        readonly double engageRatioThreshold;
        readonly int engageConsecutiveFrames;
        readonly double engageEmaThreshold;
        readonly int engageEmaWindowFrames;
        readonly double disengageRatioThreshold;
        readonly int disengageConsecutiveFrames;
        readonly int minDwellFrames;
        readonly int maxConsecutiveEngagementFaults;
        readonly int healthyRunFrames;
        readonly double emaAlpha;

        OpenXrSpaceWarpState state;
        string reason;
        bool runtimeChecked;
        bool runtimeAvailable;
        bool hasObservedRefreshPeriod;
        bool frameSuppressed;
        bool frameFallbackCounted;
        bool faultLatched;

        double refreshPeriodMs;
        double lastFrameMs;
        double emaRatio;
        int emaSamples;
        int warmupRemaining;
        int consecutiveOverBudget;
        int consecutiveRecovered;
        int dwellRemaining;
        int consecutiveEngagementFaults;
        int activeFramesSinceEngage;

        long engagements;
        long disengagements;
        long fallbackFrames;
        long evaluatedFrames;
        int stateVersion;

        internal OpenXrSpaceWarpAdaptiveController(
            OpenXrSpaceWarpMode mode,
            string initialUnavailableReason = null,
            double refreshPeriodMs = DefaultRefreshPeriodMs,
            int warmupFrames = DefaultWarmupFrames,
            double engageRatioThreshold = DefaultEngageRatioThreshold,
            int engageConsecutiveFrames = DefaultEngageConsecutiveFrames,
            double engageEmaThreshold = DefaultEngageEmaThreshold,
            int engageEmaWindowFrames = DefaultEngageEmaWindowFrames,
            double disengageRatioThreshold = DefaultDisengageRatioThreshold,
            int disengageConsecutiveFrames = DefaultDisengageConsecutiveFrames,
            int minDwellFrames = DefaultMinDwellFrames,
            int maxConsecutiveEngagementFaults = DefaultMaxConsecutiveEngagementFaults,
            int healthyRunFrames = DefaultHealthyRunFrames)
        {
            this.mode = mode;
            this.warmupFrames = warmupFrames < 0 ? 0 : warmupFrames;
            this.engageRatioThreshold = engageRatioThreshold;
            this.engageConsecutiveFrames = engageConsecutiveFrames < 1 ? 1 : engageConsecutiveFrames;
            this.engageEmaThreshold = engageEmaThreshold;
            this.engageEmaWindowFrames = engageEmaWindowFrames < 1 ? 1 : engageEmaWindowFrames;
            this.disengageRatioThreshold = disengageRatioThreshold;
            this.disengageConsecutiveFrames = disengageConsecutiveFrames < 1 ? 1 : disengageConsecutiveFrames;
            this.minDwellFrames = minDwellFrames < 0 ? 0 : minDwellFrames;
            this.maxConsecutiveEngagementFaults = maxConsecutiveEngagementFaults < 0 ? 0 : maxConsecutiveEngagementFaults;
            this.healthyRunFrames = healthyRunFrames < 1 ? 1 : healthyRunFrames;
            this.emaAlpha = 2.0 / (this.engageEmaWindowFrames + 1.0);
            this.refreshPeriodMs = IsValidRefreshPeriodMs(refreshPeriodMs) ? refreshPeriodMs : DefaultRefreshPeriodMs;
            this.warmupRemaining = this.warmupFrames;

            if (mode == OpenXrSpaceWarpMode.Off)
            {
                state = OpenXrSpaceWarpState.Unavailable;
                reason = String.IsNullOrEmpty(initialUnavailableReason) ? "disabled_by_config" : initialUnavailableReason;
                runtimeChecked = true;
                runtimeAvailable = false;
            }
            else if (!String.IsNullOrEmpty(initialUnavailableReason))
            {
                state = OpenXrSpaceWarpState.Unavailable;
                reason = initialUnavailableReason;
                runtimeChecked = true;
                runtimeAvailable = false;
            }
            else
            {
                state = OpenXrSpaceWarpState.Dormant;
                reason = "awaiting_runtime";
            }
        }

        internal OpenXrSpaceWarpMode Mode { get { return mode; } }
        internal OpenXrSpaceWarpState State { get { return state; } }
        internal string Reason { get { return reason; } }
        internal bool RuntimeAvailable { get { return runtimeAvailable; } }
        internal bool IsEngaged { get { return state == OpenXrSpaceWarpState.Active && !frameSuppressed; } }
        internal bool FaultLatched { get { return faultLatched; } }
        internal int ConsecutiveEngagementFaults { get { return consecutiveEngagementFaults; } }
        internal double RefreshPeriodMs { get { return refreshPeriodMs; } }
        internal int StateVersion { get { return stateVersion; } }

        internal static bool IsValidRefreshPeriodMs(double periodMs)
        {
            return !Double.IsNaN(periodMs) && !Double.IsInfinity(periodMs) &&
                periodMs >= MinRefreshPeriodMs && periodMs <= MaxRefreshPeriodMs;
        }

        // OpenXR xrWaitFrame paces consecutive frames to the headset refresh period even when GPU
        // work finishes early. Use active stereo render duration while paced within tolerance, and
        // promote completed-pair wall time whenever frames exceed refresh cadence (async GPU stalls).
        internal static double CombineFrameTimingMs(double activeRenderMs, double completedPairMs, double refreshPeriodMs)
        {
            double period = IsValidRefreshPeriodMs(refreshPeriodMs) ? refreshPeriodMs : DefaultRefreshPeriodMs;
            bool validRender = activeRenderMs > 0.0 && !Double.IsNaN(activeRenderMs) && !Double.IsInfinity(activeRenderMs);
            bool validPair = completedPairMs > 0.0 && !Double.IsNaN(completedPairMs) && !Double.IsInfinity(completedPairMs);
            if (validPair && completedPairMs > period * PacedIntervalTolerance)
                return validRender && activeRenderMs > completedPairMs ? activeRenderMs : completedPairMs;
            return validRender ? activeRenderMs : 0.0;
        }

        internal void BeginFrame()
        {
            frameSuppressed = false;
            frameFallbackCounted = false;
        }

        internal void SetRuntimeAvailability(bool available, string unavailableReason = null)
        {
            if (mode == OpenXrSpaceWarpMode.Off)
            {
                runtimeChecked = true;
                runtimeAvailable = false;
                if (state != OpenXrSpaceWarpState.Unavailable)
                {
                    state = OpenXrSpaceWarpState.Unavailable;
                    SetReason(String.IsNullOrEmpty(unavailableReason) ? "disabled_by_config" : unavailableReason);
                }
                return;
            }
            if (runtimeChecked && runtimeAvailable == available)
            {
                if (!available && !String.IsNullOrEmpty(unavailableReason))
                    SetReason(unavailableReason);
                return;
            }
            runtimeChecked = true;
            runtimeAvailable = available;
            if (!available)
            {
                if (state == OpenXrSpaceWarpState.Active)
                    ++disengagements;
                state = OpenXrSpaceWarpState.Unavailable;
                activeFramesSinceEngage = 0;
                ResetHysteresis();
                SetReason(String.IsNullOrEmpty(unavailableReason) ? "runtime_extension_unavailable" : unavailableReason);
                return;
            }
            faultLatched = false;
            consecutiveEngagementFaults = 0;
            activeFramesSinceEngage = 0;
            if (mode == OpenXrSpaceWarpMode.Always)
            {
                if (state != OpenXrSpaceWarpState.Active)
                {
                    state = OpenXrSpaceWarpState.Active;
                    ++engagements;
                }
                SetReason("forced_always");
                return;
            }
            state = OpenXrSpaceWarpState.Dormant;
            warmupRemaining = warmupFrames;
            ResetHysteresis();
            SetReason(warmupRemaining > 0 ? "warmup" : "headroom_ok");
        }

        internal void ResetFaultCircuitBreaker()
        {
            consecutiveEngagementFaults = 0;
            activeFramesSinceEngage = 0;
            if (faultLatched)
            {
                faultLatched = false;
                ResetHysteresis();
                if (mode == OpenXrSpaceWarpMode.Auto && runtimeAvailable && state == OpenXrSpaceWarpState.Dormant)
                    SetReason(warmupRemaining > 0 ? "warmup" : "headroom_ok");
            }
        }

        internal void ResetObservedRefreshPeriod()
        {
            hasObservedRefreshPeriod = false;
            ResetFaultCircuitBreaker();
        }

        internal bool ObserveDisplayPeriodMs(double periodMs)
        {
            if (!IsValidRefreshPeriodMs(periodMs)) return false;
            if (!hasObservedRefreshPeriod || periodMs < refreshPeriodMs)
            {
                refreshPeriodMs = periodMs;
                hasObservedRefreshPeriod = true;
                return true;
            }
            return false;
        }

        internal bool UpdateRefreshPeriodMs(double periodMs)
        {
            if (!IsValidRefreshPeriodMs(periodMs)) return false;
            refreshPeriodMs = periodMs;
            hasObservedRefreshPeriod = true;
            return true;
        }

        internal bool UpdateRefreshRateHz(double refreshHz)
        {
            if (Double.IsNaN(refreshHz) || Double.IsInfinity(refreshHz) || refreshHz < 45.0 || refreshHz > 240.0)
                return false;
            return UpdateRefreshPeriodMs(1000.0 / refreshHz);
        }

        internal OpenXrSpaceWarpState EvaluateFrame(double frameDurationMs, double refreshPeriodMsOverride = 0.0)
        {
            if (refreshPeriodMsOverride > 0.0)
                UpdateRefreshPeriodMs(refreshPeriodMsOverride);

            bool validDuration = frameDurationMs > 0.0 && !Double.IsNaN(frameDurationMs) && !Double.IsInfinity(frameDurationMs);
            if (mode != OpenXrSpaceWarpMode.Auto || !runtimeAvailable || state == OpenXrSpaceWarpState.Unavailable)
            {
                if (mode == OpenXrSpaceWarpMode.Always && runtimeAvailable && validDuration)
                {
                    lastFrameMs = frameDurationMs;
                    ++evaluatedFrames;
                }
                return state;
            }
            if (!validDuration || frameSuppressed) return state;

            lastFrameMs = frameDurationMs;
            ++evaluatedFrames;

            if (faultLatched)
            {
                ResetHysteresis();
                return state;
            }

            if (warmupRemaining > 0)
            {
                --warmupRemaining;
                ResetHysteresis();
                if (warmupRemaining == 0 && state == OpenXrSpaceWarpState.Dormant)
                    SetReason("headroom_ok");
                return state;
            }

            double ratio = frameDurationMs / refreshPeriodMs;
            double clamped = ratio > EmaSampleRatioCap ? EmaSampleRatioCap : ratio;
            if (emaSamples == 0) emaRatio = clamped;
            else emaRatio = emaAlpha * clamped + (1.0 - emaAlpha) * emaRatio;
            ++emaSamples;

            if (state == OpenXrSpaceWarpState.Dormant)
            {
                if (ratio > engageRatioThreshold) ++consecutiveOverBudget;
                else consecutiveOverBudget = 0;
                consecutiveRecovered = 0;

                bool streakTriggered = consecutiveOverBudget >= engageConsecutiveFrames;
                bool emaTriggered = emaSamples >= engageEmaWindowFrames && emaRatio > engageEmaThreshold;
                if (streakTriggered || emaTriggered)
                {
                    state = OpenXrSpaceWarpState.Active;
                    ++engagements;
                    dwellRemaining = minDwellFrames;
                    activeFramesSinceEngage = 0;
                    consecutiveOverBudget = 0;
                    consecutiveRecovered = 0;
                    SetReason(streakTriggered ? "sustained_frame_pressure" : "ema_frame_pressure");
                }
            }
            else if (state == OpenXrSpaceWarpState.Active)
            {
                if (activeFramesSinceEngage < int.MaxValue) ++activeFramesSinceEngage;
                if (consecutiveEngagementFaults > 0 && activeFramesSinceEngage >= healthyRunFrames)
                    consecutiveEngagementFaults = 0;
                if (dwellRemaining > 0) --dwellRemaining;
                if (ratio < disengageRatioThreshold)
                {
                    ++consecutiveRecovered;
                    consecutiveOverBudget = 0;
                }
                else
                {
                    consecutiveRecovered = 0;
                }

                if (dwellRemaining == 0 && consecutiveRecovered >= disengageConsecutiveFrames)
                {
                    state = OpenXrSpaceWarpState.Dormant;
                    ++disengagements;
                    activeFramesSinceEngage = 0;
                    ResetHysteresis();
                    SetReason("headroom_recovered");
                }
            }

            return state;
        }

        internal void FailClosed(string failReason, bool countFallbackFrame = true)
        {
            frameSuppressed = true;
            bool wasActive = state == OpenXrSpaceWarpState.Active;
            if (countFallbackFrame && !frameFallbackCounted && (wasActive || (mode == OpenXrSpaceWarpMode.Always && runtimeAvailable)))
            {
                ++fallbackFrames;
                frameFallbackCounted = true;
            }
            ResetHysteresis();
            if (mode == OpenXrSpaceWarpMode.Auto && wasActive)
            {
                state = OpenXrSpaceWarpState.Dormant;
                ++disengagements;
                activeFramesSinceEngage = 0;
                string effectiveReason = String.IsNullOrEmpty(failReason) ? "fail_closed" : failReason;
                if (IsPersistentFaultReason(effectiveReason))
                {
                    ++consecutiveEngagementFaults;
                    if (maxConsecutiveEngagementFaults > 0 &&
                        consecutiveEngagementFaults >= maxConsecutiveEngagementFaults)
                    {
                        faultLatched = true;
                        SetReason(LatchedReasonFor(effectiveReason));
                        return;
                    }
                }
                SetReason(effectiveReason);
            }
        }

        internal void RecordFallbackOnly(string failReason = null)
        {
            if (!frameFallbackCounted && (state == OpenXrSpaceWarpState.Active || (mode == OpenXrSpaceWarpMode.Always && runtimeAvailable)))
            {
                ++fallbackFrames;
                frameFallbackCounted = true;
            }
            if (mode == OpenXrSpaceWarpMode.Auto)
                FailClosed(failReason, false);
        }

        internal OpenXrSpaceWarpDiagnostics ReadDiagnostics()
        {
            return new OpenXrSpaceWarpDiagnostics
            {
                Mode = mode,
                State = state,
                Reason = reason,
                Engagements = engagements,
                Disengagements = disengagements,
                FallbackFrames = fallbackFrames,
                EvaluatedFrames = evaluatedFrames,
                LastFrameMs = lastFrameMs,
                RefreshPeriodMs = refreshPeriodMs,
                EmaRatio = emaRatio,
                ConsecutiveFaults = consecutiveEngagementFaults,
                FaultLatched = faultLatched
            };
        }

        static bool IsPersistentFaultReason(string failReason)
        {
            if (String.IsNullOrEmpty(failReason)) return true;
            return !String.Equals(failReason, "vr_paused", StringComparison.Ordinal) &&
                !String.Equals(failReason, "session_unfocused", StringComparison.Ordinal) &&
                !String.Equals(failReason, "frame_skipped", StringComparison.Ordinal) &&
                !String.Equals(failReason, "frame_pending", StringComparison.Ordinal) &&
                !String.Equals(failReason, "frame_gap", StringComparison.Ordinal) &&
                !String.Equals(failReason, "camera_cut", StringComparison.Ordinal) &&
                !String.Equals(failReason, "camera_teleport", StringComparison.Ordinal) &&
                !String.Equals(failReason, "camera_unavailable", StringComparison.Ordinal) &&
                !String.Equals(failReason, "target_resize", StringComparison.Ordinal) &&
                !String.Equals(failReason, "origin_changed", StringComparison.Ordinal);
        }

        static string LatchedReasonFor(string failReason)
        {
            if (String.Equals(failReason, "motion_vector_invalid", StringComparison.Ordinal))
                return "motion_vector_fault_latched";
            if (String.Equals(failReason, "native_motion_rejected", StringComparison.Ordinal))
                return "native_motion_fault_latched";
            return "fault_circuit_breaker";
        }

        void ResetHysteresis()
        {
            consecutiveOverBudget = 0;
            consecutiveRecovered = 0;
            emaSamples = 0;
            emaRatio = 0.0;
            dwellRemaining = 0;
        }

        void SetReason(string nextReason)
        {
            if (!String.Equals(reason, nextReason, StringComparison.Ordinal))
            {
                reason = nextReason;
                ++stateVersion;
            }
        }
    }

    internal sealed class OpenXRSpaceWarp
    {
        internal const string EnvironmentKey = "UGEVR_OPENXR_SPACE_WARP";
        internal const string DefaultConfigValue = "Auto";
        internal const string ConfigDescription =
            "OpenXR Application SpaceWarp for Built-in, URP and HDRP (Auto, true, false). Auto engages under sustained GPU pressure with zero idle overhead. UGEVR_OPENXR_SPACE_WARP overrides this. Restart required.";
        internal const double TeleportDistanceMeters = 5.0;
        const double TeleportDistanceSquared = TeleportDistanceMeters * TeleportDistanceMeters;
        // cos(45 deg): rejects >90 deg single-frame camera rotation cuts/teleports.
        const double TeleportCosHalfAngle = 0.7071067811865475;

        RigidPose previous;
        long selection;
        int frame;
        Position center;
        Orientation rotation;
        double units;
        CameraOffset offset;

        internal const string AutoSettingToken = DefaultConfigValue;
        internal bool LastSampleWasDiscontinuity { get; private set; }
        internal string LastDiscontinuityReason { get; private set; }

        internal static bool TryParseMode(string raw, out OpenXrSpaceWarpMode mode)
        {
            mode = OpenXrSpaceWarpMode.Off;
            if (String.IsNullOrEmpty(raw)) return false;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) return false;
            if (String.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase))
            {
                mode = OpenXrSpaceWarpMode.Auto;
                return true;
            }
            if (trimmed == "1" ||
                String.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "always", StringComparison.OrdinalIgnoreCase))
            {
                mode = OpenXrSpaceWarpMode.Always;
                return true;
            }
            if (trimmed == "0" ||
                String.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase))
            {
                mode = OpenXrSpaceWarpMode.Off;
                return true;
            }
            return false;
        }

        internal static OpenXrSpaceWarpMode ResolveMode(string configured, string envOverride)
        {
            OpenXrSpaceWarpMode parsed;
            if (!String.IsNullOrEmpty(envOverride))
                return TryParseMode(envOverride, out parsed) ? parsed : OpenXrSpaceWarpMode.Off;
            if (String.IsNullOrEmpty(configured))
                return OpenXrSpaceWarpMode.Auto;
            return TryParseMode(configured, out parsed) ? parsed : OpenXrSpaceWarpMode.Off;
        }

        internal static bool Enabled(bool configured, string value)
        {
            return ResolveMode(configured ? "true" : "false", value) != OpenXrSpaceWarpMode.Off;
        }

        internal void ResetHistory()
        {
            previous = default(RigidPose);
            selection = 0;
            frame = 0;
            LastSampleWasDiscontinuity = false;
            LastDiscontinuityReason = null;
        }

        // Tri-state resolver: envOverride > configured > Auto (frameArm64).
        // Unrecognized non-empty values fail closed to false.
        internal static bool Resolve(string configured, string envOverride, bool frameArm64)
        {
            // The legacy flag treats whitespace as absent and gates Auto on Frame.
            var mode = ResolveMode(configured == null ? null : configured.Trim(),
                envOverride == null ? null : envOverride.Trim());
            return mode == OpenXrSpaceWarpMode.Always || (mode == OpenXrSpaceWarpMode.Auto && frameArm64);
        }

        // Evaluate the same transform as the rendered eyes at LOCAL identity.
        // This retains the calibrated pivot and removes all physical HMD motion.
        internal WarpSample Sample(RigidPose anchor, TrackingOrigin origin, double scale,
            bool tilt, long camera, int unityFrame, bool playing)
        {
            bool hadPrevious = selection > 0;
            if (!playing || camera <= 0)
            {
                selection = 0;
                LastSampleWasDiscontinuity = hadPrevious;
                LastDiscontinuityReason = !playing ? "vr_paused" : "camera_unavailable";
                return default(WarpSample);
            }
            var identity = new RigidPose(new Position(), Orientation.Identity);
            var current = TrackingMath.ComposeEye(anchor, identity, identity, origin, scale, tilt);
            var result = new WarpSample { Continuity = 1, Qw = 1 };
            bool consecutive = selection == camera && unityFrame == frame + 1 && units == scale &&
                offset == origin.Offset && center.X == origin.Center.X && center.Y == origin.Center.Y &&
                center.Z == origin.Center.Z && rotation.X == origin.Rotation.X && rotation.Y == origin.Rotation.Y &&
                rotation.Z == origin.Rotation.Z && rotation.W == origin.Rotation.W;
            if (consecutive)
            {
                // inverse(previous) * current, in metres, then reflect Z.
                var inverse = previous.Rotation.Inverse();
                var q = inverse * current.Rotation;
                var t = inverse.Rotate((current.Position - previous.Position) * (1 / scale));
                double distSq = t.X * t.X + t.Y * t.Y + t.Z * t.Z;
                bool teleport = Double.IsNaN(distSq) || Double.IsInfinity(distSq) ||
                    distSq > TeleportDistanceSquared ||
                    Double.IsNaN(q.W) || Math.Abs(q.W) < TeleportCosHalfAngle;
                if (teleport)
                {
                    LastSampleWasDiscontinuity = true;
                    LastDiscontinuityReason = "camera_teleport";
                }
                else
                {
                    double sign = q.W < 0 ? -1 : 1;
                    result = new WarpSample {
                        Continuity = 2,
                        Qx = (float)(-q.X * sign), Qy = (float)(-q.Y * sign),
                        Qz = (float)(q.Z * sign), Qw = (float)(q.W * sign),
                        X = (float)t.X, Y = (float)t.Y, Z = (float)-t.Z
                    };
                    LastSampleWasDiscontinuity = false;
                    LastDiscontinuityReason = null;
                }
            }
            else
            {
                LastSampleWasDiscontinuity = hadPrevious;
                LastDiscontinuityReason = !hadPrevious ? null :
                    selection != camera ? "camera_cut" :
                    unityFrame != frame + 1 ? "frame_gap" : "origin_changed";
            }
            previous = current;
            selection = camera;
            frame = unityFrame;
            offset = origin.Offset;
            center = origin.Center;
            rotation = origin.Rotation;
            units = scale;
            return result;
        }
    }
}
