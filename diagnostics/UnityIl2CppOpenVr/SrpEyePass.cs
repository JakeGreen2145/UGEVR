using System;
using UnityEngine;
using UnityEngine.Rendering;

public interface IAuthoredEyeSettings
{
    string Pipeline { get; }
    void Configure(Camera camera, Color clear);
}

public sealed class SrpEyePass
{
    readonly RenderPipelineAsset pipeline;
    Camera pending;
    RenderTexture target;
    Matrix4x4 projection, view;
    int frame, state;
    bool mismatch;

    internal static string Identify() { return Identify(GraphicsSettings.currentRenderPipeline); }

    public static string Identify(RenderPipelineAsset asset)
    {
        if (asset == null) return "Built-in";
        var type = asset.GetType();
        if (type.FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset" &&
            type.Assembly.GetName().Name == "Unity.RenderPipelines.Universal.Runtime") return "URP";
        if (type.FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset" &&
            type.Assembly.GetName().Name == "Unity.RenderPipelines.HighDefinition.Runtime") return "HDRP";
        throw new InvalidOperationException("Unexpected SRP type or assembly");
    }

    internal SrpEyePass(string expected)
    {
        if (expected == "Built-in" || Identify() != expected) throw new InvalidOperationException("Unexpected SRP");
        pipeline = GraphicsSettings.currentRenderPipeline;
    }

    void Observe(Camera camera, int expected)
    {
        if (state != expected || !ReferenceEquals(pending, camera) || !Matches()) mismatch = true;
        else state++;
    }

    void Begin(ScriptableRenderContext context, Camera camera) { Observe(camera, 0); }
    void End(ScriptableRenderContext context, Camera camera) { Observe(camera, 1); }

    bool Matches()
    {
        return pending != null && !pending.enabled && target != null && ReferenceEquals(pending.targetTexture, target) &&
            ReferenceEquals(GraphicsSettings.currentRenderPipeline, pipeline) && Time.frameCount == frame &&
            pending.worldToCameraMatrix.Equals(view) && pending.projectionMatrix.Equals(projection);
    }

    internal void Render(Camera camera)
    {
        if (pending != null || camera == null || camera.enabled || camera.targetTexture == null ||
            !ReferenceEquals(GraphicsSettings.currentRenderPipeline, pipeline))
            throw new InvalidOperationException("Invalid private SRP eye");
        pending = camera;
        target = camera.targetTexture;
        projection = camera.projectionMatrix;
        view = camera.worldToCameraMatrix;
        frame = Time.frameCount;
        state = 0;
        mismatch = false;
        try {
            RenderPipelineManager.beginCameraRendering += Begin;
            try {
                RenderPipelineManager.endCameraRendering += End;
                try { camera.Render(); }
                finally { RenderPipelineManager.endCameraRendering -= End; }
            } finally { RenderPipelineManager.beginCameraRendering -= Begin; }
            if (mismatch || state != 2 || !Matches())
                throw new InvalidOperationException("SRP eye callbacks were missing or changed");
        } finally {
            pending = null;
            target = null;
        }
    }
}
