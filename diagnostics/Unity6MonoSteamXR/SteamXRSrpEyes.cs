using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;

internal sealed class SteamXRSrpEyes : IDisposable
{
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int UnlitColorId = Shader.PropertyToID("_UnlitColor");
    readonly RenderPipelineAsset pipeline;
    readonly Camera[] cameras = new Camera[2];
    readonly RenderTexture[] eyes = new RenderTexture[2];
    readonly RenderPipeline.StandardRequest[] requests = new RenderPipeline.StandardRequest[2];
    readonly GameObject[] cues = new GameObject[3];
    readonly Material[] colors = new Material[3];
    readonly Action<ScriptableRenderContext, Camera> onBegin, onEnd;
    Camera observing;
    int observed;
    ScriptableRenderContext observedContext;
    bool changed;
    const int Layer = 29;
    const float Near = .05f, Far = 20f;

    internal SteamXRSrpEyes(RenderPipelineAsset pipeline, Material marker)
    {
        if (!pipeline || !marker || !marker.shader || !marker.shader.isSupported)
            throw new InvalidOperationException("Missing authored SRP or material");
        this.pipeline = pipeline;
        onBegin = Begin;
        onEnd = End;
        for (int i = 0; i < 2; ++i)
        {
            requests[i] = new RenderPipeline.StandardRequest();
            cameras[i] = new GameObject("SteamXR private eye " + i).AddComponent<Camera>();
            cameras[i].enabled = false;
            cameras[i].cullingMask = 1 << Layer;
            cameras[i].clearFlags = CameraClearFlags.SolidColor;
            cameras[i].stereoTargetEye = StereoTargetEyeMask.None;
            cameras[i].nearClipPlane = Near;
            cameras[i].farClipPlane = Far;
            cameras[i].allowHDR = false;
            cameras[i].allowMSAA = false;
        }
        for (int i = 0; i < cues.Length; ++i)
        {
            cues[i] = GameObject.CreatePrimitive(PrimitiveType.Quad);
            cues[i].name = "SteamXR private cue " + i;
            cues[i].layer = Layer;
            cues[i].transform.localScale = Vector3.one * (i == 2 ? .09f : i == 1 ? .16f : .055f);
            colors[i] = new Material(marker);
            cues[i].GetComponent<MeshRenderer>().sharedMaterial = colors[i];
            var collider = cues[i].GetComponent<Collider>();
            if (collider) UnityEngine.Object.Destroy(collider);
        }
        SetColor(colors[0], Color.magenta);
        SetColor(colors[1], Color.cyan);
    }

    void Begin(ScriptableRenderContext context, Camera camera)
    {
        if (camera != observing) return;
        if (observed != 0) changed = true;
        observedContext = context;
        ++observed;
    }

    void End(ScriptableRenderContext context, Camera camera)
    {
        if (camera != observing) return;
        if (observed != 1 || !context.Equals(observedContext)) changed = true;
        ++observed;
    }

    internal void Render(Scheduler.XRStatus frame, int format, Vector3 xrOrigin, bool green,
                         out Scheduler.Texture left, out Scheduler.Texture right)
    {
        if (GraphicsSettings.currentRenderPipeline != pipeline)
            throw new InvalidOperationException("Authored SRP changed");
        var typed = Format(format);
        xrOrigin.z = -xrOrigin.z;
        cues[0].transform.position = xrOrigin + new Vector3(0, .13f, .6f);
        cues[1].transform.position = xrOrigin + new Vector3(0, -.52f, 2.4f);
        SetColor(colors[2], green ? Color.green : Color.red);
        RenderEye(0, frame.Left, frame.Width, frame.Height, typed);
        RenderEye(1, frame.Right, frame.Width, frame.Height, typed);
        var leftResource = eyes[0].GetNativeTexturePtr();
        var rightResource = eyes[1].GetNativeTexturePtr();
        if (leftResource == IntPtr.Zero || rightResource == IntPtr.Zero || leftResource == rightResource)
            throw new InvalidOperationException("Expected distinct original eye resources");
        left = new Scheduler.Texture(leftResource, Scheduler.State.RenderTarget);
        right = new Scheduler.Texture(rightResource, Scheduler.State.RenderTarget);
    }

