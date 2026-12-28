using System;

namespace Ugevr
{
    public enum NativeInputTurnMode
    {
        Off = 0,
        Snap = 1,
        Smooth = 2,
    }

    public struct NativeInputLocomotionComfortConfig
    {
        public NativeInputTurnMode TurnMode;
        public float SnapAngleDegrees;
        public float SnapEngageThreshold;
        public float SnapReleaseThreshold;
        public float SnapCooldownSeconds;
        public float SmoothTurnDegreesPerSecond;
        public float TurnDeadzone;
        public float MoveDeadzone;
        public bool VignetteEnabled;
        public float MaxVignetteIntensity;
        public float VignetteAttackRatePerSecond;
        public float VignetteReleaseRatePerSecond;

        public static NativeInputLocomotionComfortConfig DefaultSnapTurn()
        {
            return new NativeInputLocomotionComfortConfig
            {
                TurnMode = NativeInputTurnMode.Snap,
                SnapAngleDegrees = 30.0f,
                SnapEngageThreshold = 0.70f,
                SnapReleaseThreshold = 0.35f,
                SnapCooldownSeconds = 0.20f,
                SmoothTurnDegreesPerSecond = 120.0f,
                TurnDeadzone = 0.15f,
                MoveDeadzone = 0.15f,
                VignetteEnabled = true,
                MaxVignetteIntensity = 0.65f,
                VignetteAttackRatePerSecond = 6.0f,
                VignetteReleaseRatePerSecond = 3.0f,
            };
        }

        public static NativeInputLocomotionComfortConfig DefaultSmoothTurn()
        {
            var cfg = DefaultSnapTurn();
            cfg.TurnMode = NativeInputTurnMode.Smooth;
            return cfg;
        }
    }

    public struct NativeInputComfortOutput
    {
        public float YawDeltaDegrees;
        public bool SnapTurnTriggered;
        public float VignetteIntensity;
        public bool Valid;
    }

    public struct NativeInputComfortDiagnostics
    {
        public ulong FramesStepped;
        public ulong SnapTurnsTriggered;
        public ulong SmoothTurnFrames;
        public ulong InvalidInputsRejected;
        public ulong FocusLossResets;
    }

    // Opt-in, fail-closed, zero-allocation net35 VR locomotion comfort controller.
    // Disabled by default (UGEVR_NATIVE_COMFORT=1): performs zero updates and
    // 0 B allocations when disabled, and 0 B steady-state allocations when active.
    public sealed class NativeInputLocomotionComfortController
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_COMFORT";
        public const float MaxDeltaSeconds = 0.25f;

        private readonly bool enabled;
        private NativeInputLocomotionComfortConfig config;
        private float invTurnRange;
        private float invMoveRange;
        private double moveDeadzoneSq;
        private NativeInputComfortDiagnostics diagnostics;

        private bool snapLatched;
        private float snapCooldownRemaining;
        private float currentVignette;
        private bool wasFocused;

        public NativeInputLocomotionComfortController(NativeInputLocomotionComfortConfig comfortConfig)
            : this(IsEnvOptInEnabled(), comfortConfig)
        {
        }

        public NativeInputLocomotionComfortController(bool optInEnabled, NativeInputLocomotionComfortConfig comfortConfig)
        {
            enabled = optInEnabled;
            config = SanitizeConfig(comfortConfig);
            CacheDerivedConfig();
        }

        private void CacheDerivedConfig()
        {
            invTurnRange = 1.0f / (1.0f - config.TurnDeadzone);
            invMoveRange = 1.0f / (1.0f - config.MoveDeadzone);
            moveDeadzoneSq = (double)config.MoveDeadzone * config.MoveDeadzone;
        }

        public static bool IsEnvOptInEnabled() => RuntimeSettings.OptIn(OptInEnvironmentKey);

        public bool Enabled { get { return enabled; } }
        public float CurrentVignetteIntensity { get { return currentVignette; } }
        public bool SnapLatched { get { return snapLatched; } }

        internal bool TurnCentered(float turnX)
        {
            return Math.Abs(turnX) <= (config.TurnMode == NativeInputTurnMode.Snap
                ? config.SnapReleaseThreshold : config.TurnDeadzone);
        }

        internal NativeInputLocomotionComfortConfig Config { get { return config; } }

