using System;
using System.Reflection;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

internal static class HighDefinitionCameraPassChecks
{
    sealed class FakePipelineAsset { }

    static class PipelineEvents
    {
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering, endCameraRendering;

        public static void Draw(Camera camera)
        {
            beginCameraRendering?.Invoke(default, camera);
            endCameraRendering?.Invoke(default, camera);
        }
    }

    sealed class WritableFieldHdData : Component
    {
        public enum Mode { None, TemporalAntialiasing, Other }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender { get; set; }
        public bool hasPersistentHistory = false;
        public bool allowDynamicResolution = false;
        public bool fullscreenPassthrough = false;
        public float taaSharpenStrength = 0.5f;
        public bool stopNaNs = true;
        public int SMAAQuality = 1;
        public int flipYMode = 0;
        public bool invertFaceCulling = false;
        public int probeLayerMask = -1;
        public bool SawCopyTrue;

        public void CopyTo(WritableFieldHdData destination)
        {
            destination.antialiasing = antialiasing;
            destination.allowDynamicResolution = allowDynamicResolution;
            destination.fullscreenPassthrough = fullscreenPassthrough;
            destination.SawCopyTrue = allowDynamicResolution;
        }
    }

    sealed class WritablePropertyHdData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender { get; set; }
        public bool hasPersistentHistory = false;
        public bool allowDynamicResolution { get; set; }
        public bool fullscreenPassthrough = false;
        public float taaSharpenStrength = 0f;
        public bool stopNaNs = false;
        public int SMAAQuality = 0;
        public int flipYMode = 0;
        public bool invertFaceCulling = false;
        public int probeLayerMask = -1;

