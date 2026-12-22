using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public sealed class CameraMountRestorationException : Exception
    {
        public readonly Exception Operation, Restoration;

        internal CameraMountRestorationException(Exception operation, Exception restoration)
            : base("Mounted camera pose restoration failed.", operation ?? restoration)
        {
            Operation = operation;
            Restoration = restoration;
        }
    }

    // The owner decodes the explicit saved mount and the controller's selector
    // load output into string mappings. Only built-in Transform reads are used.
    public sealed class CameraMount
    {
        static readonly HashSet<Camera> borrowedCameras = new HashSet<Camera>();
        static readonly string TransformTypeName = typeof(Transform).AssemblyQualifiedName;
        static readonly string[] PathKeys = BuildPathKeys();
        readonly Thread thread;
        readonly AuthoringBrowser browser;
        readonly string game, build;
        readonly string selectorRole;
        readonly long selectorRevision, mountRevision;
        readonly string selectorRevisionText, mountRevisionText;
        readonly AuthoringSelector selector;
        readonly RigidPose calibration;
        readonly Func<IDictionary<string, string>> loadSelector, loadMount;
        readonly List<Component> componentScratch = new List<Component>(4);
        readonly CameraLocalRestoration pooledRestore = new CameraLocalRestoration();

        static string[] BuildPathKeys()
        {
            var keys = new string[AuthoringSelector.MaxDepth];
            for (int i = 0; i < keys.Length; ++i) keys[i] = "path_" + Number(i);
            return keys;
        }
        AuthoringHandle attached;
        long lastFrame = -1;
        bool retired, composing, rendering;

        public CameraMount(Thread mainThread, string gameId, string buildSha256,
            IDictionary<string, string> reviewedSelector, long expectedSelectorRevision,
            IDictionary<string, string> reviewedMount, long expectedMountRevision,
            Func<IDictionary<string, string>> loadCurrentSelector, Func<IDictionary<string, string>> loadCurrentMount)
            : this(mainThread, gameId, buildSha256, reviewedSelector, expectedSelectorRevision, reviewedMount,
                   expectedMountRevision, loadCurrentSelector, loadCurrentMount, null)
        {
        }

        public CameraMount(Thread mainThread, string gameId, string buildSha256,
            IDictionary<string, string> reviewedSelector, long expectedSelectorRevision,
            IDictionary<string, string> reviewedMount, long expectedMountRevision,
            Func<IDictionary<string, string>> loadCurrentSelector, Func<IDictionary<string, string>> loadCurrentMount,
            string selectorRole)
        {
            if (mainThread == null || mainThread != Thread.CurrentThread ||
                string.IsNullOrEmpty(gameId) || gameId.Length > 64 || !BuildHash(buildSha256) ||
                expectedSelectorRevision <= 0 || expectedMountRevision <= 0 ||
                loadCurrentSelector == null || loadCurrentMount == null || (selectorRole != null && selectorRole != "mount"))
                throw new ArgumentException("Incomplete camera mount approval.");

            thread = mainThread;
            browser = new AuthoringBrowser(thread, true);
            game = gameId;
            build = buildSha256;
            this.selectorRole = selectorRole;
            selectorRevision = expectedSelectorRevision;
            mountRevision = expectedMountRevision;
            selectorRevisionText = Number(expectedSelectorRevision);
            mountRevisionText = Number(expectedMountRevision);
            selector = ReadSelector(reviewedSelector);
            calibration = ReadMount(reviewedMount);
            loadSelector = loadCurrentSelector;
            loadMount = loadCurrentMount;
        }

        public AuthoringStatus ResolveTarget(GameObject[] approvedRoots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (retired || composing || rendering) return AuthoringStatus.Disabled;
            return browser.Resolve(approvedRoots, selector, out candidate);
        }

        // The caller separately approves the exact handle. Replacement is never automatic.
        public bool TryAttach(GameObject[] approvedRoots, AuthoringHandle approvedTarget)
        {
            if (Thread.CurrentThread != thread || retired || composing || rendering ||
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
            if (Thread.CurrentThread != thread || retired || composing || rendering || attached == null ||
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

        // False means no draw ran. The host owns both eye targets and the synchronous draw.
        public bool TryRenderStereo(GameObject[] approvedAnchorRoots, AuthoringBrowser cameraBrowser,
            GameObject[] approvedCameraRoots, AuthoringHandle approvedCamera, long frame, long trackingFrame,
            bool trusted, RigidPose head, RigidPose leftEyeToHead, RigidPose rightEyeToHead, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt, Action<Camera, int> draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (Thread.CurrentThread != thread || retired || composing || rendering || attached == null)
                return false;
            var camera = ApprovedCamera(cameraBrowser, approvedCameraRoots, approvedCamera);
            if (camera == null) return false;
            lock (borrowedCameras)
                if (!borrowedCameras.Add(camera)) return false;
            try
            {
                RigidPose left, right;
                if (!TryComposeStereo(approvedAnchorRoots, frame, trackingFrame, trusted, head,
                    leftEyeToHead, rightEyeToHead, origin, unitsPerMeter, retainGameTilt, out left, out right))
                    return false;

                var anchor = attached;
                if (!PairIsCurrent(approvedAnchorRoots, anchor, cameraBrowser, approvedCameraRoots, approvedCamera, camera))
                    return false;
                rendering = true;
                RenderEye(camera, left, 0, draw);
                RequireCurrentPair(approvedAnchorRoots, anchor, cameraBrowser, approvedCameraRoots, approvedCamera, camera);
                RenderEye(camera, right, 1, draw);
                RequireCurrentPair(approvedAnchorRoots, anchor, cameraBrowser, approvedCameraRoots, approvedCamera, camera);
                return true;
            }
            catch
            {
                if (rendering) Detach();
                throw;
            }
            finally
            {
                rendering = false;
                lock (borrowedCameras) borrowedCameras.Remove(camera);
            }
        }

        Camera ApprovedCamera(AuthoringBrowser cameraBrowser, GameObject[] roots, AuthoringHandle handle)
        {
            if (cameraBrowser == null || cameraBrowser.Validate(roots, handle) != AuthoringStatus.Unique)
                return null;
            var camera = handle.Target as Camera;
            if (camera == null || camera.enabled) return null;
            var camTransform = camera.transform;
            if (camTransform.childCount != 0) return null;
            var camObject = camera.gameObject;
            AuthoringHandle cameraObject;
            var objectPath = new AuthoringSelector(handle.Selector.SceneName, handle.Selector.Path);
            if (cameraBrowser.Resolve(roots, objectPath, out cameraObject) != AuthoringStatus.Unique ||
                !ReferenceEquals(cameraObject.Target, camObject)) return null;
            // The approved camera is dedicated to drawing. It cannot be the mount anchor.
            var anchorObject = attached.Target as GameObject;
            var anchor = anchorObject != null ? anchorObject.transform : attached.Target as Transform;
            if (ReferenceEquals(camTransform, anchor)) return null;
            componentScratch.Clear();
            try
            {
                camObject.GetComponents(componentScratch);
                for (int i = 0; i < componentScratch.Count; ++i)
                {
                    var component = componentScratch[i];
                    if (component == null || (!ReferenceEquals(component, camera) &&
                        !ReferenceEquals(component, camTransform))) return null;
                }
            }
            finally { componentScratch.Clear(); }
            return camera;
        }

        bool PairIsCurrent(GameObject[] anchorRoots, AuthoringHandle anchor, AuthoringBrowser cameraBrowser,
            GameObject[] cameraRoots, AuthoringHandle cameraHandle, Camera camera)
        {
            if (anchor == null || !ReferenceEquals(attached, anchor)) return false;
            if (browser.Validate(anchorRoots, anchor) != AuthoringStatus.Unique)
            {
                Detach();
                return false;
            }
            return ReferenceEquals(ApprovedCamera(cameraBrowser, cameraRoots, cameraHandle), camera);
        }

        void RequireCurrentPair(GameObject[] anchorRoots, AuthoringHandle anchor, AuthoringBrowser cameraBrowser,
            GameObject[] cameraRoots, AuthoringHandle cameraHandle, Camera camera)
        {
            if (!PairIsCurrent(anchorRoots, anchor, cameraBrowser, cameraRoots, cameraHandle, camera))
                throw new InvalidOperationException("Mounted stereo target changed during the draw. Discard the pair.");
        }

        void RenderEye(Camera camera, RigidPose eye, int index, Action<Camera, int> draw)
        {
            var target = camera.transform;
            bool savedChanged = target.hasChanged;
            var restore = pooledRestore;
            restore.Reset(camera, target.position, target.rotation, true);
            try
            {
            if (restore.AdmissionRefusal != null)
                throw new InvalidOperationException("Mounted camera pose admission refused: " + restore.AdmissionRefusal);

            bool? ownedChanged = null;
            Exception operation = null;
            try
            {
                try
                {
                    var p = eye.Position;
                    var q = eye.Rotation;
                    var position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                    var rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                    target.SetPositionAndRotation(position, rotation);
                    ownedChanged = target.hasChanged;
                    if (target.position != position || !(Math.Abs(Quaternion.Dot(target.rotation, rotation)) > .999999))
                        throw new InvalidOperationException("Mounted camera rejected the eye pose.");
                }
                finally { restore.RecordOwnedEyePose(); }
                draw(camera, index);
            }
            catch (Exception error)
            {
                operation = error;
                throw;
            }
            finally
            {
                try
                {
                    if (!restore.ChooseLocal())
                        throw new InvalidOperationException("Mounted camera pose changed: " + restore.Refusal);
                    bool currentChanged = target.hasChanged;
                    bool finalChanged = !ownedChanged.HasValue || currentChanged == ownedChanged.Value
                        ? savedChanged : currentChanged;
                    if (!restore.AlreadyRestoredNoWrite) restore.RestoreLocal();
                    restore.ObserveAfterRestoration();
                    string refusal = restore.GuardedResultRefusal();
                    if (refusal != null) throw new InvalidOperationException("Mounted camera pose changed: " + refusal);
                    if (target.hasChanged != finalChanged) target.hasChanged = finalChanged;
                }
                catch (Exception error)
                {
                    throw new CameraMountRestorationException(operation, error);
                }
            }
            }
            finally { restore.ReleaseEngineReferences(); }
        }

        bool Current()
        {
            try
            {
                if (MatchesSelector(loadSelector()))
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

        bool MatchesSelector(IDictionary<string, string> values)
        {
            RequireIdentity(values);
            if (Get(values, "revision") != selectorRevisionText)
                throw new FormatException("Stale mount selector revision.");
            return MatchesTarget(values, selectorRole == null ? 7 : 8, selector);
        }

        AuthoringSelector ReadSelector(IDictionary<string, string> values)
        {
            RequireIdentity(values);
            if (Get(values, "revision") != selectorRevisionText)
                throw new FormatException("Stale mount selector revision.");
            return ReadTarget(values, selectorRole == null ? 7 : 8);
        }

        RigidPose ReadMount(IDictionary<string, string> values)
        {
            RequireIdentity(values);
            if (Get(values, "kind") != "camera_mount" ||
                Get(values, "selector_revision") != selectorRevisionText ||
                Get(values, "revision") != mountRevisionText ||
                !MatchesTarget(values, selectorRole == null ? 11 : 12, selector))
                throw new FormatException("Saved camera mount does not match the reviewed selection.");
            double px, py, pz, qx, qy, qz, qw;
            ParseVector3(Get(values, "offset_world"), out px, out py, out pz);
            ParseVector4(Get(values, "rotation_xyzw"), out qx, out qy, out qz, out qw);
            if (Math.Abs(qx*qx + qy*qy + qz*qz + qw*qw - 1) > .000001)
                throw new FormatException("Mount calibration rotation must have unit length.");
            return new RigidPose(new Position(px, py, pz), new Orientation(qx, qy, qz, qw));
        }

        void RequireIdentity(IDictionary<string, string> values)
        {
            if (Get(values, "schema_version") != "1" || Get(values, "game_id") != game ||
                Get(values, "build_sha256") != build ||
                (selectorRole != null && Get(values, "selector_role") != selectorRole))
                throw new FormatException("Camera mount game or build identity differs.");
        }

        static bool MatchesTarget(IDictionary<string, string> values, int fixedFields, AuthoringSelector expected)
        {
            string countText = Get(values, "path_count");
            int count;
            string component = Get(values, "component_type");
            if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > AuthoringSelector.MaxDepth || countText != Number(count) ||
                values.Count != fixedFields + count ||
                (component != "" && component != TransformTypeName))
                throw new FormatException("Expected an exact GameObject or built-in Transform mount selector.");
            string sceneName = Get(values, "scene_name");
            if (string.IsNullOrEmpty(sceneName) || sceneName.Length > AuthoringSelector.MaxText)
                throw new ArgumentException("Invalid scene, path or component type.");
            bool matches = expected.Matches(sceneName, component == "" ? null : component, count);
            for (int i = 0; i < count; ++i)
            {
                string segment = Get(values, PathKeys[i]);
                if (segment.Length > AuthoringSelector.MaxText)
                    throw new ArgumentException("Invalid path segment.");
                if (matches && segment != expected.Segment(i)) matches = false;
            }
            return matches;
        }

        static AuthoringSelector ReadTarget(IDictionary<string, string> values, int fixedFields)
        {
            string countText = Get(values, "path_count");
            int count;
            string component = Get(values, "component_type");
            if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > AuthoringSelector.MaxDepth || countText != Number(count) ||
                values.Count != fixedFields + count ||
                (component != "" && component != TransformTypeName))
                throw new FormatException("Expected an exact GameObject or built-in Transform mount selector.");
            var path = new string[count];
            for (int i = 0; i < count; ++i) path[i] = Get(values, PathKeys[i]);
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

        static double ParseComponent(string value, int start, int length)
        {
            double parsed;
            if (!double.TryParse(value.Substring(start, length), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                !(Math.Abs(parsed) <= float.MaxValue))
                throw new FormatException("Invalid mount calibration number.");
            return parsed;
        }

        static void ParseVector3(string value, out double x, out double y, out double z)
        {
            int c1 = value.IndexOf(',');
            int c2 = c1 >= 0 ? value.IndexOf(',', c1 + 1) : -1;
            if (c1 < 0 || c2 < 0 || value.IndexOf(',', c2 + 1) >= 0)
                throw new FormatException("Wrong mount calibration vector length.");
            x = ParseComponent(value, 0, c1);
            y = ParseComponent(value, c1 + 1, c2 - c1 - 1);
            z = ParseComponent(value, c2 + 1, value.Length - c2 - 1);
        }

        static void ParseVector4(string value, out double x, out double y, out double z, out double w)
        {
            int c1 = value.IndexOf(',');
            int c2 = c1 >= 0 ? value.IndexOf(',', c1 + 1) : -1;
            int c3 = c2 >= 0 ? value.IndexOf(',', c2 + 1) : -1;
            if (c1 < 0 || c2 < 0 || c3 < 0 || value.IndexOf(',', c3 + 1) >= 0)
                throw new FormatException("Wrong mount calibration vector length.");
            x = ParseComponent(value, 0, c1);
            y = ParseComponent(value, c1 + 1, c2 - c1 - 1);
            z = ParseComponent(value, c2 + 1, c3 - c2 - 1);
            w = ParseComponent(value, c3 + 1, value.Length - c3 - 1);
        }
    }
}
