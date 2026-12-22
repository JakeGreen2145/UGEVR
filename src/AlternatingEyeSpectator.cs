using System;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Built-in desktop only. The controlled owner calls Tick at end of frame on the Unity thread.
    internal sealed class AlternatingEyeSpectator : IDisposable
    {
        static readonly Func<long> getTimestamp = Stopwatch.GetTimestamp;
        readonly Thread issuer = Thread.CurrentThread;
        readonly StereoCaptureHistory history = new StereoCaptureHistory();
        readonly CameraLifetime selection = new CameraLifetime(new RenderActivity());
        readonly Camera[] eyes = new Camera[2];
        readonly Transform[] eyeTransforms = new Transform[2];
        readonly RenderTexture[] targets = new RenderTexture[2];
        readonly IntPtr[] resources = new IntPtr[2];
        readonly TrackingOrigin origin = new TrackingOrigin();
        readonly Camera.CameraCallback onPreRender, onPostRender;
        readonly Func<int, EyeCapture> captureEyeCallback;
        long token;
        int width, height, screenWidth, screenHeight, mirror, lastFrame = -1;
        StereoCadence cadence;
        bool busy, disposed;
        Camera drawEye;
        RenderTexture drawTarget;
        Matrix4x4 drawProjection, drawView, drawCulling;
        int drawMask, drawBefore, drawAfter;
        Color drawClear;
        Camera tickDesktop;
        Transform tickDesktopTransform;
        Vector3 tickAnchorPosition;
        Quaternion tickAnchorRotation;
        Matrix4x4 tickProjection, tickView;
        int tickMask, tickFrame;
        CameraClearFlags tickClear;
        float tickNear, tickFar;
        RigidPose tickAnchor, tickSequentialHead;
        long tickSequentialPoseTicks;
        StereoCadence tickMode;
        Func<RigidPose> tickSampleHead;
        Func<int, StereoOptics.Eye> tickOptics;

        internal AlternatingEyeSpectator()
        {
            onPreRender = OnPreRender;
            onPostRender = OnPostRender;
            captureEyeCallback = CaptureEye;
        }

        bool DrawUnchanged()
        {
            return drawEye && !drawEye.enabled && drawEye.targetTexture == drawTarget &&
                drawEye.stereoTargetEye == StereoTargetEyeMask.None && drawEye.clearFlags == CameraClearFlags.SolidColor &&
                UnityValue.Same(drawEye.rect, new Rect(0, 0, 1, 1)) && drawEye.cullingMask == drawMask &&
                UnityValue.Same(drawEye.backgroundColor, drawClear) &&
                UnityValue.Same(drawEye.projectionMatrix, drawProjection) &&
                UnityValue.Same(drawEye.worldToCameraMatrix, drawView) &&
                UnityValue.Same(drawEye.cullingMatrix, drawCulling);
        }

        void OnPreRender(Camera camera)
        {
            if (camera == drawEye) drawBefore = DrawUnchanged() ? drawBefore + 1 : -10;
        }

        void OnPostRender(Camera camera)
        {
            if (camera == drawEye) drawAfter = DrawUnchanged() ? drawAfter + 1 : -10;
        }

        internal StereoMirrorFrame? Tick(Camera desktop, StereoCadence mode, int selectedEye,
            int targetWidth, int targetHeight, Func<RigidPose> sampleHead, Func<int, StereoOptics.Eye> optics)
        {
            if (Thread.CurrentThread != issuer || disposed || busy) throw new InvalidOperationException("Stereo owner is unavailable");
            busy = true;
            try
            {
                int frame = Time.frameCount;
                if (frame == lastFrame) throw new InvalidOperationException("Repeated stereo desktop frame");
                bool skipped = lastFrame >= 0 && frame - lastFrame != 1;
                lastFrame = frame;
                if (selectedEye == -1)
                {
                    Reset();
                    return null;
                }
                long selected = selection.Select(desktop);
                if (selectedEye < 0 || selectedEye > 1 || !DesktopReady(desktop, targetWidth, targetHeight))
                    throw new InvalidOperationException("Unsupported stereo desktop configuration");

                if (skipped || token != selected || width != targetWidth || height != targetHeight ||
                    cadence != mode || mirror != selectedEye || screenWidth != Screen.width || screenHeight != Screen.height)
                {
                    Reset();
                    token = selected;
                    width = targetWidth;
                    height = targetHeight;
                    screenWidth = Screen.width;
                    screenHeight = Screen.height;
                    cadence = mode;
                    mirror = selectedEye;
                    CreateEyes();
                }

                tickDesktop = desktop;
                tickDesktopTransform = desktop.transform;
                tickAnchorPosition = tickDesktopTransform.position;
                tickAnchorRotation = tickDesktopTransform.rotation;
                tickProjection = desktop.projectionMatrix;
                tickView = desktop.worldToCameraMatrix;
                tickMask = desktop.cullingMask;
                tickClear = desktop.clearFlags;
                tickNear = desktop.nearClipPlane;
                tickFar = desktop.farClipPlane;
                tickAnchor = new RigidPose(new Position(tickAnchorPosition.x, tickAnchorPosition.y, tickAnchorPosition.z),
                    new Orientation(tickAnchorRotation.x, tickAnchorRotation.y, tickAnchorRotation.z, tickAnchorRotation.w));
                tickMode = mode;
                tickFrame = frame;
                tickSampleHead = sampleHead;
                tickOptics = optics;
                tickSequentialHead = default(RigidPose);
                tickSequentialPoseTicks = 0;
                var presented = history.Capture(mode, frame, selectedEye, captureEyeCallback, getTimestamp, Stopwatch.Frequency / 4);
                if (presented.HasValue) Present(targets[selectedEye]);
                return presented;
            }
            catch
            {
                Reset();
                throw;
            }
            finally
            {
                tickDesktop = null;
                tickDesktopTransform = null;
                tickSampleHead = null;
                tickOptics = null;
                busy = false;
            }
        }

        void CheckDesktopBinding()
        {
            var desktop = tickDesktop;
            if (!selection.Valid(token) || !DesktopReady(desktop, width, height) ||
                screenWidth != Screen.width || screenHeight != Screen.height ||
                !UnityValue.Same(tickDesktopTransform.position, tickAnchorPosition) || !UnityValue.Same(tickDesktopTransform.rotation, tickAnchorRotation) ||
                !UnityValue.Same(desktop.projectionMatrix, tickProjection) || !UnityValue.Same(desktop.worldToCameraMatrix, tickView) ||
                desktop.cullingMask != tickMask || desktop.clearFlags != tickClear ||
                desktop.nearClipPlane != tickNear || desktop.farClipPlane != tickFar)
                throw new InvalidOperationException("Desktop camera binding changed");
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                if (!target || !target.IsCreated() || target.width != width || target.height != height ||
                    target.GetNativeTexturePtr() != resources[i])
                    throw new InvalidOperationException("Eye target changed");
            }
        }

        EyeCapture CaptureEye(int eye)
        {
            CheckDesktopBinding();
            RigidPose head;
            long poseTicks;
            if (tickMode == StereoCadence.Sequential && eye == 1)
            {
                head = tickSequentialHead;
                poseTicks = tickSequentialPoseTicks;
            }
            else
            {
                head = tickSampleHead();
                poseTicks = Stopwatch.GetTimestamp();
                tickSequentialHead = head;
                tickSequentialPoseTicks = poseTicks;
            }
            var calibration = tickOptics(eye);
            var pose = TrackingMath.ComposeEye(tickAnchor, head, calibration.EyeToHead, origin, 1, true);
            Draw(eye, tickDesktop, pose, EyeCameraProjection.Projection(calibration, tickNear, tickFar));
            long imageTicks = Stopwatch.GetTimestamp();
            CheckDesktopBinding();
            return new EyeCapture(history.Generation, eye, tickFrame, poseTicks, imageTicks);
        }

        static bool DesktopReady(Camera camera, int w, int h)
        {
            return CameraLifetime.DesktopCandidate(camera) && Camera.main == camera && camera.targetDisplay == 0 &&
                UnityValue.Same(camera.rect, new Rect(0, 0, 1, 1)) && camera.clearFlags == CameraClearFlags.SolidColor &&
                GraphicsSettings.renderPipelineAsset == null && w > 0 && h > 0 &&
                Screen.width > 0 && Screen.height > 0 && (long)w * Screen.height == (long)h * Screen.width;
        }

        void CreateEyes()
        {
            for (int i = 0; i < eyes.Length; i++)
            {
                var owner = new GameObject("UGEVR spectator eye " + i);
                owner.hideFlags = HideFlags.HideAndDontSave;
                eyes[i] = owner.AddComponent<Camera>();
                eyeTransforms[i] = eyes[i].transform;
                eyes[i].enabled = false;
                targets[i] = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                targets[i].filterMode = FilterMode.Point;
                if (!targets[i].Create()) throw new InvalidOperationException("Cannot create eye target");
                resources[i] = targets[i].GetNativeTexturePtr();
                if (resources[i] == IntPtr.Zero) throw new InvalidOperationException("Missing eye target");
            }
            if (resources[0] == resources[1]) throw new InvalidOperationException("Aliased eye targets");
        }

        static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }

        void Draw(int side, Camera desktop, RigidPose pose, Matrix4x4 projection)
        {
            var eye = eyes[side];
            var eyeTransform = eyeTransforms[side];
            var target = targets[side];
            var p = pose.Position;
            var q = pose.Rotation;
            if (!Finite(projection.m00) || !Finite(projection.m01) || !Finite(projection.m02) || !Finite(projection.m03) ||
                !Finite(projection.m10) || !Finite(projection.m11) || !Finite(projection.m12) || !Finite(projection.m13) ||
                !Finite(projection.m20) || !Finite(projection.m21) || !Finite(projection.m22) || !Finite(projection.m23) ||
                !Finite(projection.m30) || !Finite(projection.m31) || !Finite(projection.m32) || !Finite(projection.m33))
                throw new InvalidOperationException("Nonfinite eye projection");
            if (!(Math.Abs(p.X) <= Single.MaxValue && Math.Abs(p.Y) <= Single.MaxValue && Math.Abs(p.Z) <= Single.MaxValue))
                throw new InvalidOperationException("Invalid eye position");

            var previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            try
            {
                eye.CopyFrom(desktop);
                eye.enabled = false;
                eye.rect = new Rect(0, 0, 1, 1);
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.allowHDR = false;
                eye.allowMSAA = false;
                eye.targetTexture = target;
                eyeTransform.position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                eyeTransform.rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                eye.ResetWorldToCameraMatrix();
                eye.projectionMatrix = projection;
                eye.ResetCullingMatrix();
                drawEye = eye;
                drawTarget = target;
                drawProjection = projection;
                drawView = eye.worldToCameraMatrix;
                drawCulling = eye.cullingMatrix;
                drawMask = eye.cullingMask;
                drawClear = eye.backgroundColor;
                drawBefore = 0;
                drawAfter = 0;
                Camera.onPreRender += onPreRender;
                Camera.onPostRender += onPostRender;
                try
                {
                    eye.Render();
                    if (drawBefore != 1 || drawAfter != 1 || !DrawUnchanged())
                        throw new InvalidOperationException("Eye render or camera state changed");
                }
                finally
                {
                    Camera.onPreRender -= onPreRender;
                    Camera.onPostRender -= onPostRender;
                    drawEye = null;
                    drawTarget = null;
                }
            }
            finally
            {
                try { if (eye) { eye.enabled = false; eye.targetTexture = null; } }
                finally { Restore(previous, write); }
            }
        }

        static void Present(RenderTexture target)
        {
            var previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = target.sRGB;
                Graphics.Blit(target, null, Vector2.one, Vector2.zero);
            }
            finally { Restore(previous, write); }
        }

        static void Restore(RenderTexture target, bool write)
        {
            try { RenderTexture.active = target; }
            finally { GL.sRGBWrite = write; }
        }

        void Reset()
        {
            history.Reset();
            token = 0;
            for (int i = 0; i < eyes.Length; i++)
            {
                if (eyes[i]) UnityEngine.Object.Destroy(eyes[i].gameObject);
                if (targets[i])
                {
                    targets[i].Release();
                    UnityEngine.Object.Destroy(targets[i]);
                }
                eyes[i] = null;
                eyeTransforms[i] = null;
                targets[i] = null;
                resources[i] = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (Thread.CurrentThread != issuer || busy) throw new InvalidOperationException("Stereo owner is unavailable");
            if (disposed) return;
            disposed = true;
            try { Reset(); }
            finally { selection.Dispose(); }
        }
    }
}