    void RenderEye(int index, Scheduler.XRView eye, uint width, uint height, GraphicsFormat format)
    {
        if (width < 128 || width > 2048 || height < 128 || height > 2048)
            throw new InvalidOperationException("Unsupported SteamXR eye extent");
        if (!eyes[index])
        {
            var desc = new RenderTextureDescriptor((int)width, (int)height) {
                graphicsFormat = format, depthBufferBits = 24, msaaSamples = 1,
                useMipMap = false, autoGenerateMips = false
            };
            eyes[index] = new RenderTexture(desc);
            if (!eyes[index].Create()) throw new InvalidOperationException("SRP eye allocation failed");
        }
        var eyeTarget = eyes[index];
        if (eyeTarget.width != width || eyeTarget.height != height || eyeTarget.graphicsFormat != format ||
            eyeTarget.antiAliasing != 1 || !eyeTarget.IsCreated())
            throw new InvalidOperationException("Negotiated SRP eye allocation changed");
        var camera = cameras[index];
        camera.transform.SetPositionAndRotation(new Vector3(eye.X, eye.Y, -eye.Z),
            new Quaternion(-eye.Qx, -eye.Qy, eye.Qz, eye.Qw));
        camera.projectionMatrix = Matrix4x4.Frustum(Mathf.Tan(eye.Left) * Near, Mathf.Tan(eye.Right) * Near,
            Mathf.Tan(eye.Down) * Near, Mathf.Tan(eye.Up) * Near, Near, Far);
        camera.backgroundColor = index == 0 ? new Color(.30f, .10f, .08f) : new Color(.08f, .10f, .30f);
        cues[2].transform.SetPositionAndRotation(camera.transform.TransformPoint(new Vector3(0, .23f, .65f)),
            camera.transform.rotation);
        var original = camera.targetTexture;
        var request = requests[index];
        request.destination = eyeTarget;
        if (!RenderPipeline.SupportsRenderRequest(camera, request))
            throw new InvalidOperationException("SRP rejected explicit eye request");
        changed = false;
        observed = 0;
        observing = camera;
        RenderPipelineManager.beginCameraRendering += onBegin;
        RenderPipelineManager.endCameraRendering += onEnd;
        try { RenderPipeline.SubmitRenderRequest(camera, request); }
        finally
        {
            RenderPipelineManager.endCameraRendering -= onEnd;
            RenderPipelineManager.beginCameraRendering -= onBegin;
            observing = null;
        }
        if (changed || observed != 2 || camera.targetTexture != original)
            throw new InvalidOperationException("SRP eye callback or camera restoration mismatch");
    }

    static void SetColor(Material material, Color color)
    {
        if (material.HasProperty(BaseColorId)) material.SetColor(BaseColorId, color);
        if (material.HasProperty(UnlitColorId)) material.SetColor(UnlitColorId, color);
    }

    static GraphicsFormat Format(int format)
    {
        switch (format)
        {
            case 28: return GraphicsFormat.R8G8B8A8_UNorm;
            case 29: return GraphicsFormat.R8G8B8A8_SRGB;
            case 87: return GraphicsFormat.B8G8R8A8_UNorm;
            case 91: return GraphicsFormat.B8G8R8A8_SRGB;
            default: throw new InvalidOperationException("Unknown SteamXR eye format");
        }
    }

    public void Dispose()
    {
        foreach (var camera in cameras) if (camera) UnityEngine.Object.Destroy(camera.gameObject);
        foreach (var cue in cues) if (cue) UnityEngine.Object.Destroy(cue);
        foreach (var color in colors) if (color) UnityEngine.Object.Destroy(color);
        foreach (var eye in eyes) if (eye) { eye.Release(); UnityEngine.Object.Destroy(eye); }
    }
}
