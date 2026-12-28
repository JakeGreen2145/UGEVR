using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // Older Mono players do not expose AsyncGPUReadback or NativeArray<T>.
    // Resolve the optional surface only when an eye request arrives.
    internal sealed class AgentReadback
    {
        static readonly MethodInfo request, getData, copy;
        static readonly PropertyInfo done, failed;
        internal static readonly bool Supported;
        readonly object[] requests;
        readonly AgentEyeRecorder.Frame frame;

        static AgentReadback()
        {
            try
            {
                var api = typeof(RenderTexture).Assembly.GetType("UnityEngine.Rendering.AsyncGPUReadback");
                var supported = typeof(SystemInfo).GetProperty("supportsAsyncGPUReadback");
                if (api == null || supported == null || !(bool)supported.GetValue(null, null)) return;
                foreach (var method in api.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    var args = method.GetParameters();
                    if (method.Name == "Request" && args.Length == 4 && args[0].ParameterType == typeof(Texture) &&
                        args[1].ParameterType == typeof(int) && args[2].ParameterType == typeof(TextureFormat))
                        request = method;
                }
                if (request == null) return;
                var type = request.ReturnType;
                done = type.GetProperty("done");
                failed = type.GetProperty("hasError");
                getData = type.GetMethod("GetData", new[] { typeof(int) }).MakeGenericMethod(typeof(byte));
                copy = getData.ReturnType.GetMethod("ToArray", Type.EmptyTypes);
                Supported = done != null && failed != null && copy != null;
            }
            catch (Exception) { Supported = false; }
        }

        internal AgentReadback(AgentEyeRecorder.Frame target)
        {
            frame = target;
            requests = new object[target.Pixels.Length];
        }

        internal void Queue(int eye, RenderTexture source)
        {
            requests[eye] = request.Invoke(null, new object[] { source, 0, TextureFormat.RGBA32, null });
        }

        internal AgentEyeRecorder.Frame Poll()
        {
            bool complete = true;
            for (int i = 0; i < requests.Length; ++i)
            {
                if (frame.Pixels[i] != null) continue;
                var current = requests[i];
                if (!(bool)done.GetValue(current, null)) { complete = false; continue; }
                if ((bool)failed.GetValue(current, null)) throw new InvalidOperationException("GPU readback failed.");
                // Unity retains each completed buffer for only one frame.
                var array = getData.Invoke(current, new object[] { 0 });
                frame.Pixels[i] = (byte[])copy.Invoke(array, null);
            }
            return complete ? frame : null;
        }
    }
}
