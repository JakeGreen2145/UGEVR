using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr
{
    // Both shared-cull routes use the same scene policy. A missing portal is
    // only a temporary hint since an inactive object can be enabled in place.
    internal sealed class SrpOcclusionAdmission : IDisposable
    {
        internal const int RefreshInterval = 60;
        static readonly Type area = typeof(Camera).Assembly.GetType("UnityEngine.OcclusionArea", false);
        static readonly Type portal = typeof(Camera).Assembly.GetType("UnityEngine.OcclusionPortal", false);
        readonly bool allowed = SrpCullContext.AllowsUnion(RuntimeSettings.Read(SrpCullContext.OcclusionEnvironment));
        readonly Action invalidate;
        bool watching, preserve;
        int remaining;
        internal long SceneGeneration { get; private set; }
        internal string Reason { get; private set; }

        internal SrpOcclusionAdmission(Action invalidate = null) { this.invalidate = invalidate; }

        internal bool Admit(bool removeOcclusion, out long generation, Func<bool> sceneHint = null)
        {
            generation = SceneGeneration;
            Reason = null;
            if (removeOcclusion && !allowed)
            {
                Reason = "occlusion_policy_disabled";
                return false;
            }
            try
            {
                if (!watching)
                {
#if UGEVR_UNITY53
                    Reason = "scene_events_unavailable";
                    return false;
#else
                    watching = true;
                    SceneManager.sceneLoaded += SceneLoaded;
                    SceneManager.sceneUnloaded += SceneUnloaded;
                    SceneManager.activeSceneChanged += SceneChanged;
#endif
                }
                if (removeOcclusion)
                {
                    if (remaining == 0)
                    {
                        preserve = sceneHint != null ? sceneHint() : HasHint(area) || HasHint(portal);
                        remaining = RefreshInterval;
                    }
                    --remaining;
                    if (preserve) Reason = "occlusion_scene_hint_refused";
                }
                if (generation != SceneGeneration)
                {
                    remaining = 0;
                    Reason = "occlusion_scene_changed";
                }
                return Reason == null;
            }
            catch
            {
                Dispose();
                Reason = "occlusion_scene_hint_refused";
                return false;
            }
        }

        static bool HasHint(Type type) => type != null && UnityEngine.Object.FindObjectsOfType(type).Length != 0;

        void SceneChanged(Scene previous, Scene next) => SceneUnloaded(previous);
#if !UGEVR_UNITY53
        void SceneLoaded(Scene scene, LoadSceneMode mode) => SceneUnloaded(scene);
#endif
        void SceneUnloaded(Scene scene)
        {
            ++SceneGeneration;
            remaining = 0;
            invalidate?.Invoke();
        }

        public void Dispose()
        {
            if (!watching) return;
            watching = false;
#if !UGEVR_UNITY53
            try { SceneManager.sceneLoaded -= SceneLoaded; } catch { }
            try { SceneManager.sceneUnloaded -= SceneUnloaded; } catch { }
            try { SceneManager.activeSceneChanged -= SceneChanged; } catch { }
#endif
            SceneUnloaded(default);
        }
    }

    // CullingResults point into Unity's current render context. A handle can
    // only authorize reuse in the outer Render call that produced it.
    internal abstract class SrpCullContext
    {
        sealed class Handle
        {
            public SrpCullContext Owner;
            public long Generation;
            public ulong Token;
        }

        int depth;
        int cameraDepth;
        long generation;
        protected bool hasCapture;
        protected Camera authorizedLeftCamera;
        protected Camera authorizedRightCamera;
        protected int capturedCullingMask;
        protected bool capturedOcclusion;
        protected bool capturedOrthographic;
        protected bool hasCapturedCameraState;
        internal const string OcclusionEnvironment = "UGEVR_SRP_UNION_OCCLUSION";
        internal bool HasParameterGuard { get; set; }
        internal bool AllowOcclusionRemoval { get; private set; }
        internal string OcclusionReason { get; private set; }
        internal string NativeLeftRefusal { get; private set; }
        internal string NativeRightRefusal { get; private set; }
        internal readonly SrpOcclusionAdmission Admission;
        long admittedGeneration = -1, armedGeneration = -1;
        bool admittedRemoval;
        protected SrpCullContext() { Admission = new SrpOcclusionAdmission(SceneChanged); }
        bool armed, attempted, verified;
        Matrix4x4 unionMatrix;
        int unionMask;
        float unionFarClip;
        bool unionLayerCullSpherical;
        Camera currentCamera;
        internal Action OnRecorded;

        internal static bool AllowsUnion(string value) => string.IsNullOrEmpty(value) || value == "1";

        internal bool CanRemoveOcclusion(Func<bool> sceneHint = null) => AdmitUnion(true, sceneHint);

        internal bool AdmitUnion(bool removeOcclusion, Func<bool> sceneHint = null)
        {
            NativeLeftRefusal = NativeRightRefusal = null;
            admittedGeneration = -1;
            if (!HasParameterGuard)
            {
                OcclusionReason = "occlusion_parameters_unavailable";
                return false;
            }
            if (!Admission.Admit(removeOcclusion, out long generation, sceneHint))
            {
                OcclusionReason = Admission.Reason;
                return false;
            }
            admittedRemoval = removeOcclusion;
            admittedGeneration = generation;
            return true;
        }

        void SceneChanged()
        {
            OcclusionReason = "occlusion_scene_changed";
            DisarmUnion();
        }

        internal bool ArmUnion(Camera camera, bool occlusion)
        {
            if (!HasParameterGuard || admittedGeneration != Admission.SceneGeneration || admittedRemoval != occlusion)
            {
                DisarmUnion();
                return false;
            }
            armedGeneration = admittedGeneration;
            unionMatrix = camera.cullingMatrix;
            unionMask = camera.cullingMask;
            unionFarClip = camera.farClipPlane;
            unionLayerCullSpherical = camera.layerCullSpherical;
            AllowOcclusionRemoval = occlusion;
            armed = armedGeneration == Admission.SceneGeneration;
            attempted = verified = false;
            OcclusionReason = armed ? "occlusion_pending" : "occlusion_scene_changed";
            return armed;
        }

        internal void DisarmUnion()
        {
            ResetCapture();
            armedGeneration = -1;
            armed = attempted = verified = AllowOcclusionRemoval = false;
        }

        internal bool TryBeginUnionCull(Camera camera)
        {
            var left = ResolveCamera(camera);
            if (!armed || armedGeneration != Admission.SceneGeneration || !IsOuterScope ||
                left == null || !ReferenceEquals(left, authorizedLeftCamera))
                return false;
            verified = false;
            if (attempted || authorizedRightCamera == null || ReferenceEquals(left, authorizedRightCamera) ||
                !MatchesLeft(left))
            {
                OcclusionReason = "occlusion_camera_state_mismatch";
                armed = false;
                return false;
            }
            attempted = true;
            return true;
        }

        bool MatchesLeft(Camera left) => left != null && !left.orthographic &&
            left.useOcclusionCulling == AllowOcclusionRemoval && left.cullingMask == unionMask &&
            left.farClipPlane == unionFarClip && left.layerCullSpherical == unionLayerCullSpherical &&
            UnityValue.ExactFiniteMatrixEqual(left.cullingMatrix, unionMatrix);

        protected bool CanPublish(Camera left)
        {
            if (!HasParameterGuard && ReferenceEquals(authorizedLeftCamera, null)) return true;
            if (armed && !attempted) OcclusionReason = "occlusion_native_cull_unobserved";
            return armed && verified && armedGeneration == Admission.SceneGeneration && MatchesLeft(left);
        }

        internal readonly SrpCullLimits Limits = new SrpCullLimits();
        internal float UnionFarClip => unionFarClip;
        internal bool PlanarDefaultFarClipAllowed =>
            !unionLayerCullSpherical && unionFarClip > 0f &&
            authorizedLeftCamera != null && !authorizedLeftCamera.layerCullSpherical &&
            authorizedRightCamera != null && !authorizedRightCamera.layerCullSpherical &&
            authorizedRightCamera.farClipPlane == unionFarClip;

        internal bool MatchesUnion(Matrix4x4 matrix, uint mask, bool publish) =>
            mask == unchecked((uint)unionMask) && (!publish || UnityValue.ExactFiniteMatrixEqual(matrix, unionMatrix));

        internal bool CompatibleOrigin(Vector3 left, Vector3 right) => UnityValue.Same(left, right) ||
            (authorizedLeftCamera && authorizedRightCamera &&
             UnityValue.Same(left, authorizedLeftCamera.transform.position) &&
             UnityValue.Same(right, authorizedRightCamera.transform.position));

        internal void RefuseNative(string reason)
        {
            if (RightEyeBound) NativeRightRefusal = reason;
            else NativeLeftRefusal = reason;
            OcclusionReason = reason;
            ResetCapture();
        }

        internal void NoteCullOptions(bool requested)
        {
            if (!armed || !attempted) return;
            verified = true;
            OcclusionReason = requested ? "occlusion_union_cleared" :
                AllowOcclusionRemoval ? "occlusion_option_disabled" : "occlusion_camera_disabled";
        }

        public bool InRender => depth > 0;
        public int Depth => depth;
        public long Generation => generation;
        public bool RightEyeBound { get; protected set; }
        public long CrossContextRefusals { get; private set; }
        public long CullCallsSkipped { get; protected set; }
        public long LeftCullCount { get; protected set; }
        public long RightCullCount { get; protected set; }

        public void AuthorizeCameras(Camera left, Camera right, bool disableOcclusion = false)
        {
            authorizedLeftCamera = left;
            authorizedRightCamera = right;
            if (disableOcclusion && AllowOcclusionRemoval) DisarmUnion();
        }

        public void ClearAuthorizedCameras()
        {
            authorizedLeftCamera = null;
            authorizedRightCamera = null;
            DisarmUnion();
            currentCamera = null;
            cameraDepth = 0;
        }

        public void BeginCamera(Camera camera)
        {
            ++cameraDepth;
            if (cameraDepth == 1)
            {
                currentCamera = camera;
                if (authorizedLeftCamera != null &&
                    !ReferenceEquals(camera, authorizedLeftCamera) &&
                    !ReferenceEquals(camera, authorizedRightCamera) &&
                    (hasCapture || RightEyeBound))
                {
                    ResetCapture();
                }
            }
            else if (hasCapture || RightEyeBound)
            {
                // Nested camera render (probe/reflection/overlay) invalidates shared culling.
                ResetCapture();
            }
        }

        public void EndCamera()
        {
            if (cameraDepth > 0 && --cameraDepth == 0)
                currentCamera = null;
        }

        // Two-phase HDRP pipelines call BeginCameraRendering(eye0) then BeginCameraRendering(eye1)
        // before either EndCameraRendering fires, so they validate camera identity explicitly in
        // TryCull and only invalidate here when an unexpected foreign camera begins.
        public void NotifyTwoPhaseCameraBegin(Camera camera)
        {
            if (camera != null && authorizedLeftCamera != null &&
                !ReferenceEquals(camera, authorizedLeftCamera) &&
                !ReferenceEquals(camera, authorizedRightCamera) &&
                (hasCapture || RightEyeBound))
            {
                ResetCapture();
            }
        }

        public void Invalidate()
        {
            ResetCapture();
        }

        public void BeginRender()
        {
            if (depth++ == 0)
            {
                ++generation;
                ResetCapture();
            }
            else if (hasCapture || RightEyeBound)
            {
                // Nested Render() inside an active stereo render invalidates shared culling.
                ResetCapture();
            }
        }

        public void EndRender()
        {
            if (depth > 0 && --depth == 0)
            {
                OnRecorded = null;
                currentCamera = null;
                cameraDepth = 0;
                ResetCapture();
            }
        }

        public void Close()
        {
            DisarmUnion();
            Admission.Dispose();
            depth = 0;
            cameraDepth = 0;
            currentCamera = null;
            authorizedLeftCamera = null;
            authorizedRightCamera = null;
            OnRecorded = null;
            ResetCapture();
        }

        protected void ResetCapture()
        {
            verified = false;
            RightEyeBound = false;
            hasCapture = false;
            hasCapturedCameraState = false;
            ClearResults();
        }

        protected Camera ResolveCamera(Camera explicitCamera) => explicitCamera ?? currentCamera;
        protected bool SceneCurrent => armedGeneration == Admission.SceneGeneration;
        protected bool IsOuterScope => depth == 1 && cameraDepth <= 1;
        protected bool IsAuthorizedLeft(Camera camera) =>
            ReferenceEquals(authorizedLeftCamera, null) || ReferenceEquals(camera, authorizedLeftCamera);
        protected bool IsAuthorizedRight(Camera camera) =>
            ReferenceEquals(authorizedRightCamera, null) || ReferenceEquals(camera, authorizedRightCamera);
        internal bool IsAuthorizedRightCamera(Camera camera) => IsAuthorizedRight(ResolveCamera(camera));

        protected abstract void ClearResults();

        public bool Capture(ulong token, ref object handle)
        {
            if (token == 0) return false;
            if (depth != 1 || !hasCapture)
            {
                ++CrossContextRefusals;
                return false;
            }

            var slot = handle as Handle;
            if (slot == null || !ReferenceEquals(slot.Owner, this))
                handle = slot = new Handle { Owner = this };
            slot.Token = token;
            slot.Generation = generation;
            return true;
        }

        public bool Bind(ulong token, object handle)
        {
            var slot = handle as Handle;
            if (token == 0 || slot == null || slot.Token != token || !ReferenceEquals(slot.Owner, this))
                return false;
            if (depth != 1 || !hasCapture || slot.Generation != generation)
            {
                ++CrossContextRefusals;
                return false;
            }
            RightEyeBound = true;
            return true;
        }

        public void Restore() => RightEyeBound = false;

        public void Release(ref object handle)
        {
            var slot = handle as Handle;
            if (slot != null && ReferenceEquals(slot.Owner, this))
            {
                slot.Owner = null;
                slot.Token = 0;
            }
            handle = null;
        }
    }

    // The pipeline supplies its concrete result type when installing the hook.
    // Value-type results (URP / HDRP 7) stay unboxed; reference-type results
    // (HDRP 14 class HDCullingResults) are cleared to null at the outer render boundary.
    internal sealed class SrpCullContext<T> : SrpCullContext
    {
        T results;

        public void ObserveNativeCull(Camera camera = null)
        {
            if (!IsOuterScope) return;
            var effective = ResolveCamera(camera);
            if (authorizedLeftCamera != null && ReferenceEquals(effective, authorizedLeftCamera))
                ++LeftCullCount;
            else if (authorizedRightCamera != null && ReferenceEquals(effective, authorizedRightCamera))
                ++RightCullCount;
        }

        public bool CanRecord(Camera camera = null)
        {
            if (!IsOuterScope || RightEyeBound) return false;
            var effective = ResolveCamera(camera);
            if (!IsAuthorizedLeft(effective)) return false;
            return true;
        }

        public void Record(T value, Camera camera = null)
        {
            if (!IsOuterScope)
            {
                if (hasCapture || RightEyeBound) ResetCapture();
                return;
            }
            if (RightEyeBound)
            {
                ResetCapture();
                return;
            }
            var effective = ResolveCamera(camera);
            if (!IsAuthorizedLeft(effective))
            {
                if (hasCapture) ResetCapture();
                return;
            }
            // A call-site match alone cannot authorize a result. HDRP may
            // return without calling Cull, or use an unsupported call shape.
            if (!CanPublish(effective))
            {
                ++LeftCullCount;
                ResetCapture();
                return;
            }
            results = value;
            hasCapture = true;
            if (effective != null)
            {
                capturedCullingMask = effective.cullingMask;
                capturedOcclusion = effective.useOcclusionCulling;
                capturedOrthographic = effective.orthographic;
                hasCapturedCameraState = true;
            }
            else
            {
                hasCapturedCameraState = false;
            }
            ++LeftCullCount;
            var callback = OnRecorded;
            if (callback != null)
            {
                OnRecorded = null;
                callback();
            }
        }

        internal bool TryReuse<TParams>(ref TParams parameters, out T value, Camera camera = null)
            where TParams : struct
        {
            value = default;
            if (!RightEyeBound || !hasCapture) return false;
            string refusal = SrpNativeParameters<TParams>.Check(this, ref parameters, false, out _);
            if (refusal != null)
            {
                RefuseNative(refusal);
                return false;
            }
            return Consume(out value, camera);
        }

        public bool TryReuse(out T value, Camera camera = null)
        {
            value = default;
            return !HasParameterGuard && Consume(out value, camera);
        }

        bool Consume(out T value, Camera camera)
        {
            if (!IsOuterScope)
            {
                if (RightEyeBound || hasCapture) ResetCapture();
                value = default(T);
                return false;
            }
            if (!RightEyeBound || !hasCapture)
            {
                value = default(T);
                return false;
            }
            var effective = ResolveCamera(camera);
            if (!IsAuthorizedRight(effective))
            {
                // Foreign camera attempted to cull while right-eye reuse was armed; disarm immediately.
                ResetCapture();
                value = default(T);
                return false;
            }
            // Revalidate Eye 1 culling compatibility at consumption time so post-bind mutations
            // (e.g. an Eye 1 BeginCameraRendering callback changing cullingMask or enabling occlusion)
            // cannot bypass the validated, unoccluded native union call.
            if (hasCapturedCameraState &&
                (effective == null || effective.cullingMask != capturedCullingMask ||
                 effective.orthographic != capturedOrthographic ||
                 capturedOcclusion != effective.useOcclusionCulling ||
                 (capturedOcclusion && !AllowOcclusionRemoval) ||
                 (HasParameterGuard && (!SceneCurrent || authorizedLeftCamera == null))))
            {
                ResetCapture();
                value = default(T);
                return false;
            }
            // One-shot consumption for the authorized right eye.
            RightEyeBound = false;
            ++CullCallsSkipped;
            ++RightCullCount;
            value = results;
            return true;
        }

        protected override void ClearResults() => results = default(T);
    }

    // Zero-allocation struct equality for ScriptableRenderContext (and test stubs that
    // may not implement IEquatable<T>, where EqualityComparer<T>.Default would box).
    internal static class SrpContextEquality<TContext> where TContext : struct
    {
        public delegate bool EqualsDelegate(ref TContext a, ref TContext b);
        public static readonly EqualsDelegate AreEqual = Build();

        static EqualsDelegate Build()
        {
            if (typeof(IEquatable<TContext>).IsAssignableFrom(typeof(TContext)))
            {
                var cmp = EqualityComparer<TContext>.Default;
                return (ref TContext a, ref TContext b) => cmp.Equals(a, b);
            }
            var fields = typeof(TContext).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_SrpContextEq_" + typeof(TContext).Name,
                    typeof(bool),
                    new[] { typeof(TContext).MakeByRefType(), typeof(TContext).MakeByRefType() },
                    typeof(SrpCullContext).Module,
                    true);
                var il = dm.GetILGenerator();
                var retFalse = il.DefineLabel();
                for (int i = 0; i < fields.Length; ++i)
                {
                    var ft = fields[i].FieldType;
                    if (ft == typeof(IntPtr) || ft == typeof(UIntPtr) || ft.IsPrimitive)
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, fields[i]);
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldfld, fields[i]);
                        il.Emit(OpCodes.Bne_Un, retFalse);
                    }
                    else
                    {
                        return (ref TContext a, ref TContext b) => EqualityComparer<TContext>.Default.Equals(a, b);
                    }
                }
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(retFalse);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);
                return (EqualsDelegate)dm.CreateDelegate(typeof(EqualsDelegate));
            }
            catch
            {
                return (ref TContext a, ref TContext b) => EqualityComparer<TContext>.Default.Equals(a, b);
            }
        }
    }
}
