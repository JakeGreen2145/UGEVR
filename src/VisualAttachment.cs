using System;
using UnityEngine;

namespace Ugevr
{
    public enum VisualSource { None, Hmd, LeftAim, LeftGrip, RightAim, RightGrip }

    // Supplied by the tracking owner after conversion to Unity world space.
    public sealed class VisualAttachmentSample
    {
        public readonly VisualSource Source;
        public readonly long Frame;
        public readonly RigidPose WorldPose;
        public readonly bool Trusted;

        public VisualAttachmentSample(VisualSource source, long frame, RigidPose worldPose, bool trusted)
        {
            Source = source;
            Frame = frame;
            WorldPose = worldPose;
            Trusted = trusted;
        }
    }

    public sealed class VisualRestorationException : Exception
    {
        public readonly Exception Operation, Position, Rotation, ChangedFlag;

        internal VisualRestorationException(Exception operation, Exception position,
            Exception rotation, Exception changedFlag)
            : base("Visual attachment restoration failed. Stop rendering this attachment.",
                operation ?? position ?? rotation ?? changedFlag)
        {
            Operation = operation;
            Position = position;
            Rotation = rotation;
            ChangedFlag = changedFlag;
        }
    }

    public sealed class VisualAttachment
    {
        readonly AuthoringHandle selection;
        readonly VisualSource source;
        readonly RigidPose localOffset;

        public VisualAttachment(AuthoringHandle selection, VisualSource source, RigidPose localOffset)
        {
            if (selection == null) throw new ArgumentNullException("selection");
            if (source < VisualSource.Hmd || source > VisualSource.RightGrip)
                throw new ArgumentOutOfRangeException("source");
            if (!Fits(localOffset.Position)) throw new ArgumentException("Invalid offset.");
            this.selection = selection;
            this.source = source;
            this.localOffset = new RigidPose(localOffset.Position, localOffset.Rotation);
        }

        static bool Fits(Position p)
        {
            return Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                   Math.Abs(p.Z) <= float.MaxValue;
        }

