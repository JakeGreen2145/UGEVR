using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using UnityEngine.Rendering;

namespace Ugevr
{
    public readonly struct SrpStereoDynamicResolutionConfig
    {
        public const string EnvEnableDynamicResolution = "UGEVR_SRP_DYNAMIC_RESOLUTION";
        public const float AbsoluteMinScale = 0.5f;
        public const float AbsoluteMaxScale = 1.5f;
        public const float DefaultMinScale = 0.5f;
        public const float DefaultMaxScale = 1.5f;
        public const float DefaultChangeDeadband = 0.02f;
        public const int DefaultCooldownFrames = 15;

        public readonly bool Enabled;
        public readonly float MinScale;
        public readonly float MaxScale;
        public readonly float ChangeDeadband;
        public readonly int CooldownFrames;

        public SrpStereoDynamicResolutionConfig(
            bool enabled,
            float minScale = DefaultMinScale,
            float maxScale = DefaultMaxScale,
            float changeDeadband = DefaultChangeDeadband,
            int cooldownFrames = DefaultCooldownFrames)
        {
            Enabled = enabled;
            float clampedMin = IsFinite(minScale)
                ? Clamp(minScale, AbsoluteMinScale, AbsoluteMaxScale)
                : DefaultMinScale;
            float clampedMax = IsFinite(maxScale)
                ? Clamp(maxScale, AbsoluteMinScale, AbsoluteMaxScale)
                : DefaultMaxScale;
            if (clampedMin > clampedMax)
            {
                clampedMin = DefaultMinScale;
                clampedMax = DefaultMaxScale;
            }
            MinScale = clampedMin;
            MaxScale = clampedMax;
            ChangeDeadband = IsFinite(changeDeadband) && changeDeadband >= 0f && changeDeadband <= 1.0f
                ? changeDeadband
                : DefaultChangeDeadband;
            CooldownFrames = cooldownFrames >= 0 ? cooldownFrames : DefaultCooldownFrames;
        }

        public static SrpStereoDynamicResolutionConfig Disabled =>
            new SrpStereoDynamicResolutionConfig(false);

        public static SrpStereoDynamicResolutionConfig Resolve(
            bool configEnabled = false,
            float minScale = DefaultMinScale,
            float maxScale = DefaultMaxScale,
            float changeDeadband = DefaultChangeDeadband,
            int cooldownFrames = DefaultCooldownFrames,
            Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableDynamicResolution), configEnabled);
            return new SrpStereoDynamicResolutionConfig(
                enabled,
                minScale,
                maxScale,
                changeDeadband,
                cooldownFrames);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }

    public readonly struct SrpStereoDynamicResolutionDiagnostics
    {
        public readonly bool Enabled;
        public readonly bool HasBaseline;
        public readonly float BaselineScale;
        public readonly bool HasAppliedScale;
        public readonly float AppliedScale;
        public readonly long ApplyCount;
        public readonly long SkippedDeadbandCount;
        public readonly long SkippedCooldownCount;
        public readonly long FailureCount;
        public readonly bool Restored;
        public readonly bool Dirty;

        public SrpStereoDynamicResolutionDiagnostics(
            bool enabled,
            bool hasBaseline,
            float baselineScale,
            bool hasAppliedScale,
            float appliedScale,
            long applyCount,
            long skippedDeadbandCount,
            long skippedCooldownCount,
            long failureCount,
            bool restored,
            bool dirty)
        {
            Enabled = enabled;
            HasBaseline = hasBaseline;
            BaselineScale = baselineScale;
            HasAppliedScale = hasAppliedScale;
            AppliedScale = appliedScale;
            ApplyCount = applyCount;
            SkippedDeadbandCount = skippedDeadbandCount;
            SkippedCooldownCount = skippedCooldownCount;
            FailureCount = failureCount;
            Restored = restored;
            Dirty = dirty;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_DYNAMIC_RES enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" hasBaseline=").Append(HasBaseline ? "true" : "false");
            sb.Append(" baseline=").Append(BaselineScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" applied=").Append(AppliedScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" applies=").Append(ApplyCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" deadband=").Append(SkippedDeadbandCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cooldown=").Append(SkippedCooldownCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" failures=").Append(FailureCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" restored=").Append(Restored ? "true" : "false");
            sb.Append(" dirty=").Append(Dirty ? "true" : "false");
            return sb.ToString();
        }
    }

    // Zero-alloc steady-state sink contract for reading/writing SRP render scale.
    public interface ISrpRenderScaleSink
    {
        bool IsAvailable { get; }
        bool TryReadScale(out float scale);
        bool TryWriteScale(float scale);
    }

    // Extended sink contract binding baseline capture and restoration to the exact
    // pipeline asset instance that was modified (preventing cross-asset overwrites on swap).
    public interface ISrpTrackedRenderScaleSink : ISrpRenderScaleSink
    {
        bool HasTargetChanged { get; }
        bool TryRestoreTrackedScale(float baselineScale);
        void ReleaseTrackedTarget();
    }

    // Production ISrpTrackedRenderScaleSink binding cached DynamicMethod getters & setters
    // for URP UniversalRenderPipelineAsset.renderScale (zero strong retained Unity object
    // references, zero per-frame reflection allocations, exact per-asset restore across swaps).
    public sealed class SrpRenderScaleSink : ISrpTrackedRenderScaleSink
    {
        const int TypeCacheCapacity = 8;

        struct AssetTypeBinding
        {
            public Type AssetType;
            public Func<object, float> Getter;
            public Action<object, float> Setter;
            public bool Supported;
        }

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);

        readonly Func<object> getActivePipelineAsset;
        readonly AssetTypeBinding[] typeCache = new AssetTypeBinding[TypeCacheCapacity];
        readonly WeakReference trackedAssetRef = new WeakReference(null);
        bool hasTrackedTarget;
        int typeCacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

        public SrpRenderScaleSink(Func<object> getActivePipelineAsset = null)
        {
            this.getActivePipelineAsset = getActivePipelineAsset ?? DefaultPipelineAssetProvider;
        }

        public bool IsAvailable
        {
            get
            {
                object asset = ReadActiveAsset();
                if (IsNullOrDestroyedUnityObject(asset))
                    return false;
                return ResolveBinding(asset.GetType()).Supported;
            }
        }

        public bool HasTargetChanged
        {
            get
            {
                if (!hasTrackedTarget)
                    return false;
                object tracked = trackedAssetRef.Target;
                object current = ReadActiveAsset();
                return !object.ReferenceEquals(tracked, current);
            }
        }

        public bool TryReadScale(out float scale)
        {
            object asset = ReadActiveAsset();
            if (IsNullOrDestroyedUnityObject(asset))
            {
                scale = 0f;
                return false;
            }

            AssetTypeBinding binding = ResolveBinding(asset.GetType());
            if (!binding.Supported || binding.Getter == null)
            {
                scale = 0f;
                return false;
            }

            float value = binding.Getter(asset);
            if (!SrpStereoDynamicResolutionConfig.IsFinite(value) || value <= 0f)
            {
                scale = 0f;
                return false;
            }

            trackedAssetRef.Target = asset;
            hasTrackedTarget = true;
            scale = value;
            return true;
        }

        public bool TryWriteScale(float scale)
        {
            if (!SrpStereoDynamicResolutionConfig.IsFinite(scale) || scale <= 0f)
                return false;

            object asset = ReadActiveAsset();
            if (IsNullOrDestroyedUnityObject(asset))
                return false;

            if (hasTrackedTarget)
            {
                object tracked = trackedAssetRef.Target;
                if (IsNullOrDestroyedUnityObject(tracked) || !object.ReferenceEquals(tracked, asset))
                    return false;
            }

            AssetTypeBinding binding = ResolveBinding(asset.GetType());
            if (!binding.Supported || binding.Setter == null)
                return false;

            binding.Setter(asset, scale);
            return true;
        }

        public bool TryRestoreTrackedScale(
            float baselineScale,
            float expectedAppliedScale,
            float expectedPendingScale,
            out bool relinquished,
            out float observedScaleAfterFailedWrite)
        {
            relinquished = false;
            observedScaleAfterFailedWrite = float.NaN;
            if (!SrpStereoDynamicResolutionConfig.IsFinite(baselineScale) || baselineScale <= 0f)
                return false;

            if (!hasTrackedTarget)
                return true;

            object tracked = trackedAssetRef.Target;
            if (IsNullOrDestroyedUnityObject(tracked))
            {
                // Tracked asset was destroyed or collected; drop custody without touching any new asset.
                trackedAssetRef.Target = null;
                hasTrackedTarget = false;
                return true;
            }

            AssetTypeBinding binding = ResolveBinding(tracked.GetType());
            if (!binding.Supported || binding.Setter == null || binding.Getter == null)
                return false;

            bool checkApplied = SrpStereoDynamicResolutionConfig.IsFinite(expectedAppliedScale) && expectedAppliedScale > 0f;
            bool checkPending = SrpStereoDynamicResolutionConfig.IsFinite(expectedPendingScale) && expectedPendingScale > 0f;
            if (checkApplied || checkPending)
            {
                float live = binding.Getter(tracked);
                bool matchesOwned = (checkApplied && live == expectedAppliedScale) ||
                                    (checkPending && live == expectedPendingScale);
                if (!matchesOwned)
                {
                    // Preserve foreign game edits instead of overwriting them with the old baseline.
                    ReleaseTrackedTarget();
                    relinquished = true;
                    return true;
                }
            }

            binding.Setter(tracked, baselineScale);
            float readback = binding.Getter(tracked);
            if (readback != baselineScale)
            {
                observedScaleAfterFailedWrite = readback;
                return false;
            }

            ReleaseTrackedTarget();
            return true;
        }

        public bool TryRestoreTrackedScale(float baselineScale)
        {
            bool unusedRelinquished;
            float unusedObserved;
            return TryRestoreTrackedScale(baselineScale, float.NaN, float.NaN, out unusedRelinquished, out unusedObserved);
        }

        public void ReleaseTrackedTarget()
        {
            trackedAssetRef.Target = null;
            hasTrackedTarget = false;
        }

        object ReadActiveAsset()
        {
            try
            {
                return getActivePipelineAsset();
            }
            catch
            {
                return null;
            }
        }

        AssetTypeBinding ResolveBinding(Type assetType)
        {
            if (lastHitSlot >= 0 && lastHitSlot < typeCacheCount &&
                object.ReferenceEquals(typeCache[lastHitSlot].AssetType, assetType))
            {
                return typeCache[lastHitSlot];
            }

            for (int i = 0; i < typeCacheCount; ++i)
            {
                if (object.ReferenceEquals(typeCache[i].AssetType, assetType))
                {
                    lastHitSlot = i;
                    return typeCache[i];
                }
            }

            AssetTypeBinding built = BuildBinding(assetType);
            int slot;
            if (typeCacheCount < TypeCacheCapacity)
            {
                slot = typeCacheCount++;
            }
            else
            {
                slot = nextEvictSlot;
                nextEvictSlot = (nextEvictSlot + 1) % TypeCacheCapacity;
            }
            typeCache[slot] = built;
            lastHitSlot = slot;
            return built;
        }

        static AssetTypeBinding BuildBinding(Type assetType)
        {
            var binding = new AssetTypeBinding
            {
                AssetType = assetType,
                Supported = false
            };

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            PropertyInfo prop = assetType.GetProperty("renderScale", flags);
            if (prop != null && prop.PropertyType == typeof(float))
            {
                MethodInfo getMethod = prop.GetGetMethod(true);
                MethodInfo setMethod = prop.GetSetMethod(true);
                if (getMethod != null && setMethod != null)
                {
                    binding.Getter = BuildPropertyGetter(assetType, getMethod);
                    binding.Setter = BuildPropertySetter(assetType, setMethod);
                    binding.Supported = binding.Getter != null && binding.Setter != null;
                    return binding;
                }
            }

            FieldInfo field = assetType.GetField("m_RenderScale", flags) ?? assetType.GetField("renderScale", flags);
            if (field != null && field.FieldType == typeof(float) && !field.IsInitOnly)
            {
                binding.Getter = BuildFieldGetter(assetType, field);
                binding.Setter = BuildFieldSetter(assetType, field);
                binding.Supported = binding.Getter != null && binding.Setter != null;
            }

            return binding;
        }

        static Func<object, float> BuildPropertyGetter(Type ownerType, MethodInfo getMethod)
        {
            var dm = new DynamicMethod(
                "Ugevr_GetRenderScale_" + ownerType.Name,
                typeof(float),
                new[] { typeof(object) },
                typeof(SrpRenderScaleSink).Module,
                true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(ownerType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, ownerType);
            il.Emit(getMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getMethod);
            il.Emit(OpCodes.Ret);
            return (Func<object, float>)dm.CreateDelegate(typeof(Func<object, float>));
        }

        static Action<object, float> BuildPropertySetter(Type ownerType, MethodInfo setMethod)
        {
            var dm = new DynamicMethod(
                "Ugevr_SetRenderScale_" + ownerType.Name,
                typeof(void),
                new[] { typeof(object), typeof(float) },
                typeof(SrpRenderScaleSink).Module,
                true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(ownerType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, ownerType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(setMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, setMethod);
            il.Emit(OpCodes.Ret);
            return (Action<object, float>)dm.CreateDelegate(typeof(Action<object, float>));
        }

        static Func<object, float> BuildFieldGetter(Type ownerType, FieldInfo field)
        {
            var dm = new DynamicMethod(
                "Ugevr_GetRenderScaleField_" + ownerType.Name,
                typeof(float),
                new[] { typeof(object) },
                typeof(SrpRenderScaleSink).Module,
                true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(ownerType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, ownerType);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ret);
            return (Func<object, float>)dm.CreateDelegate(typeof(Func<object, float>));
        }

        static Action<object, float> BuildFieldSetter(Type ownerType, FieldInfo field)
        {
            var dm = new DynamicMethod(
                "Ugevr_SetRenderScaleField_" + ownerType.Name,
                typeof(void),
                new[] { typeof(object), typeof(float) },
                typeof(SrpRenderScaleSink).Module,
                true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(ownerType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, ownerType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, field);
            il.Emit(OpCodes.Ret);
            return (Action<object, float>)dm.CreateDelegate(typeof(Action<object, float>));
        }

        static bool IsNullOrDestroyedUnityObject(object obj)
        {
            if (obj == null) return true;
            var unityObj = obj as UnityEngine.Object;
            return !object.ReferenceEquals(unityObj, null) && unityObj == null;
        }
    }

    // Opt-in, zero-alloc Pillar #2 adapter bridging SrpStereoQualityRecommendation.RenderScale
    // to URP/HDRP render-scale control with strict [0.5, 1.5] clamping, deadband + cooldown
    // thrash protection, record-before-mutate baseline tracking, and retryable exact restore.
    public sealed class SrpStereoDynamicResolutionAdapter : IDisposable
    {
        readonly SrpStereoDynamicResolutionConfig config;
        readonly ISrpRenderScaleSink sink;
        readonly ISrpTrackedRenderScaleSink trackedSink;

        bool hasBaseline;
        float baselineScale;
        bool hasAppliedScale;
        float appliedScale;
        bool hasPendingWriteScale;
        float pendingWriteScale;
        bool dirty;
        bool restored;
        bool disposed;
        int framesSinceLastApply;
        bool hasCommittedApply;

        long applyCount;
        long skippedDeadbandCount;
        long skippedCooldownCount;
        long failureCount;

        public SrpStereoDynamicResolutionConfig Config => config;
        public bool Enabled => config.Enabled;
        public bool Disposed => disposed;
        public bool HasBaseline => hasBaseline;
        public float BaselineScale => hasBaseline ? baselineScale : 1.0f;
        public bool HasAppliedScale => hasAppliedScale;
        public float AppliedScale => hasAppliedScale ? appliedScale : BaselineScale;
        public bool Dirty => dirty;
        public bool Restored => restored;

        public static SrpStereoDynamicResolutionAdapter CreateForUnity(
            SrpStereoDynamicResolutionConfig config,
            Func<object> getActivePipelineAsset = null)
        {
            if (!config.Enabled)
                return null;
            return new SrpStereoDynamicResolutionAdapter(config, new SrpRenderScaleSink(getActivePipelineAsset));
        }

        public static SrpStereoDynamicResolutionAdapter CreateForSink(
            SrpStereoDynamicResolutionConfig config,
            ISrpRenderScaleSink sink)
        {
            if (!config.Enabled || sink == null)
                return null;
            return new SrpStereoDynamicResolutionAdapter(config, sink);
        }

        public SrpStereoDynamicResolutionAdapter(
            SrpStereoDynamicResolutionConfig config,
            ISrpRenderScaleSink sink)
        {
            this.config = config;
            this.sink = sink;
            trackedSink = sink as ISrpTrackedRenderScaleSink;
        }

        // Applies a bounded render-scale recommendation with deadband and cooldown protection.
        // Returns true if the sink's render scale satisfies the recommendation (newly applied or
        // already within deadband); returns false fail-closed when disabled, disposed, invalid,
        // blocked by cooldown, or sink read/write fails.
        public bool ApplyRecommendation(ref SrpStereoQualityRecommendation recommendation)
        {
            if (!config.Enabled || disposed)
                return false;

            if (!recommendation.Enabled ||
                !SrpStereoDynamicResolutionConfig.IsFinite(recommendation.RenderScale) ||
                recommendation.RenderScale <= 0f)
            {
                ++failureCount;
                return false;
            }

            return ApplyScale(recommendation.RenderScale);
        }

        public bool ApplyScale(float targetScale)
        {
            if (!config.Enabled || disposed)
                return false;

            if (!SrpStereoDynamicResolutionConfig.IsFinite(targetScale) || targetScale <= 0f)
            {
                ++failureCount;
                return false;
            }

            if (sink == null)
            {
                ++failureCount;
                return false;
            }

            // If the active pipeline asset swapped while holding a baseline for a previous asset,
            // restore the previous asset first before reading or mutating the new asset.
            if (hasBaseline && trackedSink != null && trackedSink.HasTargetChanged && !Restore())
                return false;

            if (!sink.IsAvailable)
            {
                ++failureCount;
                return false;
            }

            float clamped = SrpStereoDynamicResolutionConfig.Clamp(targetScale, config.MinScale, config.MaxScale);

            if (!hasBaseline)
            {
                float initial;
                bool readOk;
                try
                {
                    readOk = sink.TryReadScale(out initial);
                }
                catch
                {
                    readOk = false;
                    initial = 0f;
                }

                if (!readOk || !SrpStereoDynamicResolutionConfig.IsFinite(initial) || initial <= 0f)
                {
                    ++failureCount;
                    return false;
                }

                baselineScale = initial;
                hasBaseline = true;
                appliedScale = initial;
                hasAppliedScale = true;
                restored = false;
            }

            if (hasCommittedApply && framesSinceLastApply < int.MaxValue)
                ++framesSinceLastApply;

            float delta = Math.Abs(clamped - appliedScale);
            if ((delta < config.ChangeDeadband || delta == 0f) &&
                appliedScale >= config.MinScale && appliedScale <= config.MaxScale)
            {
                ++skippedDeadbandCount;
                return true;
            }

            if (hasCommittedApply && framesSinceLastApply < config.CooldownFrames)
            {
                ++skippedCooldownCount;
                return false;
            }

            // Record restore intent BEFORE mutating so even a mutate-then-throw sink
            // retains baseline and remains restorable on Restore() / Dispose().
            dirty = true;
            restored = false;
            pendingWriteScale = clamped;
            hasPendingWriteScale = true;

            bool writeOk;
            try
            {
                writeOk = sink.TryWriteScale(clamped);
            }
            catch
            {
                writeOk = false;
            }

            if (!writeOk)
            {
                ++failureCount;
                return false;
            }

            appliedScale = clamped;
            hasAppliedScale = true;
            hasPendingWriteScale = false;
            hasCommittedApply = true;
            framesSinceLastApply = 0;
            ++applyCount;
            return true;
        }

        // Drops ownership without writing back the old baseline (used when the game
        // edits renderScale externally so the foreign edit is preserved).
        public void RelinquishOwnership()
        {
            if (trackedSink != null)
                trackedSink.ReleaseTrackedTarget();
            dirty = false;
            restored = false;
            ForgetTrackedBaseline();
        }

        // Restores the exact captured baseline render scale unless the live asset value
        // was externally modified by the game, in which case ownership is relinquished.
        // Retryable on sink failure/throw: retains baseline and dirty state until restore succeeds.
        public bool Restore()
        {
            if (!hasBaseline)
            {
                if (trackedSink != null)
                    trackedSink.ReleaseTrackedTarget();
                return true;
            }

            if (!dirty)
            {
                if (trackedSink != null)
                {
                    trackedSink.ReleaseTrackedTarget();
                    ForgetTrackedBaseline();
                }
                restored = true;
                return true;
            }

            if (sink == null)
            {
                ++failureCount;
                return false;
            }

            bool writeOk;
            bool relinquished = false;
            var srpSink = trackedSink as SrpRenderScaleSink;
            if (srpSink != null)
            {
                try
                {
                    float observedAfterFailedWrite;
                    writeOk = srpSink.TryRestoreTrackedScale(
                        baselineScale,
                        hasAppliedScale ? appliedScale : float.NaN,
                        hasPendingWriteScale ? pendingWriteScale : float.NaN,
                        out relinquished,
                        out observedAfterFailedWrite);
                    if (!writeOk && SrpStereoDynamicResolutionConfig.IsFinite(observedAfterFailedWrite) && observedAfterFailedWrite > 0f)
                    {
                        pendingWriteScale = observedAfterFailedWrite;
                        hasPendingWriteScale = true;
                    }
                }
                catch
                {
                    writeOk = false;
                }
            }
            else if (trackedSink != null)
            {
                try
                {
                    writeOk = trackedSink.TryRestoreTrackedScale(baselineScale);
                }
                catch
                {
                    writeOk = false;
                }
            }
            else
            {
                if (!sink.IsAvailable)
                {
                    ++failureCount;
                    return false;
                }

                try
                {
                    if ((hasAppliedScale || hasPendingWriteScale) && sink.TryReadScale(out float live))
                    {
                        bool matchesOwned = (hasAppliedScale && live == appliedScale) ||
                                            (hasPendingWriteScale && live == pendingWriteScale);
                        if (!matchesOwned)
                        {
                            relinquished = true;
                            writeOk = true;
                        }
                        else
                        {
                            writeOk = sink.TryWriteScale(baselineScale);
                        }
                    }
                    else
                    {
                        writeOk = sink.TryWriteScale(baselineScale);
                    }
                }
                catch
                {
                    writeOk = false;
                }
            }

            if (!writeOk)
            {
                ++failureCount;
                restored = false;
                return false;
            }

            if (relinquished)
            {
                ForgetTrackedBaseline();
                dirty = false;
                restored = false;
                return true;
            }

            if (trackedSink != null)
                ForgetTrackedBaseline();
            else
            {
                appliedScale = baselineScale;
                hasAppliedScale = true;
                hasPendingWriteScale = false;
            }
            dirty = false;
            restored = true;
            hasCommittedApply = false;
            framesSinceLastApply = 0;
            return true;
        }

        void ForgetTrackedBaseline()
        {
            hasBaseline = false;
            hasAppliedScale = false;
            hasPendingWriteScale = false;
            hasCommittedApply = false;
            framesSinceLastApply = 0;
        }

        public SrpStereoDynamicResolutionDiagnostics ReadDiagnostics()
        {
            return new SrpStereoDynamicResolutionDiagnostics(
                config.Enabled,
                hasBaseline,
                BaselineScale,
                hasAppliedScale,
                AppliedScale,
                applyCount,
                skippedDeadbandCount,
                skippedCooldownCount,
                failureCount,
                restored,
                dirty);
        }

        public void Dispose()
        {
            if (!disposed)
            {
                disposed = true;
            }
            if (dirty)
            {
                Restore();
            }
        }
    }
}