        public void CopyTo(WritablePropertyHdData destination)
        {
            destination.antialiasing = antialiasing;
            destination.allowDynamicResolution = allowDynamicResolution;
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    sealed class ReadOnlyFieldHdData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender { get; set; }
        public bool hasPersistentHistory = false;
        public readonly bool allowDynamicResolution;
        public bool fullscreenPassthrough = false;
        public float taaSharpenStrength = 0f;
        public bool stopNaNs = false;
        public int SMAAQuality = 0;
        public int flipYMode = 0;
        public bool invertFaceCulling = false;
        public int probeLayerMask = -1;

        public ReadOnlyFieldHdData() : this(false) { }
        public ReadOnlyFieldHdData(bool allowDynamicResolution) => this.allowDynamicResolution = allowDynamicResolution;

        public void CopyTo(ReadOnlyFieldHdData destination)
        {
            destination.antialiasing = antialiasing;
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    sealed class ReadOnlyPropertyHdData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender { get; set; }
        public bool hasPersistentHistory = false;
        readonly bool dynamicRes;
        public bool allowDynamicResolution => dynamicRes;
        public bool fullscreenPassthrough = false;
        public float taaSharpenStrength = 0f;
        public bool stopNaNs = false;
        public int SMAAQuality = 0;
        public int flipYMode = 0;
        public bool invertFaceCulling = false;
        public int probeLayerMask = -1;

        public ReadOnlyPropertyHdData() : this(false) { }
        public ReadOnlyPropertyHdData(bool allowDynamicResolution) => dynamicRes = allowDynamicResolution;

        public void CopyTo(ReadOnlyPropertyHdData destination)
        {
            destination.antialiasing = antialiasing;
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    sealed class StickySetterHdData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public bool hasCustomRender { get; set; }
        public bool hasPersistentHistory = false;
        bool dynamicRes;
        public bool allowDynamicResolution
        {
            get => dynamicRes;
            set { if (value) dynamicRes = true; }
        }
        public bool fullscreenPassthrough = false;
        public float taaSharpenStrength = 0f;
        public bool stopNaNs = false;
        public int SMAAQuality = 0;
        public int flipYMode = 0;
        public bool invertFaceCulling = false;
        public int probeLayerMask = -1;

        public void CopyTo(StickySetterHdData destination)
        {
            destination.antialiasing = antialiasing;
            destination.allowDynamicResolution = allowDynamicResolution;
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    static Camera[] GetPrivateEyes(HighDefinitionCameraPass pass) =>
        (Camera[])typeof(HighDefinitionCameraPass).GetField("eyes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pass);

    static Component[] GetPrivateEyeAdditional(HighDefinitionCameraPass pass) =>
        (Component[])typeof(HighDefinitionCameraPass).GetField("eyeAdditional", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pass);

    public static void Run(Action<bool, string> assert)
    {
        var previousPipeline = GraphicsSettings.currentRenderPipeline;
        var previousVersion = Application.unityVersion;
        var previousRender = Camera.PipelineRender;
        try
        {
            Application.unityVersion = "6000.3.13f1";
            var pipeline = new FakePipelineAsset();
            GraphicsSettings.currentRenderPipeline = pipeline;
            Camera.PipelineRender = PipelineEvents.Draw;

            var left = new RenderTexture { width = 1024, height = 1024 };
            var right = new RenderTexture { width = 1024, height = 1024 };

            // 1. Desktop camera with allowDynamicResolution=true (both Camera and HDAdditionalCameraData)
            //    is admitted cleanly without mutating the desktop camera or its HDAdditionalCameraData,
            //    while forcing allowDynamicResolution=false on both private eyes and their HDAdditionalCameraData.
            using (var pass = new HighDefinitionCameraPass(
                typeof(WritableFieldHdData).AssemblyQualifiedName,
                pipeline.GetType().FullName,
                typeof(PipelineEvents)))
            {
                var source = new Camera { enabled = true, allowDynamicResolution = true, rect = new Rect(0, 0, 1, 1) };
                var sourceData = new WritableFieldHdData { allowDynamicResolution = true };
                source.AttachedComponents = new Component[] { sourceData };
                int initialSourceWrites = source.DynResWrites;

                var eyes = GetPrivateEyes(pass);
                var eyeAdditional = GetPrivateEyeAdditional(pass);

                void RenderPair(Camera cam)
                {
                    for (int eye = 0; eye < 2; ++eye)
                    {
                        cam.targetTexture = eye == 0 ? left : right;
                        try { pass.Render(cam, null, pipeline, eye); }
                        finally { cam.targetTexture = null; }
                    }
                }

                RenderPair(source);
                var eyeData0 = (WritableFieldHdData)eyeAdditional[0];
                var eyeData1 = (WritableFieldHdData)eyeAdditional[1];
                assert(eyes[0] != null && eyes[1] != null && eyes[0] != eyes[1] && eyes[0] != source && eyes[1] != source,
                    "HDRP admits desktop camera with allowDynamicResolution=true and renders separate private eyes");
                assert(source.allowDynamicResolution && source.DynResWrites == initialSourceWrites && sourceData.allowDynamicResolution,
                    "HDRP leaves desktop Camera and HDAdditionalCameraData allowDynamicResolution untouched");
                assert(!eyes[0].allowDynamicResolution && !eyes[1].allowDynamicResolution &&
                    eyes[0].DynResWrites > 0 && eyes[1].DynResWrites > 0,
                    "HDRP forces allowDynamicResolution=false on both private eye Camera components");
                assert(eyeData0.SawCopyTrue && eyeData1.SawCopyTrue &&
                    !eyeData0.allowDynamicResolution && !eyeData1.allowDynamicResolution &&
                    eyeData0.hasPersistentHistory && eyeData1.hasPersistentHistory,
                    "HDRP forces allowDynamicResolution=false on private HDAdditionalCameraData after CopyTo");

                // Simulate Unity's Camera.CopyFrom leaving private eyes with allowDynamicResolution=true.
                eyes[0].allowDynamicResolution = true;
                eyes[1].allowDynamicResolution = true;
                RenderPair(source);
                assert(!eyes[0].allowDynamicResolution && !eyes[1].allowDynamicResolution &&
                    !eyeData0.allowDynamicResolution && !eyeData1.allowDynamicResolution &&
                    source.allowDynamicResolution && source.DynResWrites == initialSourceWrites && sourceData.allowDynamicResolution,
                    "HDRP clears dynamic resolution on private eyes on every draw without touching desktop state");

                // Verify camera transition from allowDynamicResolution=false to allowDynamicResolution=true
                // (Escape Simulator 2 menu transition scenario).
                var gameplay = new Camera { enabled = true, allowDynamicResolution = false, rect = new Rect(0, 0, 1, 1) };
                var gameplayData = new WritableFieldHdData { allowDynamicResolution = false };
                gameplay.AttachedComponents = new Component[] { gameplayData };
                RenderPair(gameplay);
                RenderPair(source);
                var transitioned0 = (WritableFieldHdData)eyeAdditional[0];
                var transitioned1 = (WritableFieldHdData)eyeAdditional[1];
                assert(eyes[0] != null && eyes[1] != null &&
                    !eyes[0].allowDynamicResolution && !eyes[1].allowDynamicResolution &&
                    !transitioned0.allowDynamicResolution && !transitioned1.allowDynamicResolution &&
                    source.allowDynamicResolution && sourceData.allowDynamicResolution,
                    "HDRP survives live camera transition to allowDynamicResolution=true");

                // Verify zero-byte steady-state allocation when desktop has allowDynamicResolution=true.
                for (int i = 0; i < 20; ++i) RenderPair(source);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i) RenderPair(source);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                assert(allocated == 0,
                    "HDRP per-eye render with desktop allowDynamicResolution=true allocated " + allocated + " bytes");

                // Verify passthrough, customRender, and missing HDAdditionalCameraData remain rejected.
                var passthroughCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                passthroughCam.AttachedComponents = new Component[] { new WritableFieldHdData { fullscreenPassthrough = true } };
                bool rejected = false;
                passthroughCam.targetTexture = left;
                try { pass.Render(passthroughCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { passthroughCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null,
                    "HDRP still rejects fullscreenPassthrough cameras");

                var customCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                customCam.AttachedComponents = new Component[] { new WritableFieldHdData { hasCustomRender = true } };
                rejected = false;
                customCam.targetTexture = left;
                try { pass.Render(customCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { customCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null,
                    "HDRP still rejects hasCustomRender cameras");

                var missingDataCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                rejected = false;
                missingDataCam.targetTexture = left;
                try { pass.Render(missingDataCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { missingDataCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null,
                    "HDRP still rejects cameras missing HDAdditionalCameraData");
            }

            // 2. Writable property variant of HDAdditionalCameraData.allowDynamicResolution is admitted and forced false.
            using (var pass = new HighDefinitionCameraPass(
                typeof(WritablePropertyHdData).AssemblyQualifiedName,
                pipeline.GetType().FullName,
                typeof(PipelineEvents)))
            {
                var source = new Camera { enabled = true, allowDynamicResolution = true, rect = new Rect(0, 0, 1, 1) };
                var sourceData = new WritablePropertyHdData { allowDynamicResolution = true };
                source.AttachedComponents = new Component[] { sourceData };
                source.targetTexture = left;
                try { pass.Render(source, null, pipeline, 0); }
                finally { source.targetTexture = null; }
                var eyeData0 = (WritablePropertyHdData)GetPrivateEyeAdditional(pass)[0];
                assert(sourceData.allowDynamicResolution && !eyeData0.allowDynamicResolution,
                    "HDRP supports writable property allowDynamicResolution and disables it on private eye");
            }

            // 3. Missing setter (readonly field) fails closed when source has allowDynamicResolution=true,
            //    and still admits cameras with allowDynamicResolution=false.
            using (var pass = new HighDefinitionCameraPass(
                typeof(ReadOnlyFieldHdData).AssemblyQualifiedName,
                pipeline.GetType().FullName,
                typeof(PipelineEvents)))
            {
                var eyes = GetPrivateEyes(pass);
                var safeCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                safeCam.AttachedComponents = new Component[] { new ReadOnlyFieldHdData(false) };
                safeCam.targetTexture = left;
                try { pass.Render(safeCam, null, pipeline, 0); }
                finally { safeCam.targetTexture = null; }
                assert(eyes[0] != null,
                    "HDRP with readonly allowDynamicResolution field still admits cameras where it is false");

                var dynCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                var dynData = new ReadOnlyFieldHdData(true);
                dynCam.AttachedComponents = new Component[] { dynData };
                bool rejected = false;
                dynCam.targetTexture = left;
                try { pass.Render(dynCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { dynCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null && dynData.allowDynamicResolution,
                    "HDRP fails closed when allowDynamicResolution field is readonly and source has it enabled");
            }

            // 4. Missing setter (read-only property) fails closed when source has allowDynamicResolution=true,
            //    and still admits cameras with allowDynamicResolution=false.
            using (var pass = new HighDefinitionCameraPass(
                typeof(ReadOnlyPropertyHdData).AssemblyQualifiedName,
                pipeline.GetType().FullName,
                typeof(PipelineEvents)))
            {
                var eyes = GetPrivateEyes(pass);
                var safeCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                safeCam.AttachedComponents = new Component[] { new ReadOnlyPropertyHdData(false) };
                safeCam.targetTexture = left;
                try { pass.Render(safeCam, null, pipeline, 0); }
                finally { safeCam.targetTexture = null; }
                assert(eyes[0] != null,
                    "HDRP with read-only allowDynamicResolution property still admits cameras where it is false");

                var dynCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                var dynData = new ReadOnlyPropertyHdData(true);
                dynCam.AttachedComponents = new Component[] { dynData };
                bool rejected = false;
                dynCam.targetTexture = left;
                try { pass.Render(dynCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { dynCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null && dynData.allowDynamicResolution,
                    "HDRP fails closed when allowDynamicResolution property has no setter and source has it enabled");
            }

            // 5. No-op / sticky setter that refuses to clear allowDynamicResolution fails closed.
            using (var pass = new HighDefinitionCameraPass(
                typeof(StickySetterHdData).AssemblyQualifiedName,
                pipeline.GetType().FullName,
                typeof(PipelineEvents)))
            {
                var eyes = GetPrivateEyes(pass);
                var stickyCam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                stickyCam.AttachedComponents = new Component[] { new StickySetterHdData { allowDynamicResolution = true } };
                bool rejected = false;
                stickyCam.targetTexture = left;
                try { pass.Render(stickyCam, null, pipeline, 0); }
                catch (InvalidOperationException) { rejected = true; }
                finally { stickyCam.targetTexture = null; }
                assert(rejected && eyes[0] == null && eyes[1] == null,
                    "HDRP fails closed if private HDAdditionalCameraData refuses allowDynamicResolution=false");
            }

            // 6. Camera.allowDynamicResolution optional binding distinguishes absent API (admitted)
            //    from present-but-unbindable API (fails closed on Prepare).
            {
                bool absentPresent;
                Func<object, bool> absentGet;
                Action<object, bool> absentSet;
                assert(HighDefinitionCameraPass.TryBindOptionalBoolControl(
                    typeof(CameraWithoutDynResApi), "allowDynamicResolution",
                    out absentPresent, out absentGet, out absentSet) &&
                    !absentPresent && absentGet == null && absentSet == null,
                    "Absent Camera.allowDynamicResolution API is reported cleanly without bind failure");

                bool brokenPresent;
                Func<object, bool> brokenGet;
                Action<object, bool> brokenSet;
                assert(!HighDefinitionCameraPass.TryBindOptionalBoolControl(
                    typeof(CameraWithUnbindableDynResApi), "allowDynamicResolution",
                    out brokenPresent, out brokenGet, out brokenSet) &&
                    brokenPresent && brokenGet == null && brokenSet == null,
                    "Present but unbindable Camera.allowDynamicResolution API reports bind failure");

                using (var pass = new HighDefinitionCameraPass(
                    typeof(WritableFieldHdData).AssemblyQualifiedName,
                    pipeline.GetType().FullName,
                    typeof(PipelineEvents),
                    typeof(CameraWithUnbindableDynResApi)))
                {
                    var eyes = GetPrivateEyes(pass);
                    var cam = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1) };
                    cam.AttachedComponents = new Component[] { new WritableFieldHdData { allowDynamicResolution = false } };
                    bool rejected = false;
                    cam.targetTexture = left;
                    try { pass.Render(cam, null, pipeline, 0); }
                    catch (InvalidOperationException) { rejected = true; }
                    finally { cam.targetTexture = null; }
                    assert(rejected && eyes[0] == null && eyes[1] == null,
                        "HDRP fails closed when Camera.allowDynamicResolution API is present but unbindable");
                }
            }
        }
        finally
        {
            Camera.PipelineRender = previousRender;
            Application.unityVersion = previousVersion;
            GraphicsSettings.currentRenderPipeline = previousPipeline;
        }
    }

    sealed class CameraWithoutDynResApi { }

    sealed class CameraWithUnbindableDynResApi
    {
        public int allowDynamicResolution = 0;
    }
}
