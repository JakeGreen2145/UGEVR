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

        [ThreadStatic] static DepthPasses graph;

        // RenderGraph pools pass data. Associate it with the recording camera
        // only until execution or the end of this eye, including culled passes.
        internal struct DepthPasses
        {
            object first, second;
            internal void Track(object data, bool matches)
            {
                Take(data);
                if (!matches) return;
                if (first == null) first = data;
                else if (second == null) second = data;
            }
            internal bool Take(object data)
            {
                if (data == null) return false;
                if (ReferenceEquals(data, first)) first = null;
                else if (ReferenceEquals(data, second)) second = null;
                else return false;
                return true;
            }
        }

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
                    var depth = type.GetMethod("RenderDepthPrepass", PrivateStatic);
                    if (depth == null)
                    {
                        InstallGraph(type);
                        return;
                    }
                    Patch(depth, "Depth");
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

        void InstallGraph(Type pipelineType)
        {
            const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
            var record = pipelineType.GetMethod("RenderDepthPrepass", instance);
            var args = record?.GetParameters();
            if (args == null || args.Length != 4 || args[0].ParameterType.Name != "RenderGraph" ||
                args[2].ParameterType.Name != "HDCamera") throw new NotSupportedException();
            var data = pipelineType.GetNestedType("DrawRendererListPassData", BindingFlags.NonPublic);
            if (data == null || !data.IsClass) throw new NotSupportedException();
            foreach (var nested in pipelineType.GetNestedTypes(BindingFlags.NonPublic))
                foreach (var callback in nested.GetMethods(instance | BindingFlags.DeclaredOnly))
                {
                    if (!callback.Name.StartsWith("<RenderDepthPrepass>b__", StringComparison.Ordinal)) continue;
                    var parameters = callback.GetParameters();
                    if (callback.ReturnType == typeof(void) && parameters.Length == 2 &&
                        parameters[0].ParameterType == data && parameters[1].ParameterType.Name == "RenderGraphContext")
                        Patch(callback, nameof(ExecuteGraphDepth));
                }
            if (methods.Count != 2) throw new NotSupportedException();
            Patch(record, nameof(TrackGraphDepth));
        }

        static IEnumerable<CodeInstruction> TrackGraphDepth(IEnumerable<CodeInstruction> instructions,
            MethodBase original, ILGenerator generator)
        {
            var camera = original.GetParameters()[2].ParameterType.GetField("camera");
            if (camera?.FieldType != typeof(Camera)) throw new NotSupportedException();
            int count = 0;
            foreach (var instruction in instructions)
            {
                var field = instruction.operand as FieldInfo;
                if (instruction.opcode == OpCodes.Stfld && field?.Name == "frameSettings" &&
                    field.DeclaringType.Name == "DrawRendererListPassData" && field.DeclaringType.DeclaringType == original.DeclaringType)
                {
                    // Preserve the object and FrameSettings value for the original store.
                    var settings = generator.DeclareLocal(field.FieldType);
                    yield return new CodeInstruction(OpCodes.Stloc, settings);
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Ldarg_3);
                    yield return new CodeInstruction(OpCodes.Ldfld, camera);
                    yield return new CodeInstruction(OpCodes.Call, typeof(HiddenAreaSrp).GetMethod(nameof(Track), PrivateStatic));
                    yield return new CodeInstruction(OpCodes.Ldloc, settings);
                    ++count;
                }
                yield return instruction;
            }
            if (count != 2) throw new NotSupportedException();
        }

        static IEnumerable<CodeInstruction> ExecuteGraphDepth(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var cmd = original.GetParameters()[1].ParameterType.GetField("cmd");
            if (cmd?.FieldType != typeof(CommandBuffer)) throw new NotSupportedException();
            bool found = false;
            foreach (var instruction in instructions)
            {
                var draw = instruction.operand as MethodInfo;
                if (instruction.opcode == OpCodes.Call && draw?.Name == "DrawOpaqueRendererList" &&
                    draw.DeclaringType == original.DeclaringType.DeclaringType)
                {
                    found = true;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldfld, cmd);
                    yield return new CodeInstruction(OpCodes.Call, typeof(HiddenAreaSrp).GetMethod(nameof(DrawGraph), PrivateStatic));
                }
                yield return instruction;
            }
            if (!found) throw new NotSupportedException();
        }

        static void Track(object data, Camera camera)
        {
            if (current != null) graph.Track(data, ReferenceEquals(camera, current.ActiveCamera));
        }

        static void DrawGraph(object data, CommandBuffer buffer)
        {
            if (current != null && graph.Take(data)) Draw(buffer, current.ActiveCamera, true);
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

        internal void End() { current = null; hdCamera = null; hdBuffer = null; graph = default(DepthPasses); }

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
