using UnityEngine;

namespace Ugevr
{
    internal static class EyePositionRefinement
    {
        // Unity 2017 Mono can retain extra precision across a float cast.
        // Round via storage and reuse it across eyes on the same thread.
        [System.ThreadStatic] static float[] rounded;

        // With a translation-only tail, the intermediate point entering that
        // tail is already binary32. Near cancellation the final subtraction is
        // exact (Sterbenz), so rounding the inverse once finds the nearest point.
        static bool GridDelta(float observed, double target, float shift, out float delta)
        {
            delta = 0;
            if (rounded == null) rounded = new float[1];
            rounded[0] = (float)target;
            if (observed == rounded[0]) return true;
            double magnitude = System.Math.Abs((double)shift);
            double distance = System.Math.Abs(target);
            if (!(magnitude >= 1 && magnitude <= 1e8 && distance <= magnitude * .25 &&
                  (distance == 0 || distance >= magnitude / 16777216))) return false;
            // Rounding target to a Vector3 first can turn a real improvement
            // into a tie at the midpoint of two reachable world positions.
            rounded[0] = (float)(target - shift);
            delta = (float)(((double)rounded[0] + shift) - observed);
            return true;
        }

        static bool TranslationStep(Transform parent, Vector3 observed, Position target, out Vector3 step)
        {
            step = new Vector3();
            var node = parent.parent;
            if (node == null) return false;
            Vector3 shift = node.localPosition;
            if (!GridDelta(observed.x, target.X, shift.x, out step.x) ||
                !GridDelta(observed.y, target.Y, shift.y, out step.y) ||
                !GridDelta(observed.z, target.Z, shift.z, out step.z)) return false;
            for (int depth = 0; node != null; ++depth, node = node.parent)
            {
                if (depth >= 8) return false;
                var q = node.localRotation;
                var s = node.localScale;
                if (q.x != 0 || q.y != 0 || q.z != 0 || (q.w != 1 && q.w != -1) ||
                    s.x != 1 || s.y != 1 || s.z != 1) return false;
                if (depth == 0) continue;
                var p = node.localPosition;
                if ((observed.x != (float)target.X && p.x != 0) || (observed.y != (float)target.Y && p.y != 0) ||
                    (observed.z != (float)target.Z && p.z != 0)) return false;
            }
            return true;
        }

        internal static void Apply(Transform eye, Vector3 target, float units)
        {
            bool unused;
            Apply(eye, target, units, out unused);
        }

        internal static void Apply(Transform eye, Vector3 target, float units, out bool atLimit)
        {
            Apply(eye, new Position(target.x, target.y, target.z), units, out atLimit);
        }

        static double DistanceSquared(Position target, Vector3 observed)
        {
            double x = target.X - observed.x, y = target.Y - observed.y, z = target.Z - observed.z;
            return x*x + y*y + z*z;
        }

        // A parent can quantize the smaller components in the wrong direction
        // at every step that improves the dominant component. Isolate that
        // world axis before converting back to local space, so non-uniform
        // parent scaling cannot amplify a truncated local-space vector.
        static Vector3 DominantAxis(Vector3 error)
        {
            float x = System.Math.Abs(error.x), y = System.Math.Abs(error.y), z = System.Math.Abs(error.z);
            if (x >= y && x >= z) return new Vector3(error.x, 0, 0);
            if (y >= z) return new Vector3(0, error.y, 0);
            return new Vector3(0, 0, error.z);
        }

        internal static void Apply(Transform eye, Position target, float units, out bool atLimit)
        {
            Vector3? unused;
            Apply(eye, target, units, out atLimit, out unused);
        }

        internal static void Apply(Transform eye, Position target, float units, out bool atLimit,
                                   out Vector3? beforeAxis)
        {
            Vector3? unused;
            Apply(eye, target, units, out atLimit, out beforeAxis, out unused);
        }

