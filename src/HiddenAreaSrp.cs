using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // The injector's Unity 2019.4 URP/HDRP 7 routes clear intermediate
    // attachments AFTER beginCameraRendering. Append to the pipeline's own
    // buffer at the depth draw instead. Unknown pass layouts disable the mask.
    internal sealed class HiddenAreaSrp : IDisposable
    {
        const string Owner = "dev.codex.unityvrinjector.hiddenarea";
        const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
        readonly RenderPipelineKind pipeline;
        readonly Harmony harmony = new Harmony(Owner);
        readonly List<MethodInfo> methods = new List<MethodInfo>();
        [ThreadStatic] static HiddenAreaMeshPass current;
        [ThreadStatic] static Camera hdCamera;
        [ThreadStatic] static CommandBuffer hdBuffer;

        internal HiddenAreaSrp(RenderPipelineKind pipeline)
        {
            this.pipeline = pipeline;
            try
            {
                if (pipeline == RenderPipelineKind.Universal)
                {
                    foreach (var name in new[] { "DepthOnlyPass", "DrawObjectsPass" })
                    {
                        var type = Type.GetType("UnityEngine.Rendering.Universal.Internal." + name +
                            ", Unity.RenderPipelines.Universal.Runtime", true);
                        Patch(type.GetMethod("Execute"), "Universal");
                    }
                }
                else if (pipeline == RenderPipelineKind.HighDefinition)
                {
                    var type = Type.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline, Unity.RenderPipelines.HighDefinition.Runtime", true);
                    Patch(type.GetMethod("RenderDepthPrepass", PrivateStatic), "Depth");
                    foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
                    {
                        var args = method.GetParameters();
                        if (method.Name == "RenderDepthPrepass" && args.Length == 4 &&
                            args[1].ParameterType.Name == "HDCamera" && args[3].ParameterType == typeof(CommandBuffer))
                            Patch(method, "Identify");
                    }
                    if (methods.Count != 2) throw new NotSupportedException();
                }
                else throw new NotSupportedException();
            }
            catch { Dispose(); throw; }
        }

        void Patch(MethodInfo method, string name)
        {
            if (method == null) throw new NotSupportedException();
            methods.Add(method);
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(HiddenAreaSrp).GetMethod(name, PrivateStatic)));
        }

        internal void Begin(HiddenAreaMeshPass pass, RenderPipelineKind route)
        {
            if (route != pipeline || current != null) throw new InvalidOperationException();
            current = pass;
        }

        internal void End() { current = null; hdCamera = null; hdBuffer = null; }

        public void Dispose()
        {
            End();
            foreach (var method in methods)
                try { harmony.Unpatch(method, HarmonyPatchType.Transpiler, Owner); }
                catch (Exception) { } // Inert once the eye scope is closed.
            methods.Clear();
        }

        // URP 7 binds and clears the pass attachments in ExecuteRenderPass.
        // The stack just before ExecuteCommandBuffer contains the buffer.
        static IEnumerable<CodeInstruction> Universal(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var data = original.GetParameters()[1].ParameterType.GetElementType().GetField("cameraData");
            var camera = data.FieldType.GetField("camera");
            var opaque = original.DeclaringType.GetField("m_IsOpaque", BindingFlags.NonPublic | BindingFlags.Instance);
            if (camera.FieldType != typeof(Camera) || (original.DeclaringType.Name == "DrawObjectsPass" &&
                (opaque == null || opaque.FieldType != typeof(bool)))) throw new NotSupportedException();
            bool found = false;
            foreach (var instruction in instructions)
            {
                var method = instruction.operand as MethodInfo;
                if (!found && method != null && method.Name == "ExecuteCommandBuffer" &&
                    method.DeclaringType.FullName == "UnityEngine.Rendering.ScriptableRenderContext" &&
                    method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(CommandBuffer))
                {
                    found = true;
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldflda, data);
                    yield return new CodeInstruction(OpCodes.Ldfld, camera);
                    if (opaque == null) yield return new CodeInstruction(OpCodes.Ldc_I4_1);
                    else
                    {
                        yield return new CodeInstruction(OpCodes.Ldarg_0);
                        yield return new CodeInstruction(OpCodes.Ldfld, opaque);
                    }
                    yield return new CodeInstruction(OpCodes.Call, typeof(HiddenAreaSrp).GetMethod("Draw", PrivateStatic));
                }
                yield return instruction;
            }
            if (!found) throw new NotSupportedException();
        }

        // HDRP's static depth helper has no camera argument. Carry the actual
        // private eye camera and command buffer across this one direct call.
        static IEnumerable<CodeInstruction> Identify(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var camera = original.GetParameters()[1].ParameterType.GetField("camera");
            if (camera.FieldType != typeof(Camera)) throw new NotSupportedException();
            bool found = false;
            foreach (var instruction in instructions)
            {
                var method = instruction.operand as MethodInfo;
                if (method != null && method.IsStatic && method.Name == "RenderDepthPrepass" &&
                    method.DeclaringType == original.DeclaringType)
                {
                    found = true;
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldfld, camera);
                    yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
                    yield return new CodeInstruction(OpCodes.Call, typeof(HiddenAreaSrp).GetMethod("Select", PrivateStatic));
                }
                yield return instruction;
            }
            if (!found) throw new NotSupportedException();
        }

        static IEnumerable<CodeInstruction> Depth(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            if (original.GetParameters()[1].ParameterType != typeof(CommandBuffer)) throw new NotSupportedException();
            bool found = false;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                var method = instruction.operand as MethodInfo;
                if (!found && method != null && method.Name == "SetRenderTarget" && method.DeclaringType.Name == "CoreUtils" &&
                    method.GetParameters()[1].ParameterType.Name == "RTHandle")
                {
                    found = true;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, typeof(HiddenAreaSrp).GetMethod("DrawDepth", PrivateStatic));
                }
            }
            if (!found) throw new NotSupportedException();
        }

        static void Select(Camera camera, CommandBuffer buffer)
        {
            if (current == null) return;
            hdCamera = camera;
            hdBuffer = buffer;
        }

        static void DrawDepth(CommandBuffer buffer)
        {
            if (current == null || buffer != hdBuffer) return;
            Draw(buffer, hdCamera, true);
            hdCamera = null;
            hdBuffer = null;
        }

        static void Draw(CommandBuffer buffer, Camera camera, bool opaque)
        {
            if (current == null || !opaque) return;
            try { current.Record(camera, buffer); }
            catch (Exception) { current = null; }
        }
    }
}
