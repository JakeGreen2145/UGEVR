using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    // Only storage and managed type identities survive a pair. Desktop cameras
    // are sampled afresh and rendered through the injector's private camera.
    internal sealed class ScreenUiCameraStack
    {
        static readonly Rect FullViewport = new Rect(0, 0, 1, 1);
        readonly Dictionary<Type, Type> cameraTypes = new Dictionary<Type, Type>();
        readonly Dictionary<Type, Type> rootTypes = new Dictionary<Type, Type>();
        readonly List<Behaviour> components = new List<Behaviour>();
        readonly List<Entry> entries = new List<Entry>();
        Camera[] candidates = new Camera[8];
        readonly Position[] projected = new Position[4];
        readonly PanelCoverage coverage = new PanelCoverage();

        struct Entry
        {
            internal Camera Camera;
            internal Behaviour Marker, Root;
            internal Rect Viewport;
            internal Matrix4x4 View, Projection;
            internal Vector3 Position;
            internal Quaternion Rotation;
            internal float Depth, Near, Far;
            internal int Id, Mask;
            internal CameraClearFlags Clear;
        }

        internal int Count { get { return entries.Count; } }

        static Type MarkerType(Type type, string name, Dictionary<Type, Type> cache)
        {
            Type marker;
            if (cache.TryGetValue(type, out marker)) return marker;
            for (marker = type; marker != null && marker.Name != name; marker = marker.BaseType) {}
            cache.Add(type, marker);
            return marker;
        }

        bool FindMarkers(Camera camera, out Behaviour marker, out Behaviour root)
        {
            marker = root = null;
            try
            {
                camera.GetComponents(components);
                Type cameraType = null;
                foreach (var component in components)
                {
                    if (component == null || !component.enabled || !component.isActiveAndEnabled) continue;
                    cameraType = MarkerType(component.GetType(), "UICamera", cameraTypes);
                    if (cameraType == null) continue;
                    marker = component;
                    break;
                }
                if (marker == null) return false;

                for (var parent = camera.transform; parent != null; parent = parent.parent)
                {
                    parent.GetComponents(components);
                    foreach (var component in components)
                    {
                        if (component == null || !component.enabled || !component.isActiveAndEnabled) continue;
                        var type = MarkerType(component.GetType(), "UIRoot", rootTypes);
                        if (type == null || type.Assembly != cameraType.Assembly || type.Namespace != cameraType.Namespace) continue;
                        root = component;
                        return true;
                    }
                }
                return false;
            }
            finally { components.Clear(); }
        }

        internal static bool ValidViewport(Rect rect)
        {
            return rect.x >= 0 && rect.y >= 0 && rect.width > 0 && rect.height > 0 &&
                rect.x + rect.width <= 1 && rect.y + rect.height <= 1;
        }

        internal void Discover(Camera scene)
        {
            entries.Clear();
            int count = Camera.allCamerasCount;
            if (count == 0) return;
            if (count > candidates.Length) candidates = new Camera[count];
            try
            {
                count = Camera.GetAllCameras(candidates);
                for (int i = 0; i < count; ++i)
                {
                    var camera = candidates[i];
                    if (camera == null || camera == scene || !camera.isActiveAndEnabled || !camera.orthographic ||
                        camera.targetTexture != null || camera.targetDisplay != scene.targetDisplay || !(camera.depth >= scene.depth)) continue;
                    var loaded = camera.gameObject.scene;
                    if (!loaded.IsValid() || !loaded.isLoaded) continue;
                    var clear = camera.clearFlags;
                    var mask = camera.cullingMask;
                    var viewport = camera.rect;
                    // Restrict automatic admission to a dedicated UI layer.
                    // A shared mask would replay world geometry on the panel.
                    if ((clear != CameraClearFlags.Depth && clear != CameraClearFlags.Nothing) ||
                        mask != (1 << camera.gameObject.layer) || (mask & scene.cullingMask) != 0 || !ValidViewport(viewport)) continue;
                    Behaviour marker, root;
                    if (!FindMarkers(camera, out marker, out root)) continue;
                    var entry = new Entry { Camera = camera, Marker = marker, Root = root, Viewport = viewport,
                        View = camera.worldToCameraMatrix, Projection = camera.projectionMatrix,
                        Position = camera.transform.position, Rotation = camera.transform.rotation,
                        Depth = camera.depth, Near = camera.nearClipPlane, Far = camera.farClipPlane,
                        Id = camera.GetInstanceID(), Mask = mask, Clear = clear };
                    int index = entries.Count;
                    while (index > 0 && ComesBefore(entry, entries[index-1])) --index;
                    entries.Insert(index, entry);
                }
            }
            finally { Array.Clear(candidates, 0, candidates.Length); }
        }

        static bool ComesBefore(Entry a, Entry b)
        {
            return a.Depth < b.Depth || (a.Depth == b.Depth && a.Id < b.Id);
        }

        internal void Clear() { entries.Clear(); }

        void VerifyCurrent(Entry entry, int display)
        {
            var camera = entry.Camera;
            if (camera == null || !camera.isActiveAndEnabled || !camera.orthographic ||
                camera.targetTexture != null || camera.targetDisplay != display || camera.cullingMask != entry.Mask ||
                !UnityValue.Same(camera.rect, entry.Viewport) || camera.depth != entry.Depth || camera.clearFlags != entry.Clear ||
                entry.Marker == null || !entry.Marker.isActiveAndEnabled || !entry.Marker.enabled ||
                entry.Root == null || !entry.Root.isActiveAndEnabled || !entry.Root.enabled)
                throw new ScreenUiChangedException();
            var scene = camera.gameObject.scene;
            if (!scene.IsValid() || !scene.isLoaded) throw new ScreenUiChangedException();
        }

        internal void Render(Camera ui, RenderTexture scratch, RenderTexture destination, RigidPose head,
            double distance, double width, double aspect)
        {
            if (entries.Count == 0) return;
#if UGEVR_UNITY53
            throw new NotSupportedException("Screen camera HUDs require texture copies.");
#else
            var eyeView = ui.worldToCameraMatrix;
            var eyeProjection = ui.projectionMatrix;
            var eye = eyeProjection * eyeView;
            var eyePosition = ui.transform.position;
            var eyeRotation = ui.transform.rotation;
            var viewport = ui.rect;
            var depth = ui.depth;
            var mask = ui.cullingMask;
            var clear = ui.clearFlags;
            var near = ui.nearClipPlane;
            var far = ui.farClipPlane;
            var ortho = ui.orthographic;
            var stereo = ui.stereoTargetEye;
            int display = ui.targetDisplay;
            bool depthReady = false;
            Rect previousViewport = default(Rect);
            try
            {
                foreach (var entry in entries)
                {
                    VerifyCurrent(entry, display);
                    Matrix4x4 projection;
                    if (!MapPanel(eye, entry.Projection, entry.Viewport, head, distance, width, aspect,
                        destination.width, destination.height, projected, out projection) ||
                        !coverage.SetVisible(projected, destination.width, destination.height, near)) continue;

                    Graphics.CopyTexture(destination, scratch);
                    ui.transform.position = entry.Position;
                    ui.transform.rotation = entry.Rotation;
                    ui.orthographic = true;
                    ui.nearClipPlane = entry.Near;
                    ui.farClipPlane = entry.Far;
                    ui.worldToCameraMatrix = entry.View;
                    ui.projectionMatrix = projection;
                    ui.ResetCullingMatrix();
                    ui.rect = FullViewport;
                    ui.depth = entry.Depth;
                    ui.stereoTargetEye = StereoTargetEyeMask.None;
                    ui.cullingMask = entry.Mask;
                    ui.clearFlags = depthReady && UnityValue.Same(entry.Viewport, previousViewport) ? entry.Clear : CameraClearFlags.Depth;
                    ui.targetTexture = scratch;
                    using (new RenderTargetScope(pushMatrix: false)) OverlayCameraPass.Render(ui);
                    VerifyCurrent(entry, display);
                    CopyRuns(scratch, destination, coverage);
                    depthReady = true;
                    previousViewport = entry.Viewport;
                }
            }
            finally
            {
                if (ui != null)
                {
                    if (ui.enabled) ui.enabled = false;
                    ui.targetTexture = null;
                    ui.transform.position = eyePosition;
                    ui.transform.rotation = eyeRotation;
                    ui.orthographic = ortho;
                    ui.nearClipPlane = near;
                    ui.farClipPlane = far;
                    ui.worldToCameraMatrix = eyeView;
                    ui.projectionMatrix = eyeProjection;
                    ui.ResetCullingMatrix();
                    ui.rect = viewport;
                    ui.depth = depth;
                    ui.stereoTargetEye = stereo;
                    ui.cullingMask = mask;
                    ui.clearFlags = clear;
                }
            }
#endif
        }

        // Map orthographic clip XY onto the same physical panel as the uGUI
        // roots. Keep the eye's homogeneous W for asymmetric and canted eyes.
        internal static bool MapPanel(Matrix4x4 eye, Matrix4x4 source, Rect viewport, RigidPose head,
            double distance, double width, double aspect, int pixelsWide, int pixelsHigh, Position[] projected,
            out Matrix4x4 projection)
        {
            projection = default(Matrix4x4);
            if (source[3,0] != 0 || source[3,1] != 0 || source[3,2] != 0 || source[3,3] != 1) return false;
            double height = width / aspect;
            var center = head.Position + head.Rotation.Rotate(new Position(
                (viewport.x + viewport.width * .5 - .5) * width,
                (viewport.y + viewport.height * .5 - .5) * height, distance));
            var right = head.Rotation.Rotate(new Position(width * viewport.width * .5, 0, 0));
            var up = head.Rotation.Rotate(new Position(0, height * viewport.height * .5, 0));
            var clipCenter = Transform(eye, center, 1);
            var clipRight = Transform(eye, right, 0);
            var clipUp = Transform(eye, up, 0);
            float minDepth = clipCenter.w - Math.Abs(clipRight.w) - Math.Abs(clipUp.w);
            if (!(minDepth > 0) || Single.IsInfinity(minDepth)) return false;
            for (int i = 0; i < 4; ++i)
            {
                int x = i < 2 ? -1 : 1, y = i == 0 || i == 3 ? -1 : 1;
                double w = clipCenter.w + x * clipRight.w + y * clipUp.w;
                projected[i] = new Position(((clipCenter.x + x * clipRight.x + y * clipUp.x) / w + 1) * .5 * pixelsWide,
                    ((clipCenter.y + x * clipRight.y + y * clipUp.y) / w + 1) * .5 * pixelsHigh, w);
            }
            var mapping = new Matrix4x4();
            mapping[0,0] = clipRight.x; mapping[0,1] = clipUp.x; mapping[0,3] = clipCenter.x;
            mapping[1,0] = clipRight.y; mapping[1,1] = clipUp.y; mapping[1,3] = clipCenter.y;
            mapping[2,2] = minDepth;
            mapping[3,0] = clipRight.w; mapping[3,1] = clipUp.w; mapping[3,3] = clipCenter.w;
            projection = mapping * source;
            return true;
        }

        static Vector4 Transform(Matrix4x4 matrix, Position p, int w)
        {
            return new Vector4 {
                x = (float)(matrix[0,0] * p.X + matrix[0,1] * p.Y + matrix[0,2] * p.Z + matrix[0,3] * w),
                y = (float)(matrix[1,0] * p.X + matrix[1,1] * p.Y + matrix[1,2] * p.Z + matrix[1,3] * w),
                w = (float)(matrix[3,0] * p.X + matrix[3,1] * p.Y + matrix[3,2] * p.Z + matrix[3,3] * w)
            };
        }

        internal static void CopyRuns(RenderTexture source, RenderTexture target, PanelCoverage region)
        {
#if UGEVR_UNITY53
            throw new NotSupportedException("Screen camera HUDs require texture copies.");
#else
            foreach (var run in region.Runs)
                Graphics.CopyTexture(source, 0, 0, run.Left, run.Bottom, run.Width, run.Height,
                    target, 0, 0, run.Left, run.Bottom);
#endif
        }
    }
}