        internal NativeInputTurnMode TurnMode
        {
            get { return config.TurnMode; }
            set
            {
                var next = config;
                next.TurnMode = value;
                UpdateConfig(next);
            }
        }

        public void UpdateConfig(NativeInputLocomotionComfortConfig nextConfig)
        {
            config = SanitizeConfig(nextConfig);
            CacheDerivedConfig();
            if (!config.VignetteEnabled)
            {
                currentVignette = 0.0f;
            }
            if (config.TurnMode != NativeInputTurnMode.Snap)
            {
                snapLatched = false;
                snapCooldownRemaining = 0.0f;
            }
        }

        public void Reset()
        {
            diagnostics = default(NativeInputComfortDiagnostics);
            snapLatched = false;
            snapCooldownRemaining = 0.0f;
            currentVignette = 0.0f;
            wasFocused = false;
        }

        public void ReadDiagnostics(out NativeInputComfortDiagnostics output)
        {
            output = diagnostics;
        }

        // Zero-allocation steady-state comfort step.
        public bool Step(
            float deltaSeconds,
            bool vrActiveAndFocused,
            float moveX,
            float moveY,
            float turnX,
            out NativeInputComfortOutput output)
        {
            if (!enabled)
            {
                output = default(NativeInputComfortOutput);
                return false;
            }

            bool validDt = deltaSeconds >= 0.0f && !float.IsInfinity(deltaSeconds);
            bool validAxes = IsFinite(moveX) && IsFinite(moveY) && IsFinite(turnX);

            if (!vrActiveAndFocused)
            {
                output = default(NativeInputComfortOutput);
                // Always clear snap latch, cooldown, and focus state on focus loss even
                // when the tracking source reports NaN/Inf on disconnect.
                if (wasFocused)
                {
                    diagnostics.FocusLossResets++;
                    wasFocused = false;
                }
                snapLatched = false;
                snapCooldownRemaining = 0.0f;
                if (validDt && currentVignette > 0.0f)
                {
                    float decayDt = deltaSeconds > MaxDeltaSeconds ? MaxDeltaSeconds : deltaSeconds;
                    currentVignette -= config.VignetteReleaseRatePerSecond * decayDt;
                    if (currentVignette < 0.0f) currentVignette = 0.0f;
                }
                if (!validDt || !validAxes)
                {
                    diagnostics.InvalidInputsRejected++;
                    output.VignetteIntensity = currentVignette;
                    output.Valid = false;
                    return false;
                }
                diagnostics.FramesStepped++;
                output.VignetteIntensity = currentVignette;
                output.Valid = true;
                return true;
            }

            if (!validDt || !validAxes)
            {
                output = default(NativeInputComfortOutput);
                diagnostics.InvalidInputsRejected++;
                output.VignetteIntensity = currentVignette;
                output.Valid = false;
                return false;
            }

            float dt = deltaSeconds > MaxDeltaSeconds ? MaxDeltaSeconds : deltaSeconds;
            diagnostics.FramesStepped++;

            wasFocused = true;
            float clampedMoveX = Clamp(moveX, -1.0f, 1.0f);
            float clampedMoveY = Clamp(moveY, -1.0f, 1.0f);
            float clampedTurnX = Clamp(turnX, -1.0f, 1.0f);
            float absTurn = clampedTurnX < 0.0f ? -clampedTurnX : clampedTurnX;

            if (snapCooldownRemaining > 0.0f)
            {
                snapCooldownRemaining -= dt;
                if (snapCooldownRemaining < 0.0f) snapCooldownRemaining = 0.0f;
            }

            float yawDelta = 0.0f;
            bool snapTriggered = false;
            float turnActivity = 0.0f;

            if (config.TurnMode == NativeInputTurnMode.Snap)
            {
                if (snapLatched)
                {
                    if (absTurn <= config.SnapReleaseThreshold)
                    {
                        snapLatched = false;
                    }
                }
                else if (absTurn >= config.SnapEngageThreshold && snapCooldownRemaining <= 0.0f)
                {
                    yawDelta = clampedTurnX > 0.0f ? config.SnapAngleDegrees : -config.SnapAngleDegrees;
                    snapTriggered = true;
                    snapLatched = true;
                    snapCooldownRemaining = config.SnapCooldownSeconds;
                    turnActivity = 1.0f;
                    diagnostics.SnapTurnsTriggered++;
                }
            }
            else if (config.TurnMode == NativeInputTurnMode.Smooth)
            {
                if (absTurn > config.TurnDeadzone)
                {
                    float scaled = (absTurn - config.TurnDeadzone) * invTurnRange;
                    if (scaled > 1.0f) scaled = 1.0f;
                    yawDelta = (clampedTurnX > 0.0f ? 1.0f : -1.0f) * scaled * config.SmoothTurnDegreesPerSecond * dt;
                    turnActivity = scaled;
                    diagnostics.SmoothTurnFrames++;
                }
            }

            if (config.VignetteEnabled && config.MaxVignetteIntensity > 0.0f)
            {
                double moveSq = (double)clampedMoveX * clampedMoveX + (double)clampedMoveY * clampedMoveY;
                float moveActivity;
                if (moveSq <= moveDeadzoneSq)
                {
                    moveActivity = 0.0f;
                }
                else if (moveSq >= 1.0)
                {
                    moveActivity = 1.0f;
                }
                else
                {
                    float moveMag = (float)Math.Sqrt(moveSq);
                    moveActivity = (moveMag - config.MoveDeadzone) * invMoveRange;
                    if (moveActivity > 1.0f) moveActivity = 1.0f;
                }

                float activity = moveActivity > turnActivity ? moveActivity : turnActivity;
                float targetVignette = activity * config.MaxVignetteIntensity;
                if (targetVignette > currentVignette)
                {
                    currentVignette += config.VignetteAttackRatePerSecond * dt;
                    if (currentVignette > targetVignette) currentVignette = targetVignette;
                }
                else if (targetVignette < currentVignette)
                {
                    currentVignette -= config.VignetteReleaseRatePerSecond * dt;
                    if (currentVignette < targetVignette) currentVignette = targetVignette;
                }
                currentVignette = Clamp(currentVignette, 0.0f, 1.0f);
            }
            else
            {
                currentVignette = 0.0f;
            }

            output.YawDeltaDegrees = yawDelta;
            output.SnapTurnTriggered = snapTriggered;
            output.VignetteIntensity = currentVignette;
            output.Valid = true;
            return true;
        }

