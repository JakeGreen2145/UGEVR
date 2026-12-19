using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // The owner decodes the explicit saved mount and the controller's selector
    // load output into string mappings. Only built-in Transform reads are used.
    public sealed class CameraMount
    {
        readonly Thread thread;
        readonly AuthoringBrowser browser;
        readonly string game, build;
        readonly long selectorRevision, mountRevision;
        readonly AuthoringSelector selector;
        readonly RigidPose calibration;
        readonly Func<IDictionary<string, string>> loadSelector, loadMount;
        AuthoringHandle attached;
        long lastFrame = -1;
        bool retired, composing;

        public CameraMount(Thread mainThread, string gameId, string buildSha256,
            IDictionary<string, string> reviewedSelector, long expectedSelectorRevision,
            IDictionary<string, string> reviewedMount, long expectedMountRevision,
            Func<IDictionary<string, string>> loadCurrentSelector, Func<IDictionary<string, string>> loadCurrentMount)
        {
            if (mainThread == null || mainThread != Thread.CurrentThread ||
                string.IsNullOrEmpty(gameId) || gameId.Length > 64 || !BuildHash(buildSha256) ||
                expectedSelectorRevision <= 0 || expectedMountRevision <= 0 ||
                loadCurrentSelector == null || loadCurrentMount == null)
                throw new ArgumentException("Incomplete camera mount approval.");

            thread = mainThread;
            browser = new AuthoringBrowser(thread, true);
            game = gameId;
            build = buildSha256;
            selectorRevision = expectedSelectorRevision;
            mountRevision = expectedMountRevision;
            selector = ReadSelector(reviewedSelector);
            calibration = ReadMount(reviewedMount);
            loadSelector = loadCurrentSelector;
            loadMount = loadCurrentMount;
        }

        public AuthoringStatus ResolveTarget(GameObject[] approvedRoots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (retired || composing) return AuthoringStatus.Disabled;
            return browser.Resolve(approvedRoots, selector, out candidate);
        }

        // The caller separately approves the exact handle. Replacement is never automatic.
        public bool TryAttach(GameObject[] approvedRoots, AuthoringHandle approvedTarget)
        {
            if (Thread.CurrentThread != thread || retired || composing ||
                approvedTarget == null || !selector.Matches(approvedTarget.Selector)) return false;
            composing = true;
            try
            {
                if (!Current() || browser.Validate(approvedRoots, approvedTarget) != AuthoringStatus.Unique)
                    return false;
                attached = approvedTarget;
                return true;
            }
            finally { composing = false; }
        }

        public void Detach()
        {
            if (Thread.CurrentThread != thread)
                throw new InvalidOperationException("Detach the camera mount on its Unity thread.");
            attached = null;
        }

        // One frame, one anchor and tracking sample, two eyes. False publishes no poses.
        // The owner serializes profile writes and tracking-origin edits with composition.
        public bool TryComposeStereo(GameObject[] approvedRoots, long frame, long trackingFrame, bool trusted,
            RigidPose head, RigidPose leftEyeToHead, RigidPose rightEyeToHead, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt, out RigidPose left, out RigidPose right)
        {
            left = right = default(RigidPose);
            if (Thread.CurrentThread != thread || retired || composing || attached == null ||
                !trusted || frame <= lastFrame || trackingFrame != frame || origin == null ||
                origin.Offset == null) return false;

            composing = true;
            try
            {
                var handle = attached;
                if (!Current()) return false;
                if (!ReferenceEquals(attached, handle)) return false; // A resolver may detach.
                if (browser.Validate(approvedRoots, handle) != AuthoringStatus.Unique)
                {
                    Detach();
                    return false;
                }
                lastFrame = frame;
                try
                {
                    var obj = handle.Target as GameObject;
                    var target = obj != null ? obj.transform : handle.Target as Transform;
                    if (target == null) { Detach(); return false; }
                    var p = target.position;
                    var q = target.rotation;
                    var world = new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
                    var anchor = new RigidPose(world.Position + world.Rotation.Rotate(calibration.Position),
                        world.Rotation * calibration.Rotation);
                    if (!Fits(anchor.Position)) return false;

                    var l = TrackingMath.ComposeEye(anchor, head, leftEyeToHead, origin, unitsPerMeter, retainGameTilt);
                    var r = TrackingMath.ComposeEye(anchor, head, rightEyeToHead, origin, unitsPerMeter, retainGameTilt);
                    if (!Fits(l.Position) || !Fits(r.Position)) return false;
                    left = l;
                    right = r;
                    return true;
                }
                catch (ArgumentException) { return false; }
                catch (MissingReferenceException) { Detach(); return false; }
            }
            finally { composing = false; }
        }

        bool Current()
        {
            try
            {
                if (selector.Matches(ReadSelector(loadSelector())))
                {
                    var current = ReadMount(loadMount());
                    if (calibration.Position.Equals(current.Position) &&
                        calibration.Rotation.Equals(current.Rotation)) return true;
                }
            }
            catch (FormatException) { }
            catch (ArgumentException) { }
            catch
            {
                retired = true;
                Detach();
                throw;
            }
            retired = true;
            Detach();
            return false;
        }

        AuthoringSelector ReadSelector(IDictionary<string, string> values)
        {
            RequireIdentity(values);
            if (Get(values, "revision") != Number(selectorRevision))
                throw new FormatException("Stale mount selector revision.");
            return ReadTarget(values, 7);
        }

        RigidPose ReadMount(IDictionary<string, string> values)
        {
            RequireIdentity(values);
            if (Get(values, "kind") != "camera_mount" ||
                Get(values, "selector_revision") != Number(selectorRevision) ||
                Get(values, "revision") != Number(mountRevision) ||
                !selector.Matches(ReadTarget(values, 11)))
                throw new FormatException("Saved camera mount does not match the reviewed selection.");
            var p = Vector(Get(values, "offset_world"), 3);
            var q = Vector(Get(values, "rotation_xyzw"), 4);
            if (Math.Abs(q[0]*q[0] + q[1]*q[1] + q[2]*q[2] + q[3]*q[3] - 1) > .000001)
                throw new FormatException("Mount calibration rotation must have unit length.");
            return new RigidPose(new Position(p[0], p[1], p[2]), new Orientation(q[0], q[1], q[2], q[3]));
        }

        void RequireIdentity(IDictionary<string, string> values)
        {
            if (Get(values, "schema_version") != "1" || Get(values, "game_id") != game ||
                Get(values, "build_sha256") != build)
                throw new FormatException("Camera mount game or build identity differs.");
        }

        static AuthoringSelector ReadTarget(IDictionary<string, string> values, int fixedFields)
        {
            string countText = Get(values, "path_count");
            int count;
            string component = Get(values, "component_type");
            if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > AuthoringSelector.MaxDepth || countText != Number(count) ||
                values.Count != fixedFields + count ||
                (component != "" && component != typeof(Transform).AssemblyQualifiedName))
                throw new FormatException("Expected an exact GameObject or built-in Transform mount selector.");
            var path = new string[count];
            for (int i = 0; i < count; ++i) path[i] = Get(values, "path_" + Number(i));
            return new AuthoringSelector(Get(values, "scene_name"), path, component == "" ? null : component);
        }

        static bool BuildHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) return false;
            return true;
        }

        static string Get(IDictionary<string, string> fields, string key)
        {
            string value;
            if (fields == null || !fields.TryGetValue(key, out value) || value == null)
                throw new FormatException("Missing camera mount field: " + key);
            return value;
        }

        static string Number(long value) { return value.ToString(CultureInfo.InvariantCulture); }

        static bool Fits(Position p)
        {
            return Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                   Math.Abs(p.Z) <= float.MaxValue;
        }

        static double[] Vector(string value, int length)
        {
            var parts = value.Split(',');
            if (parts.Length != length) throw new FormatException("Wrong mount calibration vector length.");
            var result = new double[length];
            for (int i = 0; i < length; ++i)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) ||
                    !(Math.Abs(result[i]) <= float.MaxValue))
                    throw new FormatException("Invalid mount calibration number.");
            return result;
        }
    }
}
