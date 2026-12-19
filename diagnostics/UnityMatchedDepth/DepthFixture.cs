using System;
using UnityEngine;
using UnityEngine.Rendering;
using Ugevr;

public sealed class DepthFixture : MonoBehaviour
{
    public Shader copyShader, chartShader;

    void Start()
    {
        try
        {
            Require(Application.unityVersion == "2019.4.31f1", "unexpected Unity player version");
            var api = SystemInfo.graphicsDeviceType;
            var vendor = SystemInfo.graphicsDeviceVendorID;
            var device = SystemInfo.graphicsDeviceID;
            var renderer = SystemInfo.graphicsDeviceName;
            Require(api == GraphicsDeviceType.Direct3D11 && vendor == 0x1414 && device == 0x008c &&
                    renderer == "Microsoft Basic Render Driver", "D3D11 WARP device required");
            Debug.Log(String.Format("MATCHED_DEPTH_DEVICE api={0} vendor={1:x4} device={2:x4} renderer={3}",
                api, vendor, device, renderer));
            var material = new Material(copyShader);
            var capture = new BuiltInMatchedDepth(material);
            Camera left = Eye(-0.15f), right = Eye(0.15f);
            Chart(new Vector3(0.8f, 0.8f, 3), 1.2f, Color.red);
            Chart(new Vector3(-1.5f, -1.5f, 6), 2.4f, Color.green);
            Chart(new Vector3(-0.25f, 0.25f, 0.3f), 0.3f, Color.blue);
            Chart(new Vector3(4, -4, 14), 3, Color.blue);
            Targets(left, right, 96, 72);
            Check(capture.Capture(left, right, 1, 1, 2), left, right, 1, 1, 2, 96, 72);
            Refuse(() => capture.Capture(left, right, 1, 1, 2), "Stale");
            Targets(left, right, 112, 80);
            Refuse(() => capture.Capture(left, right, 2, 1, 2), "generation");
            Check(capture.Capture(left, right, 2, 2, 4), left, right, 2, 2, 4, 112, 80);
            Refuse(() => capture.Capture(left, right, 3, 1, 4), "Stale");

            // Change the other eye from a render callback. The first eye must
            // be discarded, the copy removed, and the same identity retryable.
            Matrix4x4 projection = right.projectionMatrix;
            var active = RenderTexture.active;
            Camera.CameraCallback change = camera => {
                if (camera == left) right.projectionMatrix = Matrix4x4.identity;
            };
            Camera.onPostRender += change;
            try { Refuse(() => capture.Capture(left, right, 3, 2, 4), "changed"); }
            finally
            {
                Camera.onPostRender -= change;
                right.projectionMatrix = projection;
            }
            Require(RenderTexture.active == active && left.depthTextureMode == DepthTextureMode.None &&
                    right.depthTextureMode == DepthTextureMode.None && left.commandBufferCount == 0 &&
                    right.commandBufferCount == 0, "failure cleanup");
            Check(capture.Capture(left, right, 3, 2, 4), left, right, 3, 2, 4, 112, 80);
            Require(left.GetComponent<DepthFixtureEffect>().Calls == 4 &&
                    right.GetComponent<DepthFixtureEffect>().Calls == 3, "image effect execution");
            Debug.Log("MATCHED_DEPTH_PASS pairs=3 resize=1 stale=3 failureRetry=1 effects=7");
            Application.Quit(0);
        }
        catch (Exception exception)
        {
            Debug.LogError("MATCHED_DEPTH_FAIL " + exception);
            Application.Quit(1);
        }
    }

    static Camera Eye(float x)
    {
        var obj = new GameObject("Controlled depth eye");
        obj.transform.position = new Vector3(x, 0, 0);
        var camera = obj.AddComponent<Camera>();
        camera.enabled = false;
        camera.allowMSAA = false;
        camera.stereoTargetEye = StereoTargetEyeMask.None;
        camera.renderingPath = RenderingPath.Forward;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        camera.nearClipPlane = 0.5f;
        camera.farClipPlane = 12;
        camera.projectionMatrix = Matrix4x4.Frustum(-0.5f + x / 4, 0.5f + x / 4, -0.5f, 0.5f, 0.5f, 12);
        obj.AddComponent<DepthFixtureEffect>();
        return camera;
    }

