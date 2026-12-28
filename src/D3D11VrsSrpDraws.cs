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
        readonly D3D11VrsRenderGraphDraws.PassTags passes;
        Camera expectedCamera;
        Camera matchedCamera;
        Camera ignoredSiblingCamera;
        RenderTexture target;
        CommandBuffer begin, end;
        int matchDepth, nestedOtherDepth;
        bool matching;

        internal D3D11VrsSrpDraws(bool extended)
        {
            passes = new D3D11VrsRenderGraphDraws.PassTags(extended);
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
                renderGraph = D3D11VrsRenderGraphDraws.TryCreate(passes);
                if (count == 0 && renderGraph == null)
                    throw new NotSupportedException("No compatible SRP DrawRenderers or RenderGraph DrawRendererList.");
                RenderPipelineManager.beginCameraRendering += CameraBegin;
                RenderPipelineManager.endCameraRendering += CameraEnd;
            }
            catch { Dispose(); throw; }
        }

        public void Begin(Camera scene, RenderTexture eye, CommandBuffer enable, CommandBuffer restore, IntPtr callback, int ticket,
            Camera ignoredSibling = null, bool alreadyBegun = false, IntPtr data = default)
        {
            expectedCamera = scene;
            matchedCamera = scene;
            ignoredSiblingCamera = ignoredSibling;
            target = eye;
            begin = enable;
            end = restore;
            matchDepth = alreadyBegun ? 1 : 0;
            nestedOtherDepth = 0;
            matching = alreadyBegun;
            active = this;
            if (renderGraph != null)
            {
                renderGraph.Begin(scene, enable, restore, callback, ticket, data);
                if (alreadyBegun) renderGraph.SetMatching(true);
            }
        }
        public void End()
        {
            if (renderGraph != null) renderGraph.End();
            if (active == this) active = null;
            begin = end = null;
            expectedCamera = null;
            matchedCamera = null;
            ignoredSiblingCamera = null;
            target = null;
            matchDepth = nestedOtherDepth = 0;
            matching = false;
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
            bool cameraMatches = camera != null && camera.targetTexture == target &&
                (matchedCamera != null ? ReferenceEquals(camera, matchedCamera) : matchDepth == 0);
            if (cameraMatches)
            {
                if (matchedCamera == null)
                {
                    matchedCamera = camera;
                    if (renderGraph != null) renderGraph.SetExpectedCamera(camera);
                }
                ++matchDepth;
                matching = nestedOtherDepth == 0;
            }
            else if (matchDepth > 0)
            {
                ++nestedOtherDepth;
                matching = false;
                if (renderGraph != null) renderGraph.SetMatching(false);
                D3D11VrsDrawScope.RestoreBeforeCamera(ref context);
            }
            else
            {
                matching = false;
            }
            if (renderGraph != null) renderGraph.SetMatching(matching);
        }
        void CameraEnd(ScriptableRenderContext context, Camera camera)
        {
            if (active == this && matching)
                D3D11VrsDrawScope.RestoreBeforeCamera(ref context);
            if (nestedOtherDepth > 0 && !ReferenceEquals(camera, matchedCamera))
            {
                --nestedOtherDepth;
                matching = active == this && matchDepth > 0 && nestedOtherDepth == 0;
            }
            else if (ReferenceEquals(camera, matchedCamera) && matchDepth > 0)
            {
                --matchDepth;
                matching = active == this && matchDepth > 0 && nestedOtherDepth == 0;
                if (matchDepth == 0 && expectedCamera == null)
                {
                    matchedCamera = null;
                    if (renderGraph != null) renderGraph.SetExpectedCamera(null);
                }
            }
            else
            {
                matching = false;
            }
            if (renderGraph != null) renderGraph.SetMatching(matching);
        }

        static void Before(ref ScriptableRenderContext __instance, ref DrawingSettings __1,
            ref FilteringSettings __2, out D3D11VrsDrawScope __state)
        {
            var self = active;
            __state = self != null && self.matching && !D3D11VrsDrawScope.Inside &&
                D3D11VrsRenderGraphDraws.IsEligibleSettings(ref __1, ref __2, self.passes)
                ? D3D11VrsDrawScope.Begin(ref __instance, self.begin, self.end) : default;
        }

        static void After(ref ScriptableRenderContext __instance, D3D11VrsDrawScope __state)
            => __state.Restore(ref __instance);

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
