using System;

namespace Ugevr
{
    public struct NativeInputPointerRayConfig
    {
        public NativeInputMountHand Hand;
        public NativeInputVec3 LocalOriginOffset;
        public NativeInputQuat LocalRotationOffset;
        public float PressThreshold;
        public float ReleaseThreshold;
        public bool SmoothingEnabled;
        public float PositionSmoothingCutoffHz;
        public float DirectionSmoothingCutoffHz;
        public float MaxRayDistanceMeters;

        public static NativeInputPointerRayConfig Default()
        {
            return DefaultRightHand();
        }

        public static NativeInputPointerRayConfig DefaultRightHand()
        {
            return new NativeInputPointerRayConfig
            {
                Hand = NativeInputMountHand.Right,
                LocalOriginOffset = NativeInputVec3.Zero,
                LocalRotationOffset = NativeInputQuat.Identity,
                PressThreshold = 0.75f,
                ReleaseThreshold = 0.45f,
                SmoothingEnabled = true,
                PositionSmoothingCutoffHz = 18.0f,
                DirectionSmoothingCutoffHz = 14.0f,
                MaxRayDistanceMeters = 10.0f,
            };
        }

        public static NativeInputPointerRayConfig DefaultLeftHand()
        {
            var cfg = DefaultRightHand();
            cfg.Hand = NativeInputMountHand.Left;
            return cfg;
        }
    }

    public struct NativeInputPointerRayState
    {
        public bool Valid;
        public NativeInputMountHand Hand;
        public NativeInputVec3 Origin;
        public NativeInputVec3 Direction;
        public float MaxDistanceMeters;
        public float TriggerValue;
        public bool Pressed;
        public bool JustPressed;
        public bool JustReleased;
    }

    public struct NativeInputPointerDiagnostics
    {
        public ulong FramesStepped;
        public ulong ValidRayFrames;
        public ulong InvalidInputsRejected;
        public ulong FocusLossAutoReleases;
        public ulong TrackingLossAutoReleases;
        public ulong PressTransitions;
        public ulong ReleaseTransitions;
        public ulong Resets;
    }

    // Opt-in, fail-closed, zero-allocation net35 VR UI laser-pointer ray router.
    // Disabled by default (UGEVR_NATIVE_UI_RAY_INTERACTION=1): performs zero updates
    // and 0 B allocations when disabled, and 0 B steady-state allocations when active.
    public sealed class NativeInputPointerRayRouter
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_UI_RAY_INTERACTION";
        public const float MaxDeltaSeconds = 0.25f;
        private const double TwoPi = 2.0 * Math.PI;
        private const double MinDirectionLengthSq = 1e-10;

        private readonly bool enabled;
        private NativeInputPointerRayConfig config;
        private bool hasLocalOriginOffset;
        private bool hasLocalRotationOffset;
        private NativeInputVec3 localRayDir;
        private double negTwoPiPosCutoff;
        private double negTwoPiDirCutoff;
        private bool sameSmoothingCutoff;
        private float lastSmoothingDt;
        private double cachedAlphaPos;
        private double cachedAlphaDir;
        private NativeInputPointerDiagnostics diagnostics;
        private NativeInputPointerRayState lastState;

        private bool hasSmoothedRay;
        private NativeInputVec3 smoothedOrigin;
        private NativeInputVec3 smoothedDirection;
        private bool isPressed;

        public NativeInputPointerRayRouter(NativeInputPointerRayConfig pointerConfig)
            : this(IsEnvOptInEnabled(), pointerConfig)
        {
        }

        public NativeInputPointerRayRouter(bool optInEnabled, NativeInputPointerRayConfig pointerConfig)
        {
            enabled = optInEnabled;
            config = SanitizeConfig(pointerConfig);
            CacheDerivedConfig();
        }

        private void CacheDerivedConfig()
        {
            hasLocalOriginOffset =
                config.LocalOriginOffset.X != 0.0f ||
                config.LocalOriginOffset.Y != 0.0f ||
                config.LocalOriginOffset.Z != 0.0f;
            hasLocalRotationOffset =
                config.LocalRotationOffset.X != 0.0f ||
                config.LocalRotationOffset.Y != 0.0f ||
                config.LocalRotationOffset.Z != 0.0f;
            if (hasLocalRotationOffset)
            {
                var unitZ = new NativeInputVec3(0.0f, 0.0f, 1.0f);
                localRayDir = NativeInputQuat.RotateVector(ref config.LocalRotationOffset, ref unitZ);
            }
            else
            {
                localRayDir = new NativeInputVec3(0.0f, 0.0f, 1.0f);
            }
            negTwoPiPosCutoff = -TwoPi * (double)config.PositionSmoothingCutoffHz;
            negTwoPiDirCutoff = -TwoPi * (double)config.DirectionSmoothingCutoffHz;
            sameSmoothingCutoff = config.PositionSmoothingCutoffHz == config.DirectionSmoothingCutoffHz;
            lastSmoothingDt = -1.0f;
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }
        public bool IsPressed { get { return isPressed; } }
        public NativeInputPointerRayConfig Config { get { return config; } }
        public NativeInputPointerRayState LastState { get { return lastState; } }

