using System;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    public enum DynamicResolutionUpscaler
    {
        Auto = 0,
        Bilinear = 1,
        Cas = 2,
        SubRect = 3
    }

    internal interface ISpatialUpscaler
    {
        bool IsAvailable { get; }
        bool TryUpscalePair(RenderTexture leftSource, RenderTexture rightSource,
            RenderTexture leftDestination, RenderTexture rightDestination, float sharpness);
    }

    internal struct SubRectAdmissionContext
    {
        internal bool IsOpenVr;
        internal bool IsD3D11;
        internal bool NativeCasAvailable;
        internal bool HasScreenSpacePostFx;
        internal bool MsaaParityVerified;
        internal bool ViewportParityVerified;
    }

    internal readonly struct UpscalerSelectionResult
    {
        internal readonly DynamicResolutionUpscaler Requested;
        internal readonly DynamicResolutionUpscaler Effective;
        internal readonly bool SubRectAdmitted;
        internal readonly string Reason;

        internal UpscalerSelectionResult(
            DynamicResolutionUpscaler requested,
            DynamicResolutionUpscaler effective,
            bool subRectAdmitted,
            string reason)
        {
            Requested = requested;
            Effective = effective;
            SubRectAdmitted = subRectAdmitted;
            Reason = reason;
        }
    }

    internal static class DynamicResolutionUpscalerConfig
    {
        internal const string EnvUpscaler = "UGEVR_DYNRES_UPSCALER";
        internal const float DefaultSharpness = 0.6f;

        static readonly string[] ScreenSpacePostFxTypeTokens =
        {
            "PostProcess",
            "Bloom",
            "TemporalAntiAliasing",
            "TAA",
            "ImageEffect",
            "AmbientOcclusion",
            "SSAO",
            "SSR",
            "MotionBlur",
            "DepthOfField",
            "Vignette",
            "ColorGrading",
            "Tonemapping",
            "Antialiasing",
            "ChromaticAberration"
        };

        internal static DynamicResolutionUpscaler ResolveMode(DynamicResolutionUpscaler configured,
            Func<string, string> getEnv = null)
        {
            string raw = null;
            try
            {
                raw = getEnv != null ? getEnv(EnvUpscaler) : Environment.GetEnvironmentVariable(EnvUpscaler);
            }
            catch (Exception) { }
            if (!String.IsNullOrEmpty(raw))
            {
                string trimmed = raw.Trim();
                if (String.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase))
                    return DynamicResolutionUpscaler.Auto;
                if (String.Equals(trimmed, "bilinear", StringComparison.OrdinalIgnoreCase))
                    return DynamicResolutionUpscaler.Bilinear;
                if (String.Equals(trimmed, "cas", StringComparison.OrdinalIgnoreCase))
                    return DynamicResolutionUpscaler.Cas;
                if (String.Equals(trimmed, "subrect", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(trimmed, "sub-rect", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(trimmed, "sub_rect", StringComparison.OrdinalIgnoreCase))
                    return DynamicResolutionUpscaler.SubRect;
            }
            if (configured < DynamicResolutionUpscaler.Auto || configured > DynamicResolutionUpscaler.SubRect)
                return DynamicResolutionUpscaler.Auto;
            return configured;
        }

        internal static float ClampSharpness(float sharpness)
        {
            if (Single.IsNaN(sharpness) || Single.IsInfinity(sharpness))
                return DefaultSharpness;
            if (sharpness < 0f) return 0f;
            if (sharpness > 1f) return 1f;
            return sharpness;
        }

        internal static bool CanAdmitSubRect(SubRectAdmissionContext context, out string reason)
        {
            if (!context.IsOpenVr)
            {
                reason = "non_openvr_subrect_refused";
                return false;
            }
            if (!context.IsD3D11)
            {
                reason = "non_d3d11_subrect_refused";
                return false;
            }
            if (context.HasScreenSpacePostFx)
            {
                reason = "postfx_present_subrect_refused";
                return false;
            }
            if (!context.MsaaParityVerified)
            {
                reason = "msaa_parity_unverified";
                return false;
            }
            if (!context.ViewportParityVerified)
            {
                reason = "viewport_parity_unverified";
                return false;
            }
            reason = "subrect_admitted";
            return true;
        }

        internal static UpscalerSelectionResult Evaluate(DynamicResolutionUpscaler requested,
            SubRectAdmissionContext context)
        {
            if (requested < DynamicResolutionUpscaler.Auto || requested > DynamicResolutionUpscaler.SubRect)
                requested = DynamicResolutionUpscaler.Auto;

            if (requested == DynamicResolutionUpscaler.Bilinear)
                return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Bilinear, false, "bilinear_requested");

            if (requested == DynamicResolutionUpscaler.Cas)
            {
                if (context.IsD3D11 && context.NativeCasAvailable)
                    return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Cas, false, "cas_admitted");
                return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Bilinear, false,
                    context.IsD3D11 ? "cas_unavailable_bilinear_fallback" : "non_d3d11_bilinear_fallback");
            }

            string subRectReason;
            bool subRectOk = CanAdmitSubRect(context, out subRectReason);

            if (requested == DynamicResolutionUpscaler.SubRect)
            {
                if (subRectOk)
                    return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.SubRect, true, subRectReason);
                if (context.IsD3D11 && context.NativeCasAvailable)
                    return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Cas, false, subRectReason);
                return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Bilinear, false, subRectReason);
            }

            // Auto: prefer D3D11 native CAS (superior sharpness + compatible with all post-FX);
            // fall back to zero-copy SubRect only when CAS is unavailable and every sub-rect safety invariant holds.
            if (context.IsD3D11 && context.NativeCasAvailable)
                return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Cas, false, "cas_preferred");
            if (subRectOk)
                return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.SubRect, true, "cas_unavailable_subrect_admitted");
            return new UpscalerSelectionResult(requested, DynamicResolutionUpscaler.Bilinear, false, subRectReason);
        }

        internal static DynamicResolutionUpscaler SelectEffective(DynamicResolutionUpscaler requested,
            bool isD3D11, bool nativeCasAvailable, bool allowSubRect)
        {
            var context = new SubRectAdmissionContext
            {
                IsOpenVr = allowSubRect,
                IsD3D11 = isD3D11,
                NativeCasAvailable = nativeCasAvailable,
                HasScreenSpacePostFx = !allowSubRect,
                MsaaParityVerified = allowSubRect,
                ViewportParityVerified = allowSubRect
            };
            return Evaluate(requested, context).Effective;
        }

        internal static bool ProbeCameraHasScreenSpacePostFx(Camera camera, object pipelineAsset)
        {
            var pipelineKind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            // HDRP and custom SRPs run full-screen volume/post passes by default: fail closed.
            if (pipelineKind == RenderPipelineKind.HighDefinition ||
                pipelineKind == RenderPipelineKind.CustomSrp)
                return true;

            // Cannot verify absence of screen-space post-FX without a live camera: fail closed.
            if (camera == null)
                return true;

            try
            {
                var components = camera.GetComponents<Component>();
                if (components == null) return true;
                for (int i = 0; i < components.Length; ++i)
                {
                    var component = components[i];
                    if (component == null) continue;
                    var behaviour = component as Behaviour;
                    if (behaviour != null && !behaviour.enabled) continue;
                    var type = component.GetType();
                    if (pipelineKind == RenderPipelineKind.Universal &&
                        IsUrpAdditionalCameraDataWithPostFx(component, type))
                        return true;
                    if (HasOnRenderImage(type) || IsKnownScreenSpacePostFxType(type.Name))
                        return true;
                }
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        static bool IsUrpAdditionalCameraDataWithPostFx(Component component, Type type)
        {
            if (type.Name.IndexOf("AdditionalCameraData", StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (ReadBoolMember(component, type, "renderPostProcessing", "m_RenderPostProcessing", flags))
                return true;
            if (ReadNonZeroIntOrEnumMember(component, type, "antialiasing", "m_Antialiasing", flags))
                return true;
            return false;
        }

        static bool ReadBoolMember(object target, Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                object val = prop.GetValue(target, null);
                return val is bool && (bool)val;
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && field.FieldType == typeof(bool))
            {
                object val = field.GetValue(target);
                return val is bool && (bool)val;
            }
            return false;
        }

        static bool ReadNonZeroIntOrEnumMember(object target, Type type, string propName, string fieldName, BindingFlags flags)
        {
            var prop = type.GetProperty(propName, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0 &&
                (prop.PropertyType == typeof(int) || prop.PropertyType.IsEnum))
            {
                object val = prop.GetValue(target, null);
                if (val != null && Convert.ToInt32(val) != 0) return true;
            }
            var field = type.GetField(fieldName, flags);
            if (field != null && (field.FieldType == typeof(int) || field.FieldType.IsEnum))
            {
                object val = field.GetValue(target);
                if (val != null && Convert.ToInt32(val) != 0) return true;
            }
            return false;
        }

        static bool HasOnRenderImage(Type type)
        {
            return type.GetMethod("OnRenderImage",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
        }

        static bool IsKnownScreenSpacePostFxType(string typeName)
        {
            if (String.IsNullOrEmpty(typeName)) return false;
            for (int i = 0; i < ScreenSpacePostFxTypeTokens.Length; ++i)
            {
                if (typeName.IndexOf(ScreenSpacePostFxTypeTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }

    internal sealed class D3D11NativeSpatialUpscaler : ISpatialUpscaler
    {
        internal delegate int AvailableFn();
        internal delegate IntPtr EventFuncFn();
        internal delegate int StageFn(int slot, IntPtr source, IntPtr destination, float sharpness, int flags);
        internal delegate int StatusFn();

        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrSpatialUpscalerAvailable", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenVrAvailable();
        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrGetSpatialUpscalerEventFunc", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr OpenVrEventFunc();
        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrStageSpatialUpscaleD3D11", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenVrStage(int slot, IntPtr source, IntPtr destination, float sharpness, int flags);
        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrGetSpatialUpscalerStatus", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenVrStatus();

        [DllImport("UGEVR.OpenXR.dll", EntryPoint = "UgevrSpatialUpscalerAvailable", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenXrAvailable();
        [DllImport("UGEVR.OpenXR.dll", EntryPoint = "UgevrGetSpatialUpscalerEventFunc", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr OpenXrEventFunc();
        [DllImport("UGEVR.OpenXR.dll", EntryPoint = "UgevrStageSpatialUpscaleD3D11", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenXrStage(int slot, IntPtr source, IntPtr destination, float sharpness, int flags);
        [DllImport("UGEVR.OpenXR.dll", EntryPoint = "UgevrGetSpatialUpscalerStatus", CallingConvention = CallingConvention.Cdecl)]
        static extern int OpenXrStatus();

        static readonly AvailableFn OpenVrAvailableDelegate = OpenVrAvailable;
        static readonly EventFuncFn OpenVrEventFuncDelegate = OpenVrEventFunc;
        static readonly StageFn OpenVrStageDelegate = OpenVrStage;
        static readonly StatusFn OpenVrStatusDelegate = OpenVrStatus;

        static readonly AvailableFn OpenXrAvailableDelegate = OpenXrAvailable;
        static readonly EventFuncFn OpenXrEventFuncDelegate = OpenXrEventFunc;
        static readonly StageFn OpenXrStageDelegate = OpenXrStage;
        static readonly StatusFn OpenXrStatusDelegate = OpenXrStatus;

        const int PrewarmSlot = 2;
        readonly IntPtr callback;
        readonly StageFn stage;
        readonly StatusFn getStatus;
        readonly Action<IntPtr, int> issueEvent;
        readonly Action<string> log;
        bool faulted;

        public bool IsAvailable { get { return !faulted && callback != IntPtr.Zero && stage != null && issueEvent != null; } }

        internal static D3D11NativeSpatialUpscaler TryCreate(bool openXr, Action<string> log = null)
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) return null;
            Action<IntPtr, int> issue = BindGlIssuePluginEvent();
            if (issue == null) return null;
            return TryCreateCustom(
                openXr ? OpenXrAvailableDelegate : OpenVrAvailableDelegate,
                openXr ? OpenXrEventFuncDelegate : OpenVrEventFuncDelegate,
                openXr ? OpenXrStageDelegate : OpenVrStageDelegate,
                openXr ? OpenXrStatusDelegate : OpenVrStatusDelegate,
                issue,
                log);
        }

        internal static D3D11NativeSpatialUpscaler TryCreateCustom(
            AvailableFn available, EventFuncFn getEventFunc, StageFn stage, StatusFn getStatus,
            Action<IntPtr, int> issueEvent, Action<string> log = null)
        {
            if (available == null || getEventFunc == null || stage == null || getStatus == null || issueEvent == null)
                return null;
            try
            {
                if (available() != 1) return null;
                IntPtr cb = getEventFunc();
                if (cb == IntPtr.Zero) return null;
                if (getStatus() < 0) return null;
                return new D3D11NativeSpatialUpscaler(cb, stage, getStatus, issueEvent, log);
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        static Action<IntPtr, int> BindGlIssuePluginEvent()
        {
            try
            {
                var method = typeof(GL).GetMethod("IssuePluginEvent",
                    BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(IntPtr), typeof(int) }, null);
                if (method == null || method.ReturnType != typeof(void)) return null;
                return (Action<IntPtr, int>)Delegate.CreateDelegate(typeof(Action<IntPtr, int>), method);
            }
            catch (Exception) { return null; }
        }

        D3D11NativeSpatialUpscaler(IntPtr callback, StageFn stage, StatusFn getStatus,
            Action<IntPtr, int> issueEvent, Action<string> log)
        {
            this.callback = callback;
            this.stage = stage;
            this.getStatus = getStatus;
            this.issueEvent = issueEvent;
            this.log = log;
        }

        public bool TryUpscalePair(RenderTexture leftSource, RenderTexture rightSource,
            RenderTexture leftDestination, RenderTexture rightDestination, float sharpness)
        {
            if (!IsAvailable) return false;
            try
            {
                int status = getStatus();
                if (status < 0)
                {
                    Fault("native_status");
                    return false;
                }
                if (!leftSource || !rightSource || !leftDestination || !rightDestination ||
                    !leftSource.IsCreated() || !rightSource.IsCreated() ||
                    !leftDestination.IsCreated() || !rightDestination.IsCreated())
                    return false;

                IntPtr ls = leftSource.GetNativeTexturePtr();
                IntPtr rs = rightSource.GetNativeTexturePtr();
                IntPtr ld = leftDestination.GetNativeTexturePtr();
                IntPtr rd = rightDestination.GetNativeTexturePtr();
                if (ls == IntPtr.Zero || rs == IntPtr.Zero || ld == IntPtr.Zero || rd == IntPtr.Zero ||
                    ls == ld || rs == rd || ls == rs || ld == rd)
                    return false;

                // Prewarm shader compilation on the render thread before admitting CAS,
                // keeping this pair on guaranteed managed Bilinear until native status >= 1.
                // Re-issuing on any Idle (0) status is idempotent and ensures a native drain
                // (even before managed code observes Ready) can never strand CAS on Bilinear.
                if (status == 0)
                {
                    if (stage(PrewarmSlot, ld, ld, sharpness, 0) == 1)
                        issueEvent(callback, PrewarmSlot);
                    return false;
                }

                int leftFlags = (leftSource.sRGB ? 1 : 0) | (leftDestination.sRGB ? 2 : 0);
                int rightFlags = (rightSource.sRGB ? 1 : 0) | (rightDestination.sRGB ? 2 : 0);
                if (stage(0, ls, ld, sharpness, leftFlags) != 1) return false;
                if (stage(1, rs, rd, sharpness, rightFlags) != 1) return false;
                issueEvent(callback, 0);
                issueEvent(callback, 1);
                return true;
            }
            catch (DllNotFoundException)
            {
                Fault("dll_missing");
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                Fault("export_missing");
                return false;
            }
        }

        void Fault(string reason)
        {
            if (faulted) return;
            faulted = true;
            if (log != null)
            {
                try { log("VR_DYNRES_UPSCALER falling back to Bilinear reason=" + reason); }
                catch (Exception) { }
            }
        }
    }

    internal sealed class EyeTargetSet
    {
        internal readonly RenderTexture[] Eyes = new RenderTexture[2];
        internal readonly RenderTexture[] BeforeUi = new RenderTexture[2];
        internal readonly RenderTexture[] Uncropped = new RenderTexture[2];
        internal RenderTexture Opaque = null;
        internal ISpatialUpscaler Upscaler = null;
        internal float Sharpness = DynamicResolutionUpscalerConfig.DefaultSharpness;

        // Only the base pair is leased to the native runtime.
        internal void ResolveTo(EyeTargetSet submission)
        {
            if (ReferenceEquals(this, submission)) return;
            ResolveTo(submission.Eyes[0], submission.Eyes[1]);
        }

        internal void ResolveTo(RenderTexture left, RenderTexture right)
        {
            if (ReferenceEquals(Eyes[0], left) && ReferenceEquals(Eyes[1], right)) return;
            if (Upscaler != null && Upscaler.IsAvailable &&
                Upscaler.TryUpscalePair(Eyes[0], Eyes[1], left, right, Sharpness))
            {
                return;
            }
            using (new RenderTargetScope(pushMatrix: false))
            {
                for (int i = 0; i < 2; ++i)
                {
                    var destination = i == 0 ? left : right;
                    GL.sRGBWrite = destination.sRGB;
                    Graphics.Blit(Eyes[i], destination, new Vector2(1, 1), new Vector2(0, 0));
                }
            }
        }
    }

    // Feedback only stages a request. Producers select once outside both eye scopes.
    internal sealed class DynamicEyeTargets : ISrpRenderScaleSink, IDisposable
    {
        const long PoolBudget = 192L * 1024 * 1024;
        readonly SrpStereoDynamicResolutionConfig bounds;
        readonly Func<EyeTargetSize, EyeTargetSet> allocate;
        readonly Action<EyeTargetSet> release;
        readonly int bytesPerPixel;
        readonly DynamicResolutionUpscaler requestedUpscaler;
        readonly DynamicResolutionUpscaler effectiveUpscaler;
        readonly string upscalerReason;
        readonly float sharpness;
        readonly ISpatialUpscaler spatialUpscaler;

        struct Level
        {
            internal float Scale;
            internal EyeTargetSize Size;
            internal EyeTargetSet Targets;
        }

        // 0.50 .. 1.50 in 0.05 steps plus non-grid endpoints.
        readonly Level[] levels = new Level[23];
        int count, selected = -1;
        bool pooled;
        float requested = 1;
        EyeTargetSize basis;

        internal DynamicResolutionUpscaler RequestedUpscaler { get { return requestedUpscaler; } }
        internal DynamicResolutionUpscaler EffectiveUpscaler { get { return effectiveUpscaler; } }
        internal string UpscalerReason { get { return upscalerReason; } }
        internal float Sharpness { get { return sharpness; } }
        internal bool IsSubRectMode { get { return effectiveUpscaler == DynamicResolutionUpscaler.SubRect; } }
        internal bool IsSubRectActive { get { return IsSubRectMode && IsAvailable && selected >= 0 && basis != null; } }
        internal int ActiveSubRectWidth { get { return IsSubRectActive ? levels[selected].Size.Width : 0; } }
        internal int ActiveSubRectHeight { get { return IsSubRectActive ? levels[selected].Size.Height : 0; } }
        internal EyeTargetSet Current { get { return IsSubRectMode || selected < 0 ? null : levels[selected].Targets; } }
        internal EyeTargetSize Size { get { return selected < 0 ? basis : levels[selected].Size; } }

        internal Rect ActiveViewportRect
        {
            get
            {
                if (!IsSubRectActive) return new Rect(0f, 0f, 1f, 1f);
                float u, v;
                levels[selected].Size.SubRectFactors(basis, out u, out v);
                return new Rect(0f, 0f, u, v);
            }
        }

        internal Rect ActivePixelRect
        {
            get
            {
                if (IsSubRectActive)
                    return new Rect(0f, 0f, levels[selected].Size.Width, levels[selected].Size.Height);
                if (basis != null)
                    return new Rect(0f, 0f, basis.Width, basis.Height);
                return new Rect(0f, 0f, 1f, 1f);
            }
        }

        internal DynamicEyeTargets(SrpStereoDynamicResolutionConfig bounds, int bytesPerPixel,
            Func<EyeTargetSize, EyeTargetSet> allocate, Action<EyeTargetSet> release)
            : this(bounds, bytesPerPixel, allocate, release, DynamicResolutionUpscaler.Auto,
                DynamicResolutionUpscalerConfig.DefaultSharpness, null, false)
        {
        }

        internal DynamicEyeTargets(SrpStereoDynamicResolutionConfig bounds, int bytesPerPixel,
            Func<EyeTargetSize, EyeTargetSet> allocate, Action<EyeTargetSet> release,
            DynamicResolutionUpscaler requestedUpscaler, float sharpness,
            ISpatialUpscaler nativeUpscaler, bool allowSubRect = true)
            : this(bounds, bytesPerPixel, allocate, release, requestedUpscaler, sharpness, nativeUpscaler,
                new SubRectAdmissionContext
                {
                    IsOpenVr = allowSubRect,
                    IsD3D11 = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11,
                    NativeCasAvailable = nativeUpscaler != null && nativeUpscaler.IsAvailable,
                    HasScreenSpacePostFx = !allowSubRect,
                    MsaaParityVerified = allowSubRect,
                    ViewportParityVerified = allowSubRect
                })
        {
        }

        internal DynamicEyeTargets(SrpStereoDynamicResolutionConfig bounds, int bytesPerPixel,
            Func<EyeTargetSize, EyeTargetSet> allocate, Action<EyeTargetSet> release,
            DynamicResolutionUpscaler requestedUpscaler, float sharpness,
            ISpatialUpscaler nativeUpscaler, SubRectAdmissionContext admission)
        {
            this.bounds = bounds;
            this.bytesPerPixel = bytesPerPixel;
            this.allocate = allocate;
            this.release = release;
            this.requestedUpscaler = requestedUpscaler;
            this.sharpness = DynamicResolutionUpscalerConfig.ClampSharpness(sharpness);
            admission.NativeCasAvailable = nativeUpscaler != null && nativeUpscaler.IsAvailable;
            var selection = DynamicResolutionUpscalerConfig.Evaluate(requestedUpscaler, admission);
            this.effectiveUpscaler = selection.Effective;
            this.upscalerReason = selection.Reason;
            this.spatialUpscaler = this.effectiveUpscaler == DynamicResolutionUpscaler.Cas ? nativeUpscaler : null;
            IsAvailable = true;
        }

        public bool IsAvailable { get; private set; }
        public bool TryReadScale(out float scale) { scale = requested; return IsAvailable; }
        public bool TryWriteScale(float scale)
        {
            if (!IsAvailable || !SrpStereoDynamicResolutionConfig.IsFinite(scale) ||
                (scale != 1 && (scale < bounds.MinScale || scale > bounds.MaxScale))) return false;
            requested = scale;
            return true;
        }

        EyeTargetSet AllocateLevel(EyeTargetSize size)
        {
            var set = allocate(size);
            if (set != null)
            {
                set.Upscaler = spatialUpscaler;
                set.Sharpness = sharpness;
            }
            return set;
        }

        void Add(float scale, int maximum)
        {
            if (IsSubRectMode && scale > 1f) return;
            if (scale == 1 || (count > 0 && levels[count - 1].Scale == scale)) return;
            float upper = IsSubRectMode ? Math.Min(bounds.MaxScale, 1f) : bounds.MaxScale;
            var size = new EyeTargetSize(basis, scale, bounds.MinScale, upper, maximum);
            if (size.Width == basis.Width && size.Height == basis.Height) return;
            levels[count++] = new Level { Scale = scale, Size = size };
        }

        void Prepare(EyeTargetSize size, int maximum)
        {
            Clear();
            basis = size;
            float maxLimit = IsSubRectMode ? Math.Min(bounds.MaxScale, 1f) : bounds.MaxScale;
            if (bounds.MinScale <= maxLimit) Add(bounds.MinScale, maximum);
            for (int i = 10; i <= 30; ++i)
            {
                float scale = i / 20f;
                if (scale > bounds.MinScale && scale < maxLimit) Add(scale, maximum);
            }
            if (maxLimit >= bounds.MinScale) Add(maxLimit, maximum);
            // SubRect renders directly into a scaled viewport on the base eye target
            // without allocating the intermediate RT pool.
            if (IsSubRectMode)
            {
                pooled = false;
                return;
            }
            long bytes = 0;
            for (int i = 0; i < count; ++i)
                bytes += (long)levels[i].Size.Width * levels[i].Size.Height * bytesPerPixel;
            // Large launch scales and diagnostic copies can make the full ladder
            // impractical. In that case keep only the selected level between steps.
            pooled = bytes <= PoolBudget;
            if (!pooled) return;
            try
            {
                for (int i = 0; i < count; ++i) levels[i].Targets = AllocateLevel(levels[i].Size);
            }
            catch
            {
                Clear();
                throw;
            }
        }

        // OpenXR already negotiated the base extent, including V5's launch scale.
        internal EyeTargetSet BeginPair(int width, int height, int maximum)
        {
            if (!IsAvailable) return null;
            if (basis == null || basis.Width != width || basis.Height != height)
                Prepare(new EyeTargetSize((uint)width, (uint)height, "1", maximum), maximum);
            BeginPair(basis, maximum);
            return Current;
        }

        internal void BeginPair(EyeTargetSize size, int maximum)
        {
            if (!IsAvailable) return;
            if (basis != size) Prepare(size, maximum);
            float effectiveRequested = IsSubRectMode && requested > 1f ? 1f : requested;
            int next = -1;
            float distance = effectiveRequested == 1 || bounds.MaxScale >= 1
                ? Math.Abs(1 - effectiveRequested) : float.MaxValue;
            for (int i = 0; i < count && distance > 0; ++i)
            {
                float delta = Math.Abs(levels[i].Scale - effectiveRequested);
                if (delta < distance) { next = i; distance = delta; }
            }
            if (selected == next) return;
            if (IsSubRectMode)
            {
                selected = next;
                return;
            }
            if (next >= 0 && levels[next].Targets == null)
                levels[next].Targets = AllocateLevel(levels[next].Size);
            int old = selected;
            selected = next;
            if (!pooled && old >= 0) Release(old);
        }

        void Release(int index)
        {
            var set = levels[index].Targets;
            levels[index].Targets = null;
            if (set != null) release(set);
        }

        void Clear()
        {
            selected = -1;
            for (int i = 0; i < count; ++i) Release(i);
            count = 0;
            basis = null;
        }

        public void Dispose()
        {
            IsAvailable = false;
            requested = 1;
            Clear();
        }
    }
}