        internal static EditorPreview PreviewEditor(AuthoringBrowser browser, GameObject[] roots,
            AuthoringHandle selected, RigidPose anchor, StoredVisualAttachment.EditorOffset offset,
            float unitsPerMeter)
        {
            if (selected == null || browser.ValidateEditorHit(roots, selected) != AuthoringStatus.Unique)
                return default(EditorPreview);
            var obj = selected.Target as GameObject;
            if (!CanPreviewEditor(obj)) return default(EditorPreview);
            var position = anchor.Position + anchor.Rotation.Rotate(offset.Pose.Position);
            if (!Fits(position)) return default(EditorPreview);
            var rotation = anchor.Rotation * offset.Pose.Rotation;
            var target = obj.transform;
            var canvas = obj.GetComponent<Canvas>();
            var preview = new EditorPreview(target, canvas);
            try
            {
                float scale = (float)offset.Scale;
                var localScale = target.localScale * scale;
                if (canvas != null && canvas.renderMode != RenderMode.WorldSpace)
                {
                    var rect = (RectTransform)target;
                    var size = rect.rect.size;
                    var parent = target.parent == null ? new Vector3(1, 1, 1) : target.parent.lossyScale;
                    float tolerance = Math.Max(.000001f, Math.Abs(parent.x) * .00001f);
                    if (!(size.x > 0) || !(size.y > 0) || !(parent.x > 0) ||
                        Math.Abs(parent.x - parent.y) > tolerance || Math.Abs(parent.x - parent.z) > tolerance)
                        return default(EditorPreview);
                    canvas.renderMode = RenderMode.WorldSpace;
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, size.x);
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, size.y);
                    float pixelScale = unitsPerMeter * scale / (size.x * parent.x);
                    localScale = new Vector3(pixelScale, pixelScale, pixelScale);
                }
                target.position = InWorldPicker.Vector(position);
                target.rotation = new Quaternion((float)rotation.X, (float)rotation.Y,
                    (float)rotation.Z, (float)rotation.W);
                target.localScale = localScale;
                return preview;
            }
            catch
            {
                preview.Dispose();
                throw;
            }
        }

        internal struct EditorPreview : IDisposable
        {
            readonly Transform target;
            readonly Canvas canvas;
            readonly Vector3 position, scale;
            readonly Quaternion rotation;
            readonly bool changed;
            readonly RenderMode mode;
            readonly RectTransform rect;
            readonly Vector2 size, anchorMin, anchorMax, pivot;
            readonly Camera worldCamera;
            readonly float planeDistance, scaleFactor, referencePixels;

            internal EditorPreview(Transform target, Canvas canvas)
            {
                this.target = target;
                position = target.localPosition;
                rotation = target.localRotation;
                scale = target.localScale;
                changed = target.hasChanged;
                this.canvas = canvas;
                mode = canvas == null ? RenderMode.WorldSpace : canvas.renderMode;
                rect = mode == RenderMode.WorldSpace ? null : (RectTransform)target;
                size = rect == null ? default(Vector2) : rect.sizeDelta;
                anchorMin = rect == null ? default(Vector2) : rect.anchorMin;
                anchorMax = rect == null ? default(Vector2) : rect.anchorMax;
                pivot = rect == null ? default(Vector2) : rect.pivot;
                worldCamera = rect == null ? null : canvas.worldCamera;
                planeDistance = rect == null ? 0 : canvas.planeDistance;
                scaleFactor = rect == null ? 0 : canvas.scaleFactor;
                referencePixels = rect == null ? 0 : canvas.referencePixelsPerUnit;
            }

            internal bool Applied { get { return target != null; } }

            public void Dispose()
            {
                if (target == null) return;
                Exception modeError = null, scaleError = null;
                if (canvas != null && rect != null)
                {
                    try
                    {
                        canvas.renderMode = mode;
                        canvas.worldCamera = worldCamera;
                        canvas.planeDistance = planeDistance;
                        canvas.scaleFactor = scaleFactor;
                        canvas.referencePixelsPerUnit = referencePixels;
                        rect.anchorMin = anchorMin;
                        rect.anchorMax = anchorMax;
                        rect.pivot = pivot;
                        rect.sizeDelta = size;
                    }
                    catch (Exception error) { modeError = error; }
                }
                try { target.localScale = scale; }
                catch (Exception error) { scaleError = error; }
                var cleanupError = modeError ?? scaleError;
                Restore(target, position, rotation, changed || cleanupError != null, cleanupError);
                if (cleanupError != null) throw new VisualRestorationException(cleanupError, null, null, null);
            }
        }

        internal static bool CanPreviewEditor(GameObject obj)
        {
            if (obj == null || !obj.activeInHierarchy) return false;
            var canvas = obj.GetComponent<Canvas>();
            if (canvas != null && (!canvas.isRootCanvas || !(obj.transform is RectTransform))) return false;
            if (canvas == null && obj.GetComponent<MeshRenderer>() == null) return false;
            int remaining = AuthoringBrowser.MaxComponents;
            return VisualTree(obj.transform, canvas != null, 0, ref remaining);
        }

        static bool VisualTree(Transform node, bool ui, int depth, ref int remaining)
        {
            if (depth >= AuthoringBrowser.MaxDepth) return false;
            var components = node.gameObject.GetComponents<Component>();
            if ((remaining -= components.Length) < 0) return false;
            foreach (var component in components)
            {
                if (component == null) return false;
                var type = component.GetType();
                if (type == typeof(Transform) || type == typeof(MeshFilter) || type == typeof(MeshRenderer))
                    continue;
                if (!ui) return false;
                if (type == typeof(RectTransform) || type == typeof(Canvas) || type == typeof(CanvasRenderer) ||
                    type == typeof(CanvasGroup)) continue;
                if (type.Assembly.GetName().Name != "UnityEngine.UI") return false;
                switch (type.FullName)
                {
                    case "UnityEngine.UI.Image":
                    case "UnityEngine.UI.RawImage":
                    case "UnityEngine.UI.Text":
                    case "UnityEngine.UI.CanvasScaler":
                    case "UnityEngine.UI.GraphicRaycaster":
                        break;
                    default: return false;
                }
            }
            for (int i = 0; i < node.childCount; ++i)
                if (!VisualTree(node.GetChild(i), ui, depth + 1, ref remaining)) return false;
            return true;
        }

        // False means no draw was attempted. Exceptions after admission propagate.
        public bool TryRender(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle approvedVisual, long currentFrame, VisualAttachmentSample sample, Action draw)
        {
            return TryRenderValidated(selection, source, localOffset, browser, approvedRoots,
                approvedVisual, currentFrame, sample, draw);
        }

        internal static bool TryRenderStatic(AuthoringHandle selection, VisualSource source, RigidPose localOffset,
            AuthoringBrowser browser, GameObject[] approvedRoots, AuthoringHandle approvedVisual,
            long currentFrame, VisualAttachmentSample sample, Action draw)
        {
            if (selection == null) throw new ArgumentNullException("selection");
            if (source < VisualSource.Hmd || source > VisualSource.RightGrip)
                throw new ArgumentOutOfRangeException("source");
            if (!Fits(localOffset.Position)) throw new ArgumentException("Invalid offset.");
            var normalized = new RigidPose(localOffset.Position, localOffset.Rotation);
            return TryRenderValidated(selection, source, normalized, browser, approvedRoots,
                approvedVisual, currentFrame, sample, draw);
        }

        static bool TryRenderValidated(AuthoringHandle selection, VisualSource source, RigidPose localOffset,
            AuthoringBrowser browser, GameObject[] approvedRoots, AuthoringHandle approvedVisual,
            long currentFrame, VisualAttachmentSample sample, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (browser == null || !ReferenceEquals(approvedVisual, selection) ||
                currentFrame < 0 || sample == null || !sample.Trusted ||
                sample.Frame != currentFrame || sample.Source != source ||
                !Fits(sample.WorldPose.Position)) return false;

            Position position;
            Orientation rotation;
            try
            {
                var pose = sample.WorldPose;
                position = pose.Position + pose.Rotation.Rotate(localOffset.Position);
                rotation = pose.Rotation * localOffset.Rotation;
            }
            catch (ArgumentException) { return false; }
            if (!Fits(position) || browser.Validate(approvedRoots, selection) != AuthoringStatus.Unique)
                return false;

            Transform target;
            Vector3 savedPosition;
            Quaternion savedRotation;
            bool changed;
            try
            {
                var obj = selection.Target as GameObject;
                if (obj == null || !SafeLeaf(obj, selection.Root)) return false;
                target = obj.transform;
                savedPosition = target.localPosition;
                savedRotation = target.localRotation;
                changed = target.hasChanged;
            }
            catch (Exception) { return false; }

            try
            {
                target.position = new Vector3((float)position.X, (float)position.Y, (float)position.Z);
                target.rotation = new Quaternion((float)rotation.X, (float)rotation.Y,
                                                 (float)rotation.Z, (float)rotation.W);
                draw();
            }
            catch (Exception error)
            {
                Restore(target, savedPosition, savedRotation, changed, error);
                throw;
            }
            Restore(target, savedPosition, savedRotation, changed, null);
            return true;
        }

        static void Restore(Transform target, Vector3 savedPosition, Quaternion savedRotation,
            bool changed, Exception operation)
        {
            // Never resolve a replacement. Preserve the original failure and all cleanup errors.
            if (target != null)
            {
                Exception positionError = null, rotationError = null, flagError = null;
                try { target.localPosition = savedPosition; }
                catch (Exception error) { positionError = error; }
                try { target.localRotation = savedRotation; }
                catch (Exception error) { rotationError = error; }
                // Do not hide a potentially modified pose from other transform readers.
                try { target.hasChanged = changed || positionError != null || rotationError != null; }
                catch (Exception error) { flagError = error; }
                if (positionError != null || rotationError != null || flagError != null)
                    throw new VisualRestorationException(operation, positionError, rotationError, flagError);
            }
        }

        static bool SafeLeaf(GameObject leaf, GameObject root)
        {
            if (leaf.transform.childCount != 0) return false;
            bool mesh = false;
            var node = leaf;
            for (int depth = 0; depth < AuthoringBrowser.MaxDepth; ++depth)
            {
                var components = node.GetComponents<Component>();
                for (int i = 0; i < components.Length; ++i)
                {
                    var component = components[i];
                    if (component == null) return false;
                    var type = component.GetType();
                    if (type == typeof(Transform)) continue;
                    if (!ReferenceEquals(node, leaf)) return false;
                    if (type == typeof(MeshRenderer)) mesh = true;
                    else if (type != typeof(MeshFilter)) return false;
                }
                var parent = node.transform.parent;
                if (ReferenceEquals(node, root)) return mesh && ReferenceEquals(parent, null);
                if (parent == null) return false;
                node = parent.gameObject;
            }
            return false;
        }
    }
}