        public NativeInputPointerDiagnostics ReadDiagnostics()
        {
            return diagnostics;
        }

        public NativeInputPointerRayState UpdateConfig(NativeInputPointerRayConfig nextConfig)
        {
            var output = default(NativeInputPointerRayState);
            if (!enabled)
            {
                output.Hand = config.Hand;
                return output;
            }

            var sanitized = SanitizeConfig(nextConfig);
            if (sanitized.Hand != config.Hand)
            {
                NativeInputMountHand previousHand = config.Hand;
                config = sanitized;
                CacheDerivedConfig();
                hasSmoothedRay = false;
                smoothedOrigin = NativeInputVec3.Zero;
                smoothedDirection = NativeInputVec3.Zero;

                if (isPressed)
                {
                    isPressed = false;
                    diagnostics.ReleaseTransitions++;
                    output.Hand = previousHand;
                    output.JustReleased = true;
                    lastState = output;
                    return output;
                }

                output.Hand = config.Hand;
                lastState = output;
                return output;
            }

            config = sanitized;
            CacheDerivedConfig();
            output.Hand = config.Hand;
            return output;
        }

        public NativeInputPointerRayState Reset()
        {
            var output = default(NativeInputPointerRayState);
            output.Hand = config.Hand;

            if (!enabled)
            {
                return output;
            }

            hasSmoothedRay = false;
            smoothedOrigin = NativeInputVec3.Zero;
            smoothedDirection = NativeInputVec3.Zero;

            if (isPressed)
            {
                isPressed = false;
                output.JustReleased = true;
                diagnostics.ReleaseTransitions++;
            }

            diagnostics.Resets++;
            lastState = output;
            return output;
        }

        public NativeInputPointerRayState Step(
            ref NativeInputSixDofSnapshot snapshot,
            float triggerValue,
            float deltaSeconds,
            bool vrActiveAndFocused)
        {
            if (!enabled)
            {
                return default(NativeInputPointerRayState);
            }

            if (!snapshot.Valid)
            {
                NativeInputHandPose untracked = default(NativeInputHandPose);
                return Step(ref untracked, triggerValue, deltaSeconds, vrActiveAndFocused);
            }

            if (config.Hand == NativeInputMountHand.Left)
            {
                return Step(ref snapshot.LeftHand, triggerValue, deltaSeconds, vrActiveAndFocused);
            }

            return Step(ref snapshot.RightHand, triggerValue, deltaSeconds, vrActiveAndFocused);
        }

