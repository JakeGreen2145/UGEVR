using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    public enum CameraTransformRestoration { World, LocalWithWorldFallback, GuardedLocal }

    // Explicit candidate experiment. Sampled context cannot detect ABA changes.
    public sealed class CameraLocalRestoration
    {
        const uint FieldWorldPos = 1u << 0;
        const uint FieldWorldRot = 1u << 1;
        const uint FieldLocalPos = 1u << 2;
        const uint FieldLocalRot = 1u << 3;
        const uint FieldLocalScale = 1u << 4;
        const uint FieldLossyScale = 1u << 5;
        const uint FieldLocalToWorld = 1u << 6;
        const uint FieldWorldToLocal = 1u << 7;
        const uint FieldParentWorldPos = 1u << 8;
        const uint FieldParentWorldRot = 1u << 9;
        const uint FieldParentLocalPos = 1u << 10;
        const uint FieldParentLocalRot = 1u << 11;
        const uint FieldParentLocalScale = 1u << 12;
        const uint FieldParentLossyScale = 1u << 13;
        const uint FieldParentLocalToWorld = 1u << 14;
        const uint FieldParentWorldToLocal = 1u << 15;

        const uint SelfRequiredMask = FieldWorldPos | FieldWorldRot | FieldLocalPos | FieldLocalRot | FieldLocalScale;
        const uint ParentAllMask = FieldParentWorldPos | FieldParentWorldRot | FieldParentLocalPos |
            FieldParentLocalRot | FieldParentLocalScale | FieldParentLossyScale |
            FieldParentLocalToWorld | FieldParentWorldToLocal;

        struct Matrix16
        {
            public float M0, M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12, M13, M14, M15;
            public static Matrix16 From(Matrix4x4 m)
            {
                return new Matrix16
                {
                    M0 = m[0], M1 = m[1], M2 = m[2], M3 = m[3],
                    M4 = m[4], M5 = m[5], M6 = m[6], M7 = m[7],
                    M8 = m[8], M9 = m[9], M10 = m[10], M11 = m[11],
                    M12 = m[12], M13 = m[13], M14 = m[14], M15 = m[15]
                };
            }
        }

        struct Snapshot
        {
            public bool Queried;
            public uint ValidFields;
            public Transform Transform, Parent;
            public bool HasParent;
            public int? CameraId, TransformId, ParentId;
            public Vector3 WorldPosition, LocalPosition, LocalScale, LossyScale;
            public Quaternion WorldRotation, LocalRotation;
            public Matrix16 LocalToWorld, WorldToLocal;
            public Vector3 ParentWorldPosition, ParentLocalPosition, ParentLocalScale, ParentLossyScale;
            public Quaternion ParentWorldRotation, ParentLocalRotation;
            public Matrix16 ParentLocalToWorld, ParentWorldToLocal;
            public string Error;
        }

        Camera camera;
        bool guarded;
        Snapshot saved, before, after;
        Vector3 ownedPosition;
        Quaternion ownedRotation;
        Vector3 ownedLocalPosition;
        Quaternion ownedLocalRotation;
        bool ownedLocalRead;
        bool hasOwnedPose, ownedQueryFailed, ownedPositionRead, ownedRotationRead;
        bool? ownedPositionEqual, ownedRotationEqual;
        public string AppliedSpace { get; private set; }
        public string Refusal { get; private set; }
        public string PostContext { get; private set; }
        public string Failure { get; private set; }
        public bool RestoreReturned { get; private set; }
        public bool Guarded { get { return guarded; } }
        public bool AlreadyRestoredNoWrite { get; private set; }
        public bool LocalRotationNormalized { get; private set; }
        public bool LocalRotationRounded { get; private set; }
        internal Transform CachedTransform { get { return saved.Transform; } }
        internal Transform CachedParent { get { return saved.Parent; } }
        internal int? CachedTransformId { get { return saved.TransformId; } }
        internal int? CachedParentId { get { return saved.ParentId; } }

        public static CameraTransformRestoration Parse(string value)
        {
            if (value == "world") return CameraTransformRestoration.World;
            if (value == "local-with-world-fallback") return CameraTransformRestoration.LocalWithWorldFallback;
            if (value == "guarded-local") return CameraTransformRestoration.GuardedLocal;
            throw new ArgumentException("Rendering.CameraTransformRestoration must be world, local-with-world-fallback or guarded-local.");
        }

        internal CameraLocalRestoration() {}

        public CameraLocalRestoration(Camera camera, Vector3 position, Quaternion rotation)
            : this(camera, position, rotation, false) {}

        public CameraLocalRestoration(Camera camera, Vector3 position, Quaternion rotation, bool guarded)
        {
            Reset(camera, position, rotation, guarded);
        }

        internal void Reset(Camera camera, Vector3 position, Quaternion rotation, bool guarded)
        {
            this.camera = camera;
            this.guarded = guarded;
            before = default(Snapshot);
            after = default(Snapshot);
            ownedPosition = default(Vector3);
            ownedRotation = default(Quaternion);
            ownedLocalPosition = default(Vector3);
            ownedLocalRotation = default(Quaternion);
            ownedLocalRead = false;
            hasOwnedPose = false;
            ownedQueryFailed = false;
            ownedPositionRead = false;
            ownedRotationRead = false;
            ownedPositionEqual = null;
            ownedRotationEqual = null;
            AppliedSpace = "not_attempted";
            Refusal = "not_evaluated";
            PostContext = "not_evaluated";
            Failure = "none";
            RestoreReturned = false;
            AlreadyRestoredNoWrite = false;
            LocalRotationNormalized = false;
            LocalRotationRounded = false;
            saved = Capture();
            saved.WorldPosition = position;
            saved.WorldRotation = rotation;
            saved.ValidFields |= FieldWorldPos | FieldWorldRot;
        }

        internal void ReleaseEngineReferences()
        {
            camera = null;
            saved.Transform = null; saved.Parent = null;
            before.Transform = null; before.Parent = null;
            after.Transform = null; after.Parent = null;
        }

        static float[] V(Vector3 v) { return new[] { v.x, v.y, v.z }; }
        static float[] Q(Quaternion q) { return new[] { q.x, q.y, q.z, q.w }; }

        static bool Finite(float f) { return !Single.IsNaN(f) && !Single.IsInfinity(f); }
        static bool Finite(Vector3 v) { return Finite(v.x) && Finite(v.y) && Finite(v.z); }
        static bool Finite(Quaternion q) { return Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w); }
        static bool Finite(ref Matrix16 m)
        {
            return Finite(m.M0) && Finite(m.M1) && Finite(m.M2) && Finite(m.M3) &&
                Finite(m.M4) && Finite(m.M5) && Finite(m.M6) && Finite(m.M7) &&
                Finite(m.M8) && Finite(m.M9) && Finite(m.M10) && Finite(m.M11) &&
                Finite(m.M12) && Finite(m.M13) && Finite(m.M14) && Finite(m.M15);
        }

        static bool Exact(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
        static bool Exact(Quaternion a, Quaternion b) { return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w; }
        static bool Exact(ref Matrix16 a, ref Matrix16 b)
        {
            return a.M0 == b.M0 && a.M1 == b.M1 && a.M2 == b.M2 && a.M3 == b.M3 &&
                a.M4 == b.M4 && a.M5 == b.M5 && a.M6 == b.M6 && a.M7 == b.M7 &&
                a.M8 == b.M8 && a.M9 == b.M9 && a.M10 == b.M10 && a.M11 == b.M11 &&
                a.M12 == b.M12 && a.M13 == b.M13 && a.M14 == b.M14 && a.M15 == b.M15;
        }

        static bool Exact(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i)
                if (a[i] != b[i]) return false;
            return true;
        }

        static bool CompleteFinite(ref Snapshot s)
        {
            if (!s.Queried || s.Error != null || (s.ValidFields & SelfRequiredMask) != SelfRequiredMask) return false;
            if (!Finite(s.WorldPosition) || !Finite(s.WorldRotation) ||
                !Finite(s.LocalPosition) || !Finite(s.LocalRotation) || !Finite(s.LocalScale))
                return false;
            if (s.HasParent)
            {
                if ((s.ValidFields & ParentAllMask) != ParentAllMask) return false;
                if (!Finite(s.ParentWorldPosition) || !Finite(s.ParentWorldRotation) ||
                    !Finite(s.ParentLocalPosition) || !Finite(s.ParentLocalRotation) ||
                    !Finite(s.ParentLocalScale) || !Finite(s.ParentLossyScale) ||
                    !Finite(ref s.ParentLocalToWorld) || !Finite(ref s.ParentWorldToLocal))
                    return false;
            }
            return true;
        }

        Snapshot Capture()
        {
            var s = new Snapshot { Queried = true };
            try
            {
                if (camera == null) { s.Error = "camera_unavailable"; return s; }
                s.CameraId = camera.GetInstanceID();
                s.Transform = camera.transform;
                if (s.Transform == null) { s.Error = "transform_unavailable"; return s; }
                s.TransformId = s.Transform.GetInstanceID();
                s.Parent = s.Transform.parent;
                s.WorldPosition = s.Transform.position; s.ValidFields |= FieldWorldPos;
                s.WorldRotation = s.Transform.rotation; s.ValidFields |= FieldWorldRot;
                s.LocalPosition = s.Transform.localPosition; s.ValidFields |= FieldLocalPos;
                s.LocalRotation = s.Transform.localRotation; s.ValidFields |= FieldLocalRot;
                s.LocalScale = s.Transform.localScale; s.ValidFields |= FieldLocalScale;
                s.LossyScale = s.Transform.lossyScale; s.ValidFields |= FieldLossyScale;
                s.LocalToWorld = Matrix16.From(s.Transform.localToWorldMatrix); s.ValidFields |= FieldLocalToWorld;
                s.WorldToLocal = Matrix16.From(s.Transform.worldToLocalMatrix); s.ValidFields |= FieldWorldToLocal;
                s.HasParent = s.Parent != null;
                if (!s.HasParent)
                {
                    if (!guarded || !System.Object.ReferenceEquals(s.Parent, null)) { s.Error = "parent_unavailable"; return s; }
                }
                else
                {
                    s.ParentId = s.Parent.GetInstanceID();
                    s.ParentWorldPosition = s.Parent.position; s.ValidFields |= FieldParentWorldPos;
                    s.ParentWorldRotation = s.Parent.rotation; s.ValidFields |= FieldParentWorldRot;
                    s.ParentLocalPosition = s.Parent.localPosition; s.ValidFields |= FieldParentLocalPos;
                    s.ParentLocalRotation = s.Parent.localRotation; s.ValidFields |= FieldParentLocalRot;
                    s.ParentLocalScale = s.Parent.localScale; s.ValidFields |= FieldParentLocalScale;
                    s.ParentLossyScale = s.Parent.lossyScale; s.ValidFields |= FieldParentLossyScale;
                    s.ParentLocalToWorld = Matrix16.From(s.Parent.localToWorldMatrix); s.ValidFields |= FieldParentLocalToWorld;
                    s.ParentWorldToLocal = Matrix16.From(s.Parent.worldToLocalMatrix); s.ValidFields |= FieldParentWorldToLocal;
                }
                if (camera == null || s.Transform == null || (s.HasParent && s.Parent == null) ||
                    !System.Object.ReferenceEquals(camera.transform, s.Transform) ||
                    !System.Object.ReferenceEquals(s.Transform.parent, s.Parent))
                    s.Error = "context_changed_during_query";
                if (guarded && ((s.ValidFields & (FieldLossyScale | FieldLocalToWorld | FieldWorldToLocal)) != (FieldLossyScale | FieldLocalToWorld | FieldWorldToLocal) ||
                    !Finite(s.LossyScale) || !Finite(ref s.LocalToWorld) || !Finite(ref s.WorldToLocal)))
                    s.Error = "context_nonfinite_or_incomplete";
            }
            catch { s.Error = "native_query_failed"; }
            return s;
        }

        public void RecordOwnedEyePose()
        {
            // Retain effective raw engine structs before Render; no domain normalization.
            hasOwnedPose = false;
            ownedPositionRead = false;
            ownedRotationRead = false;
            ownedLocalRead = false;
            try
            {
                if (camera == null || saved.Transform == null || !System.Object.ReferenceEquals(camera.transform, saved.Transform))
                {
                    ownedQueryFailed = true;
                    return;
                }
                ownedPosition = saved.Transform.position; ownedPositionRead = true;
                ownedRotation = saved.Transform.rotation; ownedRotationRead = true;
                if (guarded)
                {
                    ownedLocalPosition = saved.Transform.localPosition;
                    ownedLocalRotation = saved.Transform.localRotation;
                    ownedLocalRead = true;
                }
                hasOwnedPose = Finite(ownedPosition) && Finite(ownedRotation) &&
                    (!guarded || (Finite(ownedLocalPosition) && Finite(ownedLocalRotation)));
                ownedQueryFailed = !hasOwnedPose;
            }
            catch { ownedQueryFailed = true; }
        }

        static string ContextDifference(ref Snapshot a, ref Snapshot b)
        {
            if (b.Error != null) return b.Error;
            if (!System.Object.ReferenceEquals(a.Transform, b.Transform)) return "transform_changed";
            if (!System.Object.ReferenceEquals(a.Parent, b.Parent)) return "parent_changed";
            if (a.HasParent != b.HasParent || a.CameraId != b.CameraId || a.TransformId != b.TransformId || a.ParentId != b.ParentId)
                return "context_identity_changed";
            if (!CompleteFinite(ref b)) return "context_nonfinite_or_incomplete";
            if (!Exact(a.LocalScale, b.LocalScale)) return "camera_local_scale_changed";
            if (a.HasParent)
            {
                if (!Exact(a.ParentWorldPosition, b.ParentWorldPosition)) return "parent_world_position_changed";
                if (!Exact(a.ParentWorldRotation, b.ParentWorldRotation)) return "parent_world_rotation_changed";
                if (!Exact(a.ParentLocalPosition, b.ParentLocalPosition)) return "parent_local_position_changed";
                if (!Exact(a.ParentLocalRotation, b.ParentLocalRotation)) return "parent_local_rotation_changed";
                if (!Exact(a.ParentLocalScale, b.ParentLocalScale)) return "parent_local_scale_changed";
                if (!Exact(a.ParentLossyScale, b.ParentLossyScale)) return "parent_lossy_scale_changed";
                if (!Exact(ref a.ParentLocalToWorld, ref b.ParentLocalToWorld)) return "parent_local_to_world_changed";
                if (!Exact(ref a.ParentWorldToLocal, ref b.ParentWorldToLocal)) return "parent_world_to_local_changed";
            }
            return null;
        }

        static bool ExactSavedState(ref Snapshot saved, ref Snapshot current)
        {
            if (!CompleteFinite(ref saved) || !CompleteFinite(ref current) || ContextDifference(ref saved, ref current) != null)
                return false;
            const uint matrixMask = FieldLossyScale | FieldLocalToWorld | FieldWorldToLocal;
            if ((saved.ValidFields & matrixMask) != matrixMask || (current.ValidFields & matrixMask) != matrixMask)
                return false;
            return Finite(saved.LossyScale) && Finite(current.LossyScale) &&
                Finite(ref saved.LocalToWorld) && Finite(ref current.LocalToWorld) &&
                Finite(ref saved.WorldToLocal) && Finite(ref current.WorldToLocal) &&
                Exact(saved.WorldPosition, current.WorldPosition) &&
                Exact(saved.WorldRotation, current.WorldRotation) &&
                Exact(saved.LocalPosition, current.LocalPosition) &&
                Exact(saved.LocalRotation, current.LocalRotation) &&
                Exact(saved.LocalScale, current.LocalScale) &&
                Exact(saved.LossyScale, current.LossyScale) &&
                Exact(ref saved.LocalToWorld, ref current.LocalToWorld) &&
                Exact(ref saved.WorldToLocal, ref current.WorldToLocal);
        }

        public bool ChooseLocal()
        {
            AlreadyRestoredNoWrite = false;
            before = Capture();
            string reason = saved.Error;
            if (reason == null && !CompleteFinite(ref saved)) reason = "saved_context_nonfinite_or_incomplete";
            if (reason == null) reason = ContextDifference(ref saved, ref before);
            if (reason == null && !hasOwnedPose) reason = ownedQueryFailed ? "owned_eye_query_failed" : "owned_eye_missing";
            bool exactSaved = reason == null && guarded && ExactSavedState(ref saved, ref before);
            if (reason == null)
            {
                ownedPositionEqual = guarded ? Exact(before.WorldPosition, ownedPosition) : before.WorldPosition == ownedPosition;
                if (ownedPositionEqual == false) reason = "owned_eye_position_changed";
                else
                {
                    ownedRotationEqual = guarded ? Exact(before.WorldRotation, ownedRotation) : before.WorldRotation == ownedRotation;
                    if (ownedRotationEqual == false) reason = "owned_eye_rotation_changed";
                }
                if (reason == null && guarded &&
                    (!Exact(before.LocalPosition, ownedLocalPosition) || !Exact(before.LocalRotation, ownedLocalRotation)))
                    reason = "owned_eye_local_pose_changed";
            }
            // Exact final-state ownership needs no writer attribution or transform write.
            // Preserve the original owned-eye comparison operands and short circuit above.
            if (exactSaved)
            {
                AlreadyRestoredNoWrite = true;
                Refusal = "none";
                AppliedSpace = "already_restored_no_write";
                return true;
            }
            Refusal = reason ?? "none";
            AppliedSpace = reason == null ? "local" : guarded ? "foreign_pose_preserved" : "world_fallback";
            return reason == null;
        }

        public string AdmissionRefusal { get { return saved.Error ?? (!CompleteFinite(ref saved) ? "saved_context_nonfinite_or_incomplete" : null); } }

        public void RestoreLocal()
        {
            // A query or setter exception retains the existing partial-cleanup behavior.
            saved.Transform.localPosition = saved.LocalPosition;
            saved.Transform.localRotation = saved.LocalRotation;
        }

        public void ObserveAfterRestoration()
        {
            after = Capture();
            string difference = ContextDifference(ref saved, ref after);
            PostContext = difference ?? "unchanged";
            // Never make a second corrective write, including on mid-restore context change.
        }

        public void Completed() { RestoreReturned = true; }

        // A Unity localRotation setter can normalize its input. Only recognize
        // this after our own write, never when deciding whether we own a pose.
        static bool IsNormalizedReadback(float[] original, float[] actual)
        {
            // Older Mono JITs can keep float locals at higher precision. Array
            // stores force each operation to round to binary32 before reuse.
            var rounded = new float[4];
            for (int i = 0; i < 4; i++) rounded[i] = original[i] * original[i];
            for (int i = 1; i < 4; i++) rounded[0] += rounded[i];
            if (Math.Abs(rounded[0] - 1) > 0.000002) return false;
            rounded[0] = (float)Math.Sqrt(rounded[0]);
            for (int i = 0; i < 4; i++)
            {
                rounded[1] = original[i] / rounded[0];
                if (rounded[1] != actual[i]) return false;
            }
            return true;
        }

        // The local setter can round individual components, and composing
        // with a rotated parent can propagate that rounding to world space.
        // Post-write evidence only. Never use it to establish ownership.
        static bool RoundedLocalReadback(ref Snapshot original, ref Snapshot actual)
        {
            if (!original.HasParent || !Exact(original.WorldPosition, actual.WorldPosition)) return false;
            var origLocal = Q(original.LocalRotation);
            var actLocal = Q(actual.LocalRotation);
            bool adjacent = RoundedUnitRotation(origLocal, actLocal, 1);
            bool sameWorld = Exact(original.WorldRotation, actual.WorldRotation);
            if (sameWorld && adjacent) return true;
            var parent = Q(original.ParentWorldRotation);
            if (parent[0] == 0 && parent[1] == 0 && parent[2] == 0) return false;
            var origWorld = Q(original.WorldRotation);
            var actWorld = Q(actual.WorldRotation);
            if (adjacent && RoundedUnitRotation(origWorld, actWorld, 1)) return true;
            if (!RoundedUnitRotation(origLocal, actLocal, 2) ||
                !RoundedUnitRotation(origWorld, actWorld, 2)) return false;
            var savedProduct = ComposeRotation(parent, origLocal);
            var actualProduct = ComposeRotation(Q(actual.ParentWorldRotation), actLocal);
            // Native multiply order may differ by one step. For an unchanged
            // world rotation require an unchanged managed product as well.
            if (sameWorld) return Exact(savedProduct, actualProduct) &&
                RoundedUnitRotation(origWorld, savedProduct, 1);
            return Exact(savedProduct, origWorld) && Exact(actualProduct, actWorld);
        }

        static float[] ComposeRotation(float[] a, float[] b)
        {
            // Force binary32 products and sums on Unity's older Mono JIT.
            // A single expression can retain excess precision until the end.
            var terms = new float[] {
                a[3]*b[0], a[0]*b[3], a[1]*b[2],-a[2]*b[1],
                a[3]*b[1],-a[0]*b[2], a[1]*b[3], a[2]*b[0],
                a[3]*b[2], a[0]*b[1],-a[1]*b[0], a[2]*b[3],
                a[3]*b[3],-a[0]*b[0],-a[1]*b[1],-a[2]*b[2]};
            var product = new float[4];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++) product[i] += terms[i * 4 + j];
            return product;
        }

        static bool RoundedUnitRotation(float[] original, float[] actual, int steps)
        {
            double norm = 0;
            for (int i = 0; i < 4; i++)
            {
                float a = original[i], b = actual[i];
                norm += (double)a * a;
                if (a == b) continue;
                if (a == 0 || b == 0 || Math.Sign(a) != Math.Sign(b)) return false;
                int left = BitConverter.ToInt32(BitConverter.GetBytes(a), 0);
                int right = BitConverter.ToInt32(BitConverter.GetBytes(b), 0);
                if (Math.Abs((long)left - right) > steps) return false;
            }
            return Math.Abs(norm - 1) <= 0.000002;
        }

        public string GuardedResultRefusal()
        {
            if (PostContext != "unchanged") return "post_context_" + PostContext;
            if (AlreadyRestoredNoWrite) return ExactSavedState(ref saved, ref after) ? null : "already_restored_state_changed";
            if (!Exact(saved.LocalPosition, after.LocalPosition)) return "saved_local_pose_not_retained";
            if (!Exact(saved.LocalRotation, after.LocalRotation))
            {
                if (IsNormalizedReadback(Q(saved.LocalRotation), Q(after.LocalRotation))) LocalRotationNormalized = true;
                else if (RoundedLocalReadback(ref saved, ref after)) LocalRotationRounded = true;
                else return "saved_local_pose_not_retained";
            }
            if (!(after.WorldPosition == saved.WorldPosition)) return "saved_world_position_not_restored";
            return after.WorldRotation == saved.WorldRotation ? null : "saved_world_rotation_not_restored";
        }

        public void Failed() { Failure = "restoration_setter_or_query_exception"; RestoreReturned = false; }
        public void GuardedFailed(string reason) { Failure = reason ?? "restoration_setter_or_query_exception"; RestoreReturned = false; }
        static string Bool(bool? b) { return b.HasValue ? b.Value.ToString().ToLowerInvariant() : "null"; }

        static void Array(StringBuilder b, string key, float[] values, int indent)
        {
            string pad = new string(' ', indent);
            b.Append(pad + key + ": ");
            if (values == null) { b.Append("null\n"); return; }
            b.Append("[");
            for (int i = 0; i < values.Length; ++i)
            {
                if (i != 0) b.Append(", ");
                float f = values[i];
                bool finite = !Single.IsNaN(f) && !Single.IsInfinity(f);
                string s = ((double)f).ToString("R", CultureInfo.InvariantCulture);
                b.Append(finite ? s : "'" + s + "'");
            }
            b.Append("]\n");
        }

        static double[] Doubles(Vector3 v, bool valid) { return valid ? new double[] { v.x, v.y, v.z } : null; }
        static double[] Doubles(Quaternion q, bool valid) { return valid ? new double[] { q.x, q.y, q.z, q.w } : null; }
        static double[] Doubles(ref Matrix16 m, bool valid)
        {
            if (!valid) return null;
            return new double[] {
                m.M0, m.M1, m.M2, m.M3, m.M4, m.M5, m.M6, m.M7,
                m.M8, m.M9, m.M10, m.M11, m.M12, m.M13, m.M14, m.M15
            };
        }

        internal CameraRestorationPoseRecord.PoseStage DiagnosticStage(string name)
        {
            Snapshot s = name == "camera_state_saved" ? saved : name == "before_camera_state_dispose" ? before : after;
            var result = new CameraRestorationPoseRecord.PoseStage { Name = name };
            if (!s.Queried) { result.Error = "not_queried"; return result; }
            uint f = s.ValidFields;
            result.Error = s.Error;
            result.CameraId = s.CameraId;
            result.TransformId = s.TransformId;
            result.ParentId = s.ParentId;
            result.HasParent = s.HasParent;
            result.WorldPosition = Doubles(s.WorldPosition, (f & FieldWorldPos) != 0);
            result.WorldRotation = Doubles(s.WorldRotation, (f & FieldWorldRot) != 0);
            result.LocalPosition = Doubles(s.LocalPosition, (f & FieldLocalPos) != 0);
            result.LocalRotation = Doubles(s.LocalRotation, (f & FieldLocalRot) != 0);
            result.LocalScale = Doubles(s.LocalScale, (f & FieldLocalScale) != 0);
            result.LossyScale = Doubles(s.LossyScale, (f & FieldLossyScale) != 0);
            result.LocalToWorld = Doubles(ref s.LocalToWorld, (f & FieldLocalToWorld) != 0);
            result.WorldToLocal = Doubles(ref s.WorldToLocal, (f & FieldWorldToLocal) != 0);
            result.ParentWorldPosition = Doubles(s.ParentWorldPosition, (f & FieldParentWorldPos) != 0);
            result.ParentWorldRotation = Doubles(s.ParentWorldRotation, (f & FieldParentWorldRot) != 0);
            result.ParentLocalPosition = Doubles(s.ParentLocalPosition, (f & FieldParentLocalPos) != 0);
            result.ParentLocalRotation = Doubles(s.ParentLocalRotation, (f & FieldParentLocalRot) != 0);
            result.ParentLocalScale = Doubles(s.ParentLocalScale, (f & FieldParentLocalScale) != 0);
            result.ParentLossyScale = Doubles(s.ParentLossyScale, (f & FieldParentLossyScale) != 0);
            result.ParentLocalToWorld = Doubles(ref s.ParentLocalToWorld, (f & FieldParentLocalToWorld) != 0);
            result.ParentWorldToLocal = Doubles(ref s.ParentWorldToLocal, (f & FieldParentWorldToLocal) != 0);
            return result;
        }

        public string ToPrivateYaml()
        {
            var b = new StringBuilder((guarded ? "guarded_local_restoration:" : "local_restoration_experiment:") +
                "\n  applied_space: " + AppliedSpace +
                "\n  refusal_or_fallback_reason: " + Refusal +
                "\n  post_context: " + PostContext +
                "\n  restoration_returned: " + RestoreReturned.ToString().ToLowerInvariant() +
                "\n  failure_category: " + Failure +
                "\n  aba_changes_excluded: false\n  owned_pose_available: " + hasOwnedPose.ToString().ToLowerInvariant() +
                "\n  owned_position_equal: " + Bool(ownedPositionEqual) +
                "\n  owned_rotation_equal: " + Bool(ownedRotationEqual) + "\n");
            Array(b, "owned_world_position", ownedPositionRead ? V(ownedPosition) : null, 2);
            Array(b, "owned_world_rotation_xyzw", ownedRotationRead ? Q(ownedRotation) : null, 2);
            if (guarded)
            {
                Array(b, "owned_local_position", ownedLocalRead ? V(ownedLocalPosition) : null, 2);
                Array(b, "owned_local_rotation_xyzw", ownedLocalRead ? Q(ownedLocalRotation) : null, 2);
            }
            if (guarded) b.Append("  local_rotation_normalized: ").Append(LocalRotationNormalized ? "true" : "false").Append('\n');
            if (guarded) b.Append("  local_rotation_rounded: ").Append(LocalRotationRounded ? "true" : "false").Append('\n');
            return b.ToString();
        }
    }
}
