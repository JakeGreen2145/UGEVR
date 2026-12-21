#if UGEVR_DIRECT_SRP
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

internal sealed class DirectSrpEyes
{
    const string Plugin = "UgevrDirectSimulator.dll";
    const int Layer = 31;
    const float Near = 0.05f, Far = 10f;

    [StructLayout(LayoutKind.Sequential)]
    struct Frame
    {
        internal ulong Generation, Number;
        internal long DisplayTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Eye
    {
        internal Quaternion Rotation;
        internal Vector3 Position;
        internal float Left, Right, Up, Down;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Prediction
    {
        internal Frame Frame;
        internal uint Width, Height;
        internal Eye Left, Right;
    }

    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectEnableSrp();
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectReadPrediction(out Prediction prediction);
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectQueueSrpPair(ref Frame frame, IntPtr left, IntPtr right);
    [DllImport(Plugin, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool UgevrDirectAbortSrpPrediction();

    readonly SrpEyePass pass;
    readonly IAuthoredEyeSettings settings;
    readonly Camera[] cameras = new Camera[2];
    readonly RenderTexture[] targets = new RenderTexture[2];
    readonly Transform[] markers = new Transform[2];
    readonly string pipeline;
    readonly Vector3[] points = new Vector3[2];
    readonly bool steamXR;
    readonly Transform hud;
    readonly Material hudMaterial;

    internal DirectSrpEyes(string pipeline, IAuthoredEyeSettings settings, Material prototype, bool steamXR = false)
    {
        Require(settings != null && settings.Pipeline == pipeline && prototype && prototype.shader.isSupported &&
            Marshal.SizeOf(typeof(Prediction)) == 120, "authored SRP settings and native ABI");
        this.pipeline = pipeline;
        this.steamXR = steamXR;
        this.settings = settings;
        pass = new SrpEyePass(pipeline);
        for (int index = 0; index < 2; ++index)
        {
            cameras[index] = new GameObject("Private Direct SRP eye " + index).AddComponent<Camera>();
            cameras[index].enabled = false;
            cameras[index].stereoTargetEye = StereoTargetEyeMask.None;
            cameras[index].cullingMask = 1 << Layer;
            cameras[index].clearFlags = CameraClearFlags.SolidColor;
            cameras[index].nearClipPlane = Near;
            cameras[index].farClipPlane = Far;
            cameras[index].allowHDR = false;
            cameras[index].allowMSAA = false;

            var marker = GameObject.CreatePrimitive(PrimitiveType.Quad);
            marker.layer = Layer;
            var material = new Material(prototype);
            material.SetColor(pipeline == "HDRP" ? "_UnlitColor" : "_BaseColor",
                index == 0 ? Color.magenta : Color.cyan);
            marker.GetComponent<MeshRenderer>().sharedMaterial = material;
            markers[index] = marker.transform;
        }
        if (steamXR)
        {
            var panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
            panel.layer = Layer;
            hud = panel.transform;
            hudMaterial = new Material(prototype);
            panel.GetComponent<MeshRenderer>().sharedMaterial = hudMaterial;
        }
        Require(UgevrDirectEnableSrp(), "native typed SRP mode");
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSteamXREyeFormat();

    ulong lastSteamFrame;

    GraphicsFormat EyeFormat()
    {
        if (!steamXR) return GraphicsFormat.B8G8R8A8_UNorm;
        switch (UgevrSteamXREyeFormat())
        {
            case 28: return GraphicsFormat.R8G8B8A8_UNorm;
            case 29: return GraphicsFormat.R8G8B8A8_SRGB;
            case 87: return GraphicsFormat.B8G8R8A8_UNorm;
            case 91: return GraphicsFormat.B8G8R8A8_SRGB;
            default: throw new InvalidOperationException("Unrecognized negotiated D3D11 eye format");
        }
    }

    internal bool Queue(uint generation, uint sequence)
    {
        Prediction prediction;
        try
        {
            Require(UgevrDirectReadPrediction(out prediction) && prediction.Frame.Generation == generation &&
                (steamXR ? prediction.Frame.Number > lastSteamFrame : prediction.Frame.Number == sequence) &&
                prediction.Frame.DisplayTime > 0 &&
                prediction.Width >= 128 && prediction.Width <= 2048 &&
                prediction.Height >= 128 && prediction.Height <= 2048, "exact native prediction");
            var center = (ToUnity(prediction.Left.Position) + ToUnity(prediction.Right.Position)) * 0.5f;
            if (steamXR)
            {
                DirectSimulatorEntry.SteamSample input;
                Require(DirectSimulatorEntry.UgevrSteamXRRead(out input), "frame-matched SRP input");
                center.x -= input.RelativeX;
                hudMaterial.SetColor(pipeline == "HDRP" ? "_UnlitColor" : "_BaseColor",
                    input.Recentered == 1 && input.Released == 1 ? Color.green : Color.red);
            }
            points[0] = center + new Vector3(0, 0.13f, 0.6f);
            points[1] = center + new Vector3(0, -0.52f, 2.4f);
            var format = EyeFormat();
            Render(prediction.Left, prediction, 0, format);
            Render(prediction.Right, prediction, 1, format);
            var left = targets[0].GetNativeTexturePtr();
            var right = targets[1].GetNativeTexturePtr();
            Require(left != IntPtr.Zero && right != IntPtr.Zero && left != right &&
                UgevrDirectQueueSrpPair(ref prediction.Frame, left, right), "exact render pair accepted");
            if (steamXR) lastSteamFrame = prediction.Frame.Number;
            return true;
        }
        catch (Exception error)
        {
            Debug.LogError("UGEVR_DIRECT_SIMULATOR SRP_ABORT " + error.Message);
            // Resolve the prediction with zero layers. The caller holds camera/RT
            // custody even after runtime drain because an eye may have queued work.
            Require(UgevrDirectAbortSrpPrediction(), "abort handoff");
            return false;
        }
    }

    void Render(Eye eye, Prediction prediction, int index, GraphicsFormat format)
    {
        var camera = cameras[index];
        if (!targets[index])
        {
            var desc = new RenderTextureDescriptor((int)prediction.Width, (int)prediction.Height)
            {
                graphicsFormat = format,
                depthBufferBits = 24,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            targets[index] = new RenderTexture(desc);
            Require(targets[index].Create(), "typed negotiated camera target");
        }
        var target = targets[index];
        Require(target.width == prediction.Width && target.height == prediction.Height &&
            target.graphicsFormat == format && target.antiAliasing == 1, "actual single-sample negotiated target");
        var rotation = eye.Rotation;
        camera.transform.SetPositionAndRotation(ToUnity(eye.Position),
            new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w));
        var frustum = Matrix4x4.Frustum(Mathf.Tan(eye.Left) * Near, Mathf.Tan(eye.Right) * Near,
            Mathf.Tan(eye.Down) * Near, Mathf.Tan(eye.Up) * Near, Near, Far);
        camera.projectionMatrix = frustum;
        var tag = unchecked((byte)(((prediction.Frame.Generation - 1) * 5 + prediction.Frame.Number) * 31));
        var clear = (Color)(index == 0 ? new Color32(255, tag, 32, 255) : new Color32(32, tag, 255, 255));
        camera.backgroundColor = clear;
        settings.Configure(camera, clear);
        for (int marker = 0; marker < 2; ++marker)
        {
            float distance = Vector3.Dot(points[marker] - camera.transform.position, camera.transform.forward);
            Require(distance > Near && distance < Far, "visible projected marker");
            float width = distance * (Mathf.Tan(eye.Right) - Mathf.Tan(eye.Left)) / 16;
            float height = distance * (Mathf.Tan(eye.Up) - Mathf.Tan(eye.Down)) / 16;
            markers[marker].SetPositionAndRotation(points[marker], camera.transform.rotation);
            markers[marker].localScale = new Vector3(width, height, 1);
        }
        if (steamXR)
        {
            hud.SetPositionAndRotation(camera.transform.position + camera.transform.forward +
                camera.transform.up * .35f, camera.transform.rotation);
            hud.localScale = new Vector3(.18f, .06f, 1);
        }
        try
        {
            Require(!camera.targetTexture && !camera.enabled, "private detached eye");
            camera.targetTexture = target;
            pass.Render(camera);
        }
        finally
        {
            camera.targetTexture = null;
            camera.ResetProjectionMatrix();
        }
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "UGEVR_DIRECT_SIMULATOR eye pipeline={0} generation={1} seq={2} display={3} eye={4} detached=yes",
            pipeline, prediction.Frame.Generation, prediction.Frame.Number, prediction.Frame.DisplayTime, index));
    }

    internal void Retire()
    {
        // Called only after native score, runtime EXITING and exact graph drain.
        for (int index = 0; index < targets.Length; ++index)
        {
            Require(!cameras[index].enabled && !cameras[index].targetTexture, "private camera restored");
            if (targets[index])
            {
                targets[index].Release();
                UnityEngine.Object.Destroy(targets[index]);
                targets[index] = null;
            }
        }
    }

    static Vector3 ToUnity(Vector3 value) { return new Vector3(value.x, value.y, -value.z); }

    static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }
}
#endif