        public NativeInputPointerRayState Step(
            ref NativeInputHandPose handPose,
            float triggerValue,
            float deltaSeconds,
            bool vrActiveAndFocused)
        {
            if (!enabled)
            {
                return default(NativeInputPointerRayState);
            }

            diagnostics.FramesStepped++;
            var output = default(NativeInputPointerRayState);
            output.Hand = config.Hand;

            // Handle focus loss before validating pose/trigger/dt so disconnect NaNs
            // can never leave a UI button stuck held down or preserve stale smoothing.
            if (!vrActiveAndFocused)
            {
                hasSmoothedRay = false;
                if (isPressed)
                {
                    isPressed = false;
                    output.JustReleased = true;
                    diagnostics.FocusLossAutoReleases++;
                    diagnostics.ReleaseTransitions++;
                }

                lastState = output;
                return output;
            }

            // Handle tracking loss before validating pose values so untracked garbage
            // poses cleanly auto-release and reset smoothing.
            if (!handPose.IsTracked || !handPose.PoseValid)
            {
                hasSmoothedRay = false;
                if (isPressed)
                {
                    isPressed = false;
                    output.JustReleased = true;
                    diagnostics.TrackingLossAutoReleases++;
                    diagnostics.ReleaseTransitions++;
                }

                lastState = output;
                return output;
            }

            if (!(deltaSeconds >= 0.0f) || float.IsInfinity(deltaSeconds) ||
                !(triggerValue >= 0.0f && triggerValue <= 1.0f) ||
                !handPose.Position.IsFinite())
            {
                return RejectInvalidInput(ref output);
            }

            NativeInputQuat handRot;
            if (!handPose.Rotation.TryValidateAndNormalizeUnit(out handRot))
            {
                return RejectInvalidInput(ref output);
            }

            float dt = deltaSeconds > MaxDeltaSeconds ? MaxDeltaSeconds : deltaSeconds;

            NativeInputVec3 rawOrigin;
            if (hasLocalOriginOffset)
            {
                NativeInputVec3 rotatedOffset = NativeInputQuat.RotateVector(ref handRot, ref config.LocalOriginOffset);
                rawOrigin.X = handPose.Position.X + rotatedOffset.X;
                rawOrigin.Y = handPose.Position.Y + rotatedOffset.Y;
                rawOrigin.Z = handPose.Position.Z + rotatedOffset.Z;
            }
            else
            {
                rawOrigin = handPose.Position;
            }

            NativeInputVec3 rawDir;
            if (hasLocalRotationOffset)
            {
                rawDir = NativeInputQuat.RotateVector(ref handRot, ref localRayDir);
            }
            else
            {
                rawDir.X = 2.0f * (handRot.X * handRot.Z + handRot.W * handRot.Y);
                rawDir.Y = 2.0f * (handRot.Y * handRot.Z - handRot.W * handRot.X);
                rawDir.Z = 1.0f - 2.0f * (handRot.X * handRot.X + handRot.Y * handRot.Y);
            }

            NativeInputVec3 normalizedRawDir;
            if (!rawOrigin.IsFinite() || !TryNormalizeVector(ref rawDir, out normalizedRawDir))
            {
                return RejectInvalidInput(ref output);
            }

            if (!config.SmoothingEnabled || !hasSmoothedRay)
            {
                smoothedOrigin = rawOrigin;
                smoothedDirection = normalizedRawDir;
                hasSmoothedRay = true;
            }
            else
            {
                if (dt > 0.0f && dt != lastSmoothingDt)
                {
                    if (config.PositionSmoothingCutoffHz > 0.0f)
                    {
                        cachedAlphaPos = ComputeSmoothingAlphaPrecomputed(negTwoPiPosCutoff, dt);
                    }
                    if (config.DirectionSmoothingCutoffHz > 0.0f)
                    {
                        cachedAlphaDir = sameSmoothingCutoff
                            ? cachedAlphaPos
                            : ComputeSmoothingAlphaPrecomputed(negTwoPiDirCutoff, dt);
                    }
                    lastSmoothingDt = dt;
                }

                if (config.PositionSmoothingCutoffHz > 0.0f && dt > 0.0f)
                {
                    double alphaPos = cachedAlphaPos;
                    double oneMinusPos = 1.0 - alphaPos;
                    smoothedOrigin.X = (float)(oneMinusPos * smoothedOrigin.X + alphaPos * rawOrigin.X);
                    smoothedOrigin.Y = (float)(oneMinusPos * smoothedOrigin.Y + alphaPos * rawOrigin.Y);
                    smoothedOrigin.Z = (float)(oneMinusPos * smoothedOrigin.Z + alphaPos * rawOrigin.Z);
                }
                else if (config.PositionSmoothingCutoffHz <= 0.0f)
                {
                    smoothedOrigin = rawOrigin;
                }

                if (config.DirectionSmoothingCutoffHz > 0.0f && dt > 0.0f)
                {
                    double alphaDir = cachedAlphaDir;
                    double oneMinusDir = 1.0 - alphaDir;
                    NativeInputVec3 blendedDir;
                    blendedDir.X = (float)(oneMinusDir * smoothedDirection.X + alphaDir * normalizedRawDir.X);
                    blendedDir.Y = (float)(oneMinusDir * smoothedDirection.Y + alphaDir * normalizedRawDir.Y);
                    blendedDir.Z = (float)(oneMinusDir * smoothedDirection.Z + alphaDir * normalizedRawDir.Z);

                    NativeInputVec3 normalizedDir;
                    smoothedDirection = TryNormalizeVector(ref blendedDir, out normalizedDir)
                        ? normalizedDir
                        : normalizedRawDir;
                }
                else if (config.DirectionSmoothingCutoffHz <= 0.0f)
                {
                    smoothedDirection = normalizedRawDir;
                }
            }

            if (!smoothedOrigin.IsFinite() || !smoothedDirection.IsFinite())
            {
                return RejectInvalidInput(ref output);
            }

            bool prevPressed = isPressed;
            if (!isPressed && triggerValue >= config.PressThreshold)
            {
                isPressed = true;
                diagnostics.PressTransitions++;
            }
            else if (isPressed && triggerValue <= config.ReleaseThreshold)
            {
                isPressed = false;
                diagnostics.ReleaseTransitions++;
            }

            output.Valid = true;
            output.Origin = smoothedOrigin;
            output.Direction = smoothedDirection;
            output.MaxDistanceMeters = config.MaxRayDistanceMeters;
            output.TriggerValue = triggerValue;
            output.Pressed = isPressed;
            output.JustPressed = !prevPressed && isPressed;
            output.JustReleased = prevPressed && !isPressed;

            diagnostics.ValidRayFrames++;
            lastState = output;
            return output;
        }

