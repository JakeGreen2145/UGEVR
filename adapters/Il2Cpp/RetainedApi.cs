using System;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr.Il2Cpp
{
    // Supplied by the cooperating owner. A wrapper or MethodInfo alone is never
    // evidence of a retained implementation. The owner must bind its original
    // producer evidence to the exact loaded build and the current lifetime.
    internal interface IRetainedBuild
    {
        Thread UnityThread { get; }
        string BuildSha256 { get; }
        long Generation { get; }
        bool Current { get; }
        bool HasImplementation(string buildSha256, MethodInfo method);
    }

    internal sealed class RetainedApi
    {
        readonly IRetainedBuild owner;
        readonly Thread thread;
        readonly string build;
        internal readonly long Generation;

        internal RetainedApi(IRetainedBuild owner, string expectedBuild, long generation)
        {
            if (expectedBuild == null || expectedBuild.Length != 64 ||
                !Array.TrueForAll(expectedBuild.ToCharArray(), Uri.IsHexDigit) || generation <= 0)
                throw new ArgumentException("Expected exact build SHA-256 and positive generation");
            this.owner = owner;
            thread = owner.UnityThread;
            build = expectedBuild;
            Generation = generation;
            Check();
        }

        internal void Check()
        {
            if (Thread.CurrentThread != thread || !owner.Current || owner.Generation != Generation ||
                owner.BuildSha256 != build)
                throw new InvalidOperationException("Reacquire the build and generation on the Unity owner thread");
        }

        bool Available(Type type, string name, bool isStatic, Type result, out string reason, params Type[] args)
        {
            Check();
            string signature = type.FullName + "." + name + "(" + string.Join(",", Array.ConvertAll(args, t => t.Name)) + ")";
            try
            {
                var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);
                var method = type.GetMethod(name, flags | BindingFlags.ExactBinding, null, args, null);
                if (method == null || method.IsGenericMethod || method.IsAbstract || method.ReturnType != result)
                    reason = signature + " unavailable. Retain this exact public signature in the controlled build.";
                else if (!owner.HasImplementation(build, method))
                    reason = signature + " body unconfirmed. Supply matching implementation evidence.";
                else
                {
                    Check();
                    reason = null;
                    return true;
                }
            }
            catch (Exception ex) when (ex is AmbiguousMatchException || ex is MemberAccessException ||
                                       ex is NotSupportedException || ex is TypeLoadException || ex is MissingMemberException)
            {
                reason = signature + " metadata unavailable (" + ex.GetType().Name + "). Check retention.";
            }
            return false;
        }

        void Require(Type type, string name, bool isStatic, Type result, params Type[] args)
        {
            string reason;
            if (!Available(type, name, isStatic, result, out reason, args))
                throw new NotSupportedException(reason);
        }

        internal void RequireCameraPass()
        {
            var manager = typeof(RenderPipelineManager);
            var handler = typeof(Action<ScriptableRenderContext, Camera>);
            foreach (var hook in new[] { "beginCameraRendering", "endCameraRendering" })
            {
                Require(manager, "add_" + hook, true, typeof(void), handler);
                Require(manager, "remove_" + hook, true, typeof(void), handler);
            }
            Require(manager, "get_currentPipeline", true, typeof(RenderPipeline));
            Require(typeof(Time), "get_frameCount", true, typeof(int));
            Require(typeof(Application), "get_unityVersion", true, typeof(string));
            Require(typeof(SystemInfo), "get_graphicsDeviceType", true, typeof(GraphicsDeviceType));
            Require(typeof(SystemInfo), "get_renderingThreadingMode", true, typeof(RenderingThreadingMode));
            Require(typeof(SystemInfo), "get_graphicsMultiThreaded", true, typeof(bool));
            Require(typeof(GraphicsSettings), "get_currentRenderPipeline", true, typeof(RenderPipelineAsset));
            Require(typeof(Camera), "get_targetTexture", false, typeof(RenderTexture));
            Require(typeof(Camera), "set_targetTexture", false, typeof(void), typeof(RenderTexture));
            Require(typeof(Behaviour), "get_enabled", false, typeof(bool));
            Require(typeof(Behaviour), "set_enabled", false, typeof(void), typeof(bool));
            Require(typeof(RenderTexture), "IsCreated", false, typeof(bool));
            Require(typeof(Texture), "get_width", false, typeof(int));
            Require(typeof(Texture), "get_height", false, typeof(int));
            Require(typeof(Texture), "get_dimension", false, typeof(TextureDimension));
            Require(typeof(Texture), "get_mipmapCount", false, typeof(int));
            Require(typeof(RenderTexture), "get_antiAliasing", false, typeof(int));
            Require(typeof(RenderTexture), "get_volumeDepth", false, typeof(int));
            Require(typeof(RenderTexture), "get_useDynamicScale", false, typeof(bool));
            Require(typeof(RenderTexture), "get_graphicsFormat", false, typeof(UnityEngine.Experimental.Rendering.GraphicsFormat));
        }

#if ENABLE_LEGACY_INPUT_MANAGER
        // Optional, read-only level sample. Never fall through to another
        // source if the selected invocation failed or focus was lost.
        internal bool TryReadSpace(out bool held, out string reason)
        {
            held = false;
            string primary, alternate;
            try
            {
                bool code = Available(typeof(Input), "GetKey", true, typeof(bool), out primary, typeof(KeyCode));
                if (!code && !Available(typeof(Input), "GetKey", true, typeof(bool), out alternate, typeof(string)))
                {
                    reason = primary + " " + alternate;
                    return false;
                }
                Check();
                bool value = code ? Input.GetKey(KeyCode.Space) : Input.GetKey("space");
                Check();
                held = value;
                reason = code ? "KeyCode.Space" : "space";
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is MissingMethodException ||
                                       ex is NotSupportedException || ex is EntryPointNotFoundException)
            {
                reason = "Legacy input unavailable. Verify active backend and owner lifetime (" + ex.GetType().Name + ").";
                return false;
            }
        }
#endif
    }
}