        private static NativeInputLocomotionComfortConfig SanitizeConfig(NativeInputLocomotionComfortConfig cfg)
        {
            cfg.SnapAngleDegrees = ClampFinite(cfg.SnapAngleDegrees, 5.0f, 90.0f, 30.0f);
            cfg.SnapEngageThreshold = ClampFinite(cfg.SnapEngageThreshold, 0.20f, 0.95f, 0.70f);
            float maxRelease = cfg.SnapEngageThreshold - 0.05f;
            if (maxRelease < 0.05f) maxRelease = 0.05f;
            cfg.SnapReleaseThreshold = ClampFinite(cfg.SnapReleaseThreshold, 0.05f, maxRelease, 0.35f);
            cfg.SnapCooldownSeconds = ClampFinite(cfg.SnapCooldownSeconds, 0.0f, 2.0f, 0.20f);
            cfg.SmoothTurnDegreesPerSecond = ClampFinite(cfg.SmoothTurnDegreesPerSecond, 15.0f, 360.0f, 120.0f);
            cfg.TurnDeadzone = ClampFinite(cfg.TurnDeadzone, 0.0f, 0.80f, 0.15f);
            cfg.MoveDeadzone = ClampFinite(cfg.MoveDeadzone, 0.0f, 0.80f, 0.15f);
            cfg.MaxVignetteIntensity = ClampFinite(cfg.MaxVignetteIntensity, 0.0f, 1.0f, 0.65f);
            cfg.VignetteAttackRatePerSecond = ClampFinite(cfg.VignetteAttackRatePerSecond, 0.5f, 30.0f, 6.0f);
            cfg.VignetteReleaseRatePerSecond = ClampFinite(cfg.VignetteReleaseRatePerSecond, 0.5f, 30.0f, 3.0f);
            return cfg;
        }

        private static bool IsFinite(float v)
        {
            return (v - v) == 0.0f;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static float ClampFinite(float v, float min, float max, float fallback)
        {
            if (!IsFinite(v)) return fallback;
            return Clamp(v, min, max);
        }
    }
}