        private NativeInputPointerRayState RejectInvalidInput(ref NativeInputPointerRayState output)
        {
            diagnostics.InvalidInputsRejected++;
            hasSmoothedRay = false;
            if (isPressed)
            {
                isPressed = false;
                output.JustReleased = true;
                diagnostics.ReleaseTransitions++;
            }

            lastState = output;
            return output;
        }

        private static double ComputeSmoothingAlphaPrecomputed(double negTwoPiCutoff, float dt)
        {
            double alpha = 1.0 - Math.Exp(negTwoPiCutoff * (double)dt);
            if (alpha < 0.0) return 0.0;
            if (alpha > 1.0) return 1.0;
            return alpha;
        }

        private static bool TryNormalizeVector(ref NativeInputVec3 v, out NativeInputVec3 normalized)
        {
            float vx = v.X;
            float vy = v.Y;
            float vz = v.Z;
            if (!v.IsFinite())
            {
                normalized = default(NativeInputVec3);
                return false;
            }
            double lenSq = (double)vx * vx + (double)vy * vy + (double)vz * vz;
            if (double.IsNaN(lenSq) || double.IsInfinity(lenSq) || lenSq < MinDirectionLengthSq)
            {
                normalized = default(NativeInputVec3);
                return false;
            }

            double invLen = 1.0 / Math.Sqrt(lenSq);
            normalized.X = (float)(vx * invLen);
            normalized.Y = (float)(vy * invLen);
            normalized.Z = (float)(vz * invLen);
            if (!normalized.IsFinite())
            {
                normalized = default(NativeInputVec3);
                return false;
            }
            return true;
        }

        private static NativeInputPointerRayConfig SanitizeConfig(NativeInputPointerRayConfig raw)
        {
            var cfg = raw;
            if (cfg.Hand != NativeInputMountHand.Right && cfg.Hand != NativeInputMountHand.Left)
            {
                cfg.Hand = NativeInputMountHand.Right;
            }

            if (!cfg.LocalOriginOffset.IsFinite())
            {
                cfg.LocalOriginOffset = NativeInputVec3.Zero;
            }

            NativeInputQuat normalizedLocalRot;
            if (!cfg.LocalRotationOffset.TryValidateAndNormalizeUnit(out normalizedLocalRot))
            {
                cfg.LocalRotationOffset = NativeInputQuat.Identity;
            }
            else
            {
                cfg.LocalRotationOffset = normalizedLocalRot;
            }

            cfg.PressThreshold = Clamp(cfg.PressThreshold, 0.05f, 1.0f, 0.75f);
            float maxRelease = cfg.PressThreshold - 0.05f;
            if (maxRelease < 0.0f) maxRelease = 0.0f;
            cfg.ReleaseThreshold = Clamp(cfg.ReleaseThreshold, 0.0f, maxRelease, Math.Min(0.45f, maxRelease));

            cfg.PositionSmoothingCutoffHz = Clamp(cfg.PositionSmoothingCutoffHz, 0.0f, 120.0f, 18.0f);
            cfg.DirectionSmoothingCutoffHz = Clamp(cfg.DirectionSmoothingCutoffHz, 0.0f, 120.0f, 14.0f);
            cfg.MaxRayDistanceMeters = Clamp(cfg.MaxRayDistanceMeters, 0.1f, 100.0f, 10.0f);
            return cfg;
        }

        private static bool IsFinite(float v)
        {
            return (v - v) == 0.0f;
        }

        private static float Clamp(float value, float min, float max, float fallback)
        {
            if (!IsFinite(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
