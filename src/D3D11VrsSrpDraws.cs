using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // URP/HDRP 7 ignore Built-in CameraEvent buffers. Insert both events in
    // the same scriptable context as each eligible DrawRenderers command.
    internal sealed class D3D11VrsSrpDraws : ID3D11VrsSrpDraws
    {
        const string Owner = "dev.codex.unityvrinjector.vrs.d3d11";
        readonly Harmony harmony = new Harmony(Owner);
        readonly D3D11VrsRenderGraphDraws renderGraph;
        [ThreadStatic] static D3D11VrsSrpDraws active;
        readonly ShaderTagId[] opaque = D3D11VrsRenderGraphDraws.BuildOpaqueTags();
        Camera expectedCamera;
        Camera ignoredSiblingCamera;
        RenderTexture target;
        CommandBuffer begin, end;
        int matchDepth, nestedOtherDepth;
        bool matching, inside;

        internal D3D11VrsSrpDraws()
        {
            try
            {
                int count = 0;
                foreach (var method in typeof(ScriptableRenderContext).GetMethods())
                {
                    if (method.Name != "DrawRenderers") continue;
                    var p = method.GetParameters();
                    if (p.Length < 3 || p[1].ParameterType != typeof(DrawingSettings).MakeByRefType() ||
                        p[2].ParameterType != typeof(FilteringSettings).MakeByRefType()) continue;
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(D3D11VrsSrpDraws), "Before"),
                        finalizer: new HarmonyMethod(typeof(D3D11VrsSrpDraws), "After"));
                    ++count;
                }
                renderGraph = D3D11VrsRenderGraphDraws.TryCreate();
                if (count == 0 && renderGraph == null)
                    throw new NotSupportedException("No compatible SRP DrawRenderers or RenderGraph DrawRendererList.");
                RenderPipelineManager.beginCameraRendering += CameraBegin;
                RenderPipelineManager.endCameraRendering += CameraEnd;
            }
            catch { Dispose(); throw; }
        }

        public void Begin(Camera scene, RenderTexture eye, CommandBuffer enable, CommandBuffer restore, IntPtr callback, int ticket,
            Camera ignoredSibling = null, bool alreadyBegun = false)
        {
            expectedCamera = scene;
            ignoredSiblingCamera = ignoredSibling;
            target = eye;
            begin = enable;
            end = restore;
            matchDepth = alreadyBegun ? 1 : 0;
            nestedOtherDepth = 0;
            matching = alreadyBegun;
            inside = false;
            active = this;
            if (renderGraph != null)
            {
                renderGraph.Begin(scene, enable, restore, callback, ticket);
                if (alreadyBegun) renderGraph.SetMatching(true);
            }
        }
        public void End()
        {
            if (renderGraph != null) renderGraph.End();
            active = null;
            expectedCamera = null;
            ignoredSiblingCamera = null;
            target = null;
            matchDepth = nestedOtherDepth = 0;
            matching = inside = false;
        }
        void CameraBegin(ScriptableRenderContext context, Camera camera)
        {
            if (active != this)
            {
                matching = false;
                return;
            }
            if (ignoredSiblingCamera != null && ReferenceEquals(camera, ignoredSiblingCamera))
                return;
            if (ReferenceEquals(camera, expectedCamera) && camera != null && camera.targetTexture == target)
            {
                ++matchDepth;
                matching = nestedOtherDepth == 0;
            }
            else if (matchDepth > 0)
            {
                ++nestedOtherDepth;
                matching = false;
            }
            else
            {
                matching = false;
            }
            if (renderGraph != null) renderGraph.SetMatching(matching);
        }
        void CameraEnd(ScriptableRenderContext context, Camera camera)
        {
            if (nestedOtherDepth > 0 && !ReferenceEquals(camera, expectedCamera))
            {
                --nestedOtherDepth;
                matching = active == this && matchDepth > 0 && nestedOtherDepth == 0;
            }
            else if (ReferenceEquals(camera, expectedCamera) && matchDepth > 0)
            {
                --matchDepth;
                matching = active == this && matchDepth > 0 && nestedOtherDepth == 0;
            }
            else
            {
                matching = false;
            }
            if (renderGraph != null) renderGraph.SetMatching(matching);
        }

        static void Before(ref ScriptableRenderContext __instance, ref DrawingSettings __1,
            ref FilteringSettings __2, out bool __state)
        {
            __state = false;
            var self = active;
            if (self == null || !self.matching || self.inside ||
                __2.renderQueueRange.upperBound > RenderQueueRange.opaque.upperBound) return;
            // URP can put SRPDefaultUnlit first. Exclude depth, velocity,
            // shadow and UI-only draws even when their queues are opaque.
            for (int i = 0; i < DrawingSettings.maxShaderPasses; i++)
            {
                var tag = __1.GetShaderPassName(i);
                for (int j = 0; j < self.opaque.Length; ++j)
                    if (self.opaque[j].Equals(tag))
                    {
                        __instance.ExecuteCommandBuffer(self.begin);
                        __state = self.inside = true;
                        return;
                    }
            }
        }
        static void After(ref ScriptableRenderContext __instance, bool __state)
        {
            if (!__state || active == null) return;
            active.inside = false;
            __instance.ExecuteCommandBuffer(active.end);
        }

        public void Dispose()
        {
            End();
            if (renderGraph != null) renderGraph.Dispose();
            RenderPipelineManager.beginCameraRendering -= CameraBegin;
            RenderPipelineManager.endCameraRendering -= CameraEnd;
            foreach (var method in typeof(ScriptableRenderContext).GetMethods())
                if (method.Name == "DrawRenderers") harmony.Unpatch(method, HarmonyPatchType.All, Owner);
        }
    }
}
