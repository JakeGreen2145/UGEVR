using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr
{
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
        readonly bool allowUnion = AllowsUnion(RuntimeSettings.Read(OcclusionEnvironment));
        bool watchingScenes, sceneChecked, preserveOcclusion;
        bool armed, attempted, verified;
        Matrix4x4 unionMatrix;
        int unionMask;
        Camera currentCamera;
        internal Action OnRecorded;

        internal static bool AllowsUnion(string value) => string.IsNullOrEmpty(value) || value == "1";

        // Areas and portals are only cost hints. A scene baked with the default
        // volume can have neither. Never reuse an occluded result in either case.
        internal bool CanRemoveOcclusion(Func<bool> sceneHint = null)
        {
            if (!HasParameterGuard || !allowUnion)
            {
                OcclusionReason = HasParameterGuard ? "occlusion_policy_disabled" : "occlusion_parameters_unavailable";
                return false;
            }
            if (!sceneChecked)
            {
                sceneChecked = true;
                preserveOcclusion = true;
                try
                {
                    if (!watchingScenes)
                    {
                        watchingScenes = true;
                        SceneManager.sceneLoaded += SceneLoaded;
                        SceneManager.sceneUnloaded += SceneUnloaded;
                        SceneManager.activeSceneChanged += SceneChanged;
                    }
                    preserveOcclusion = sceneHint != null ? sceneHint() :
                        HasHint("UnityEngine.OcclusionArea") || HasHint("UnityEngine.OcclusionPortal");
                }
                catch { }
            }
            if (preserveOcclusion) OcclusionReason = "occlusion_scene_hint_refused";
            return !preserveOcclusion;
        }

        static bool HasHint(string name)
        {
            Type type = typeof(Camera).Assembly.GetType(name, false);
            return type != null && UnityEngine.Object.FindObjectsOfType(type).Length != 0;
        }

        void SceneChanged(Scene previous, Scene next) => SceneUnloaded(previous);
        void SceneLoaded(Scene scene, LoadSceneMode mode) => SceneUnloaded(scene);
        void SceneUnloaded(Scene scene)
        {
            sceneChecked = false;
            OcclusionReason = "occlusion_scene_changed";
            DisarmUnion();
        }

        internal void ArmUnion(Camera camera, bool occlusion)
        {
            unionMatrix = camera.cullingMatrix;
            unionMask = camera.cullingMask;
            AllowOcclusionRemoval = occlusion;
            armed = HasParameterGuard;
            attempted = verified = false;
            OcclusionReason = armed ? "occlusion_pending" : "occlusion_parameters_unavailable";
        }

        internal void DisarmUnion()
        {
            ResetCapture();
            armed = attempted = verified = AllowOcclusionRemoval = false;
        }

        internal bool TryBeginUnionCull(Camera camera)
        {
            var left = ResolveCamera(camera);
            if (!armed || !IsOuterScope || left == null || !ReferenceEquals(left, authorizedLeftCamera))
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
            UnityValue.ExactFiniteMatrixEqual(left.cullingMatrix, unionMatrix);

        protected bool CanPublish(Camera left)
        {
            if (!HasParameterGuard && ReferenceEquals(authorizedLeftCamera, null)) return true;
            if (armed && !attempted) OcclusionReason = "occlusion_native_cull_unobserved";
            return armed && verified && MatchesLeft(left);
        }

        internal bool MatchesUnion(Matrix4x4 matrix, uint mask) =>
            mask == unchecked((uint)unionMask) && UnityValue.ExactFiniteMatrixEqual(matrix, unionMatrix);

        internal void NoteCullOptions(bool safe, bool requested)
        {
            if (!armed || !attempted) return;
            verified = safe;
            OcclusionReason = !safe ? "occlusion_parameters_refused" :
                requested ? "occlusion_union_cleared" :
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
            if (watchingScenes)
            {
                watchingScenes = false;
                try { SceneManager.sceneLoaded -= SceneLoaded; } catch { }
                try { SceneManager.sceneUnloaded -= SceneUnloaded; } catch { }
                try { SceneManager.activeSceneChanged -= SceneChanged; } catch { }
            }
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
        protected bool IsOuterScope => depth == 1 && cameraDepth <= 1;
        protected bool IsAuthorizedLeft(Camera camera) =>
            ReferenceEquals(authorizedLeftCamera, null) || ReferenceEquals(camera, authorizedLeftCamera);
        protected bool IsAuthorizedRight(Camera camera) =>
            ReferenceEquals(authorizedRightCamera, null) || ReferenceEquals(camera, authorizedRightCamera);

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

        public bool TryReuse(out T value, Camera camera = null)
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
                 (HasParameterGuard && authorizedLeftCamera == null)))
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