    static void Targets(Camera left, Camera right, int width, int height)
    {
        foreach (var eye in new[] { left, right })
        {
            var old = eye.targetTexture;
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Require(target.Create(), "fixture target allocation");
            eye.targetTexture = target;
            if (old) { old.Release(); Destroy(old); }
        }
    }

    void Chart(Vector3 center, float size, Color color)
    {
        var obj = GameObject.CreatePrimitive(PrimitiveType.Quad);
        obj.transform.position = center;
        obj.transform.localScale = new Vector3(size, size, 1);
        var material = new Material(chartShader) { color = color };
        obj.GetComponent<Renderer>().sharedMaterial = material;
    }

    static void Check(BuiltInMatchedDepth.Pair pair, Camera left, Camera right,
                      ulong frame, ulong generation, double scale, int width, int height)
    {
        Require(pair.Frame == frame && pair.Generation == generation && pair.UnitsPerMeter == scale &&
                pair.Width == width && pair.Height == height && pair.UnityFrame == Time.frameCount,
                "pair metadata mismatch");
        Require(pair.Reversed, "expected D3D11 reversed Z");
        CheckEye(pair, pair.Left, left, 0.8, 3, true);
        CheckEye(pair, pair.Left, left, -1.5, 6, false);
        CheckEye(pair, pair.Right, right, 0.8, 3, true);
        CheckEye(pair, pair.Right, right, -1.5, 6, false);
        foreach (var eye in new[] { pair.Left, pair.Right })
        {
            Require(eye.Color.Length == pair.Width * pair.Height && eye.DeviceDepth.Length == eye.Color.Length,
                    "color/depth extent");
            Require(eye.Color[0].r == 0 && eye.Color[0].g == 0 && eye.Color[0].b == 0 &&
                    Math.Abs(eye.DeviceDepth[0]) < 0.00001, "far clear");
            foreach (var pixel in eye.Color) Require(pixel.b < 10, "near/far clipped geometry");
        }
    }

    static void CheckEye(BuiltInMatchedDepth.Pair pair, BuiltInMatchedDepth.Eye eye, Camera camera,
                         double center, double z, bool red)
    {
        Require(eye.CameraId == camera.GetInstanceID() && eye.Near == 0.5f && eye.Far == 12 &&
                eye.Projection.Equals(camera.projectionMatrix) && eye.View.Equals(camera.worldToCameraMatrix),
                "camera identity");
        // Intersect each pixel's analytic frustum ray with the known chart plane.
        // Verify the interior and exterior independently of Unity projection APIs.
        double cameraX = camera.transform.position.x;
        int inside = 0;
        for (int y = 0; y < pair.Height; ++y)
        for (int x = 0; x < pair.Width; ++x)
        {
            double wx = cameraX + ((x + 0.5) / pair.Width - 0.5 + cameraX / 4) * z / 0.5;
            double wy = ((y + 0.5) / pair.Height - 0.5) * z / 0.5;
            double edge = Math.Max(Math.Abs(wx - center), Math.Abs(wy - center));
            int index = y * pair.Width + x;
            bool chartColor = (red ? eye.Color[index].r : eye.Color[index].g) > 240;
            double half = red ? 0.6 : 1.2;
            double tolerance = z / 0.5 / Math.Min(pair.Width, pair.Height);
            if (edge > half + tolerance) Require(!chartColor, "unexpected chart color");
            if (edge >= half - tolerance) continue;
            ++inside;
            Require(chartColor, "chart location or orientation mismatch");
            double expectedRaw = 0.5 * (12 - z) / (z * (12 - 0.5));
            Require(Math.Abs(eye.DeviceDepth[index] - expectedRaw) < 0.0001, "raw reversed-Z geometry mismatch");
            double metric = MatchedDepth.Meters(eye.DeviceDepth[index], eye.Near, eye.Far, pair.Reversed, pair.UnitsPerMeter);
            Require(Math.Abs(metric - z / pair.UnitsPerMeter) < 0.002, "metric geometry mismatch");
        }
        Require(inside > 100, "insufficient chart samples");
    }

    static void Refuse(Action action, string expected)
    {
        try { action(); }
        catch (InvalidOperationException error)
        {
            Require(error.Message.Contains(expected), error.Message);
            return;
        }
        throw new Exception("Expected rejection: " + expected);
    }

    static void Require(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }
}
