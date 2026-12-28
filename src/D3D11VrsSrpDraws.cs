using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // URP/HDRP 7 ignore Built-in CameraEvent buffers. Insert both events in
    // the same scriptable context as each eligible DrawRenderers command.
    internal sealed class D3D11VrsSrpDraws : IDisposable
    {
        const string Owner = "dev.codex.unityvrinjector.vrs.d3d11";
        readonly Harmony harmony = new Harmony(Owner);
        [ThreadStatic] static D3D11VrsSrpDraws active;
        readonly ShaderTagId[] opaque = {
            new ShaderTagId("UniversalForward"), new ShaderTagId("LightweightForward"),
            new ShaderTagId("Forward"), new ShaderTagId("ForwardOnly"), new ShaderTagId("GBuffer")
        };
        RenderTexture target;
        CommandBuffer begin, end;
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
                if (count == 0) throw new NotSupportedException("No compatible SRP DrawRenderers.");
                RenderPipelineManager.beginCameraRendering += CameraBegin;
                RenderPipelineManager.endCameraRendering += CameraEnd;
            }
            catch { Dispose(); throw; }
        }

        internal void Begin(RenderTexture eye, CommandBuffer enable, CommandBuffer restore)
        {
            target = eye;
            begin = enable;
            end = restore;
            active = this;
        }
        internal void End()
        {
            active = null;
            target = null;
            matching = inside = false;
        }
        void CameraBegin(ScriptableRenderContext context, Camera camera)
        {
            matching = active == this && camera && camera.targetTexture == target;
        }
        void CameraEnd(ScriptableRenderContext context, Camera camera) { matching = false; }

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
            RenderPipelineManager.beginCameraRendering -= CameraBegin;
            RenderPipelineManager.endCameraRendering -= CameraEnd;
            foreach (var method in typeof(ScriptableRenderContext).GetMethods())
                if (method.Name == "DrawRenderers") harmony.Unpatch(method, HarmonyPatchType.All, Owner);
        }
    }
}
