using System;
using System.Reflection;
using HarmonyLib;
using Moon.Rendering;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Ugevr.Ori
{
    // Unity 2018 has no end-camera SRP event. Observe the retained Moon
    // view method around each explicit engine render, without replacing it.
    internal sealed class MoonEyeScope : IDisposable
    {
        const string Owner = "ugevr.ori.stereo.moon-eyes";
        static MoonEyeScope active;
        readonly Harmony harmony = new Harmony(Owner);
        readonly MethodInfo original;
        readonly MoonRenderPipelineAsset asset;
        readonly int thread = Environment.CurrentManagedThreadId;
        readonly Texture2D witness;
        Camera watched;
        RenderTexture target;
        IntPtr view;
        Matrix4x4 projection, worldToCamera;
        int observed, engineFrame;
        volatile bool changed;

        internal MoonEyeScope(MoonRenderPipelineAsset asset)
        {
            if (asset == null || active != null) throw new InvalidOperationException("Moon SRP observer already owned");
            this.asset = asset;
            original = typeof(MoonRenderPipelineView).GetMethod("Render",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null, new[] { typeof(ScriptableRenderContext), typeof(Camera), typeof(double), typeof(double), typeof(bool) }, null);
            if (original == null || original.ReturnType != typeof(void) || Harmony.GetPatchInfo(original) != null)
                throw new InvalidOperationException("Exact original Moon SRP view method unavailable");
            witness = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            try
            {
                harmony.Patch(original,
                    prefix: new HarmonyMethod(typeof(MoonEyeScope), nameof(Begin)),
                    postfix: new HarmonyMethod(typeof(MoonEyeScope), nameof(End)));
                var patch = Harmony.GetPatchInfo(original);
                if (patch == null || patch.Prefixes.Count != 1 || patch.Postfixes.Count != 1 ||
                    patch.Prefixes[0].owner != Owner || patch.Postfixes[0].owner != Owner)
                    throw new InvalidOperationException("Moon SRP patch ownership");
                active = this;
            }
            catch
            {
                harmony.Unpatch(original, HarmonyPatchType.All, Owner);
                UnityEngine.Object.Destroy(witness);
                throw;
            }
        }

        static void Begin(MoonRenderPipelineView __instance, Camera __1) => active?.Observe(__instance, __1, 0);
        static void End(MoonRenderPipelineView __instance, Camera __1) => active?.Observe(__instance, __1, 1);

        bool SameAsset()
        {
            var current = GraphicsSettings.renderPipelineAsset;
            return current && current.Pointer == asset.Pointer;
        }

        void Observe(MoonRenderPipelineView current, Camera camera, int expected)
        {
            var expectedCamera = watched;
            if (ReferenceEquals(expectedCamera, null) || ReferenceEquals(camera, null) ||
                camera.Pointer != expectedCamera.Pointer) return;
            if (Environment.CurrentManagedThreadId != thread)
            {
                changed = true;
                return;
            }
            try
            {
                if (current == null || current.Pointer == IntPtr.Zero || observed != expected ||
                    (expected == 1 && current.Pointer != view) || !Matches())
                {
                    changed = true;
                    return;
                }
                view = current.Pointer;
                observed++;
            }
            catch { changed = true; }
        }

        bool Matches() => SameAsset() && watched && !watched.enabled && watched.targetTexture == target &&
            Time.frameCount == engineFrame && watched.projectionMatrix.Equals(projection) &&
            watched.worldToCameraMatrix.Equals(worldToCamera);

        internal void Render(Camera camera, RenderTexture eye)
        {
            if (watched || !camera || camera.targetTexture != eye || camera.enabled || !SameAsset())
                throw new InvalidOperationException("Unowned Moon SRP camera target");
            try
            {
                target = eye;
                projection = camera.projectionMatrix;
                worldToCamera = camera.worldToCameraMatrix;
                engineFrame = Time.frameCount;
                observed = 0;
                changed = false;
                watched = camera;
                if (!IsMarker(ReadCenter(eye, true)))
                    throw new InvalidOperationException("Private eye clear marker unavailable");
                camera.Render();
                if (changed || observed != 2 || !Matches())
                    throw new InvalidOperationException("Original Moon view callback pair absent or changed (observed=" + observed + ")");
                if (IsMarker(ReadCenter(eye, false)))
                    throw new InvalidOperationException("Moon SRP did not overwrite the private eye sample");
            }
            finally
            {
                watched = null;
                target = null;
                view = IntPtr.Zero;
            }
        }

        Color ReadCenter(RenderTexture eye, bool mark)
        {
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = eye;
                if (mark) GL.Clear(true, true, Color.magenta);
                witness.ReadPixels(new Rect(eye.width / 2, eye.height / 2, 1, 1), 0, 0, false);
                return witness.GetPixel(0, 0);
            }
            finally { RenderTexture.active = previous; }
        }

        static bool IsMarker(Color value) => value.r >= .95f && value.g <= .05f && value.b >= .95f;

        public void Dispose()
        {
            if (active != this) return;
            if (watched) throw new InvalidOperationException("Moon eye render is still active");
            active = null;
            harmony.Unpatch(original, HarmonyPatchType.All, Owner);
            UnityEngine.Object.Destroy(witness);
        }
    }
}