        internal static void Apply(Transform eye, Position target, float units, out bool atLimit,
                                   out Vector3? beforeAxis, out Vector3? beforeFinish)
        {
            beforeFinish = null;
            beforeAxis = null;
            atLimit = false;
            Transform parent = eye.parent;
            if (parent == null) return;
            float maxError = .002f * units;
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                Vector3 observed = eye.position;
                double before = DistanceSquared(target, observed);
                if (!(before > 1e-12f * units * units && before <= maxError * maxError)) return;
                Vector3 error;
                if (before > 1e-10f * units * units && TranslationStep(parent, observed, target, out error))
                {
                    if (error.sqrMagnitude == 0)
                    {
                        atLimit = true;
                        return;
                    }
                    if (error.sqrMagnitude > maxError * maxError) return;
                }
                else
                {
                    error = new Vector3((float)(target.X - observed.x), (float)(target.Y - observed.y),
                                        (float)(target.Z - observed.z));
                }
                Vector3 local = eye.localPosition;
                Vector3 step = parent.InverseTransformVector(error);
                if (!(step.sqrMagnitude > 0 && step.sqrMagnitude <= 1f)) return;
                if (TryStep(eye, target, local, step, before)) continue;

                if (before <= 1e-10f * units * units) return;
                if (ProbeSides(eye, target, local, step, before, maxError)) break;

                // Isolate axes only for a multi-axis plateau.
                Vector3 axis = DominantAxis(error);
                if (axis.sqrMagnitude >= error.sqrMagnitude) return;
                step = parent.InverseTransformVector(axis);
                if (!(step.sqrMagnitude > 0 && step.sqrMagnitude <= 1f)) return;
                beforeAxis = observed;
                if (TryStep(eye, target, local, step, before) ||
                    ProbeSides(eye, target, local, step, before, maxError)) break;
                // Coupled rotation can push another coordinate over a rounding
                // boundary at both 1x and 1.5x. Probe their midpoint once.
                if (before > 4e-10 * units * units && before <= maxError * maxError / 1.5625f &&
                    step.sqrMagnitude <= 1f / 1.5625f)
                {
                    if (TryStep(eye, target, local, step * 1.25f, before)) break;
                    // A rotated parent can round the dominant coordinate closer
                    // when only the other coordinates move. Cross their rounding
                    // boundary, retaining the same world and local bounds.
                    Vector3 remaining = (error - axis) * 2f;
                    if (remaining.sqrMagnitude > maxError * maxError) return;
                    step = parent.InverseTransformVector(remaining);
                    if (!(step.sqrMagnitude > 0 && step.sqrMagnitude <= 1f)) return;
                    if (TryStep(eye, target, local, step, before)) break;
                    // Doubling can skip a closer rounding cell. Retry at the
                    // original scale only above the same noise floor as ProbeSides.
                    if (remaining.sqrMagnitude * .25f > 1e-10f * units * units &&
                        TryStep(eye, target, local, step * .5f, before)) break;
                }
                return;
            }

            // A successful axis probe can improve a secondary coordinate
            // without moving the dominant one. Reuse the single damped
            // correction for large residuals from that path as well.
            FinishStep(eye, parent, target, units, maxError, beforeAxis.HasValue, out beforeFinish);
        }

        static void FinishStep(Transform eye, Transform parent, Position target, float units, float maxError,
                               bool afterAxis, out Vector3? beforeFinish)
        {
            beforeFinish = null;
            Vector3 observed = eye.position;
            double before = DistanceSquared(target, observed);
            if (!(before > 2.25e-10 * units * units && before <= maxError * maxError)) return;
            Vector3 error = new Vector3((float)(target.X - observed.x), (float)(target.Y - observed.y),
                                        (float)(target.Z - observed.z));
            if (afterAxis && DominantAxis(error).sqrMagnitude <= 4e-10 * units * units) return;
            Vector3 step = parent.InverseTransformVector(error) * .5f;
            if (!(step.sqrMagnitude > 0 && step.sqrMagnitude <= 1f)) return;
            beforeFinish = observed;
            TryStep(eye, target, eye.localPosition, step, before);
        }

        static bool ProbeSides(Transform eye, Position target, Vector3 local, Vector3 step,
                               double before, float maxError)
        {
            if (TryStep(eye, target, local, step * .5f, before)) return true;
            return before <= maxError * maxError / 2.25f && step.sqrMagnitude <= 1f / 2.25f &&
                   TryStep(eye, target, local, step * 1.5f, before);
        }

        static bool TryStep(Transform eye, Position target, Vector3 local, Vector3 step, double before)
        {
            eye.localPosition = local + step;
            if (DistanceSquared(target, eye.position) < before) return true;
            eye.localPosition = local;
            return false;
        }
    }
}
