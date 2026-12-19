using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Synchronous diagnostic readback. Both eyes are provisional until the complete pair passes.
    internal sealed class BuiltInMatchedDepth
    {
        internal sealed class Eye
        {
            internal int CameraId;
            internal Matrix4x4 Projection, View;
            internal float Near, Far;
            internal int CullingMask;
            internal CameraClearFlags ClearFlags;
            internal Color32[] Color;
            internal float[] DeviceDepth;
        }

        internal sealed class Pair
        {
            internal ulong Frame, Generation;
            internal int Width, Height, UnityFrame;
            internal bool Reversed;
            internal double UnitsPerMeter;
            internal Eye Left, Right;
        }

        readonly Material copyDepth;
        readonly Thread issuer = Thread.CurrentThread;
        ulong lastFrame, lastGeneration;
        bool busy;
        RenderTexture boundLeft, boundRight;
        IntPtr leftPointer, rightPointer;
        int width, height;

        internal BuiltInMatchedDepth(Material copyDepth)
        {
            if (!copyDepth || copyDepth.shader.name != "Hidden/UGEVR/MatchedDepth")
                throw new ArgumentException("Matched depth copy material required");
            this.copyDepth = copyDepth;
        }

        static IntPtr CheckCamera(Camera camera, RenderTexture color)
        {
            if (!camera || camera.enabled || camera.orthographic || camera.allowMSAA || camera.allowDynamicResolution ||
                camera.stereoTargetEye != StereoTargetEyeMask.None ||
                camera.actualRenderingPath != RenderingPath.Forward ||
                !camera.rect.Equals(new Rect(0, 0, 1, 1)) ||
                (camera.clearFlags != CameraClearFlags.SolidColor && camera.clearFlags != CameraClearFlags.Skybox) ||
                !color || !color.IsCreated() || color.dimension != TextureDimension.Tex2D ||
                color.antiAliasing != 1 || color.depth == 0 || color.format != RenderTextureFormat.ARGB32 ||
                color.sRGB || color.useMipMap || color.useDynamicScale)
                throw new InvalidOperationException("Unsupported Built-in eye camera or color target");
            var pointer = color.GetNativeTexturePtr();
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("Eye target has no resource");
            return pointer;
        }

        internal Pair Capture(Camera left, Camera right, ulong frame, ulong generation, double unitsPerMeter)
        {
            if (Thread.CurrentThread != issuer || busy)
                throw new InvalidOperationException("Wrong color/depth capture owner");
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                GraphicsSettings.currentRenderPipeline != null || !copyDepth || !copyDepth.shader.isSupported ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat) ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
                throw new InvalidOperationException("Built-in D3D11 float depth readback unavailable");

            MatchedDepth.CheckFrame(frame, generation, lastFrame, lastGeneration);
            if (!left || !right || left == right) throw new ArgumentException("Two dedicated eye cameras required");
            var l = left.targetTexture;
            var r = right.targetTexture;
            var lp = CheckCamera(left, l);
            var rp = CheckCamera(right, r);
            if (lp == rp || l.width != r.width || l.height != r.height)
                throw new InvalidOperationException("Eye targets must be distinct and have matching extents");
            if (generation == lastGeneration &&
                (l != boundLeft || r != boundRight || lp != leftPointer || rp != rightPointer ||
                 l.width != width || l.height != height))
                throw new InvalidOperationException("Eye resources changed without a new generation");

            bool reversed = SystemInfo.usesReversedZBuffer;
            MatchedDepth.Meters(0, left.nearClipPlane, left.farClipPlane, reversed, unitsPerMeter);
            MatchedDepth.Meters(0, right.nearClipPlane, right.farClipPlane, reversed, unitsPerMeter);
            // Snapshot both views before either camera can invoke a render callback.
            var le = Snapshot(left);
            var re = Snapshot(right);
            var pair = new Pair { Frame = frame, Generation = generation, Width = l.width, Height = l.height,
                UnityFrame = Time.frameCount, Reversed = reversed, UnitsPerMeter = unitsPerMeter, Left = le, Right = re };

            busy = true;
            try
            {
                ReadEye(left, l, lp, pair, le);
                ReadEye(right, r, rp, pair, re);
                CheckEye(left, l, lp, pair, le);
                CheckEye(right, r, rp, pair, re);
                lastFrame = frame;
                lastGeneration = generation;
                boundLeft = l;
                boundRight = r;
                leftPointer = lp;
                rightPointer = rp;
                width = pair.Width;
                height = pair.Height;
                return pair;
            }
            finally { busy = false; }
        }

        static Eye Snapshot(Camera camera)
        {
            var projection = camera.projectionMatrix;
            var canonical = Matrix4x4.Perspective(camera.fieldOfView, 1, camera.nearClipPlane, camera.farClipPlane);
            for (int i = 0; i < 16; ++i)
                if (Single.IsNaN(projection[i]) || Single.IsInfinity(projection[i]))
                    throw new InvalidOperationException("Nonfinite eye projection");
            if (!(projection[0, 0] > 0 && projection[1, 1] > 0) ||
                projection[2, 0] != 0 || projection[2, 1] != 0 ||
                Math.Abs(projection[2, 2] - canonical[2, 2]) > 0.00001f ||
                Math.Abs(projection[2, 3] - canonical[2, 3]) > 0.00001f ||
                projection[3, 0] != 0 || projection[3, 1] != 0 ||
                projection[3, 2] != -1 || projection[3, 3] != 0)
                throw new InvalidOperationException("Unsupported eye depth projection");
            return new Eye { CameraId = camera.GetInstanceID(), Projection = projection,
                View = camera.worldToCameraMatrix, Near = camera.nearClipPlane, Far = camera.farClipPlane,
                CullingMask = camera.cullingMask, ClearFlags = camera.clearFlags };
        }

        static void CheckEye(Camera camera, RenderTexture color, IntPtr pointer, Pair pair, Eye eye)
        {
            if (CheckCamera(camera, color) != pointer || camera.targetTexture != color ||
                color.width != pair.Width || color.height != pair.Height || Time.frameCount != pair.UnityFrame ||
                camera.nearClipPlane != eye.Near || camera.farClipPlane != eye.Far ||
                camera.cullingMask != eye.CullingMask || camera.clearFlags != eye.ClearFlags ||
                !camera.projectionMatrix.Equals(eye.Projection) || !camera.worldToCameraMatrix.Equals(eye.View))
                throw new InvalidOperationException("Eye camera, frame or resource changed during capture");
        }

        void ReadEye(Camera camera, RenderTexture color, IntPtr pointer, Pair pair, Eye eye)
        {
            CheckEye(camera, color, pointer, pair, eye);
            var previousActive = RenderTexture.active;
            var previousMode = camera.depthTextureMode;
            var installedMode = previousMode | DepthTextureMode.Depth;
            var depth = new RenderTexture(pair.Width, pair.Height, 0, RenderTextureFormat.RFloat,
                                          RenderTextureReadWrite.Linear);
            Texture2D colorPixels = null, depthPixels = null;
            var command = new CommandBuffer { name = "UGEVR matched depth copy" };
            const CameraEvent copyEvent = CameraEvent.AfterDepthTexture;
            int preRenders = 0, postRenders = 0;
            Camera.CameraCallback pre = c => {
                if (c != camera) return;
                CheckEye(c, color, pointer, pair, eye);
                ++preRenders;
            };
            Camera.CameraCallback post = c => {
                if (c != camera) return;
                CheckEye(c, color, pointer, pair, eye);
                ++postRenders;
            };
            try
            {
                if (!depth.Create()) throw new InvalidOperationException("Cannot allocate depth readback target");
                RenderTexture.active = depth;
                GL.Clear(false, true, new Color(-1, 0, 0, 0));
                RenderTexture.active = previousActive;
                command.SetRenderTarget(depth);
                command.SetViewport(new Rect(0, 0, pair.Width, pair.Height));
                var properties = new MaterialPropertyBlock();
                properties.SetVector("_UGEVRDepthExtent", new Vector4(pair.Width, pair.Height, 0, 0));
                command.DrawProcedural(Matrix4x4.identity, copyDepth, 0, MeshTopology.Triangles, 3, 1, properties);
                command.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                camera.depthTextureMode = installedMode;
                camera.AddCommandBuffer(copyEvent, command);
                Camera.onPreRender += pre;
                Camera.onPostRender += post;
                camera.Render();
                CheckEye(camera, color, pointer, pair, eye);
                if (preRenders != 1 || postRenders != 1)
                    throw new InvalidOperationException("Expected one complete eye render");

                var rect = new Rect(0, 0, pair.Width, pair.Height);
                colorPixels = new Texture2D(pair.Width, pair.Height, TextureFormat.RGBA32, false, true);
                depthPixels = new Texture2D(pair.Width, pair.Height, TextureFormat.RFloat, false, true);
                RenderTexture.active = color;
                colorPixels.ReadPixels(rect, 0, 0, false);
                eye.Color = colorPixels.GetPixels32();
                RenderTexture.active = depth;
                depthPixels.ReadPixels(rect, 0, 0, false);
                byte[] bytes = depthPixels.GetRawTextureData();
                eye.DeviceDepth = new float[checked(pair.Width * pair.Height)];
                Buffer.BlockCopy(bytes, 0, eye.DeviceDepth, 0, checked(eye.DeviceDepth.Length * sizeof(float)));
                foreach (float sample in eye.DeviceDepth)
                    if (!(sample >= 0 && sample <= 1))
                        throw new InvalidOperationException("Depth pass did not produce valid device depth");
            }
            finally
            {
                Camera.onPreRender -= pre;
                Camera.onPostRender -= post;
                if (camera)
                {
                    camera.RemoveCommandBuffer(copyEvent, command);
                    if (camera.depthTextureMode == installedMode) camera.depthTextureMode = previousMode;
                }
                RenderTexture.active = previousActive;
                command.Release();
                depth.Release();
                UnityEngine.Object.Destroy(depth);
                if (colorPixels) UnityEngine.Object.Destroy(colorPixels);
                if (depthPixels) UnityEngine.Object.Destroy(depthPixels);
            }
        }
    }
}
