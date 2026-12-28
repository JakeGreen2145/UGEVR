using System;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Ugevr
{
    // Both Unity 6 HDRP layouts use one Render() and one shared culling frustum.
    // SPI registers one pass with two views, multi-pass registers one per eye.
    internal sealed class HdrpXrLayout : IDisposable
    {
        [ThreadStatic] static HdrpXrLayout active;
        Camera activeCamera;
        readonly XrLayoutPasses passes;
        readonly object pipeline;
        readonly Harmony harmony;
        readonly string diagnostic;
        internal readonly bool SinglePass;

        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrReadHiddenAreaMesh", CallingConvention = CallingConvention.Cdecl)]
        static extern int ReadOpenVrHiddenArea(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);

        readonly Action<string> log;
        readonly bool useOcclusionMesh;
        readonly MethodInfo addCameraMethod;
        readonly MethodInfo addPassMethod;
        readonly MethodInfo isHdrDisplayOutputActiveGetter;
        readonly MethodInfo drawUiOverlayMethod;
        readonly MethodInfo renderScreenSpaceUiMethod;
        readonly MethodInfo createDefaultPassMethod;
        readonly MethodInfo addViewMethod;
        readonly MethodInfo releasePassMethod;
        readonly MethodInfo xrPassEnabledGet;
        readonly MethodInfo xrPassViewCountGet;
        readonly PropertyInfo textureXrMaxViewsProp;
        readonly PropertyInfo textureXrSlicesProp;
        readonly PropertyInfo xrSinglePassAllowedProp;
        readonly FieldInfo xrOcclusionMaterialField;
        readonly Type createInfoType;
        readonly FieldInfo ciRenderTarget;
        readonly FieldInfo ciRenderTargetDesc;
        readonly FieldInfo ciCullingParameters;
        readonly FieldInfo ciOcclusionMeshMaterial;
        readonly FieldInfo ciOcclusionMeshScale;
        readonly FieldInfo ciScaledWidth;
        readonly FieldInfo ciScaledHeight;
        readonly FieldInfo ciMultipassId;
        readonly FieldInfo ciCullingPassId;
        readonly FieldInfo ciIsLastCameraPass;
        readonly ConstructorInfo xrViewCtor;
        readonly int xrViewCtorArgCount;
        readonly MethodInfo tryGetCullingParamsMethod;
        readonly Type cullingParamsType;
        readonly PropertyInfo cpStereoViewProp;
        readonly PropertyInfo cpStereoProjProp;
        readonly PropertyInfo cpStereoSepProp;
        readonly PropertyInfo cpCullingOptionsProp;
        readonly PropertyInfo cpShadowDistanceProp;
        readonly Type cullingOptionsEnumType;
        readonly Func<int> getXrSlices;
        readonly ConstructorInfo rtiSliceCtor;

        RenderTexture stereoArray;
        object stereoArrayRti;
        object cachedCreateInfo;
        object cachedOcclusionMaterial;
        bool cachedCreateInfoValid;
        int occlusionPollCountdown;
        readonly object[] cullArgsBuf = new object[1];
        readonly object[] createPassArgBuf = new object[1];
        readonly object[] addViewArgBuf = new object[1];
        readonly object[] viewCtorArgs;
        readonly object[] addPassArgBuf = new object[2];
        readonly float[] unionViewBuf = new float[16];
        readonly float[] unionProjBuf = new float[16];
        readonly Mesh[] occlusionMeshes = new Mesh[2];
        readonly ulong[] occlusionVersions = new ulong[2];
        int savedMaxViews = 1;
        bool maxViewsApplied;
        bool savedSinglePassAllowed;
        bool singlePassAllowedSaved;
        int spiRenderedFrames;
        int rightEyeBlankStreak;
        int lastProbeCameraId;
        int referenceProbeCooldown;
        bool rightEyeSliceVerified;
        RenderTexture sliceProbeRt;
        RenderTexture sliceProbeRefRt;
        Texture2D sliceProbeTex;
        bool patched;
        bool faulted;
        bool loggedActive;

        public bool Ready => patched && !faulted;

        static ConstructorInfo ResolveXrViewCtor(Type xrViewType, out int argCount)
        {
            const BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            // Unity 6000.3+ (8 arguments: includes visibleMesh).
            var ctor8 = xrViewType.GetConstructor(anyInst, null, new[]
            {
                typeof(Matrix4x4), typeof(Matrix4x4), typeof(Matrix4x4), typeof(bool),
                typeof(Rect), typeof(Mesh), typeof(Mesh), typeof(int)
            }, null);
            if (ctor8 != null) { argCount = 8; return ctor8; }
            // Unity 6000.0-6000.2 (7 arguments: no visibleMesh parameter).
            var ctor7 = xrViewType.GetConstructor(anyInst, null, new[]
            {
                typeof(Matrix4x4), typeof(Matrix4x4), typeof(Matrix4x4), typeof(bool),
                typeof(Rect), typeof(Mesh), typeof(int)
            }, null);
            if (ctor7 != null) { argCount = 7; return ctor7; }
            // Unity 2022.3 (5 arguments: proj, view, viewport, occlusionMesh, textureArraySlice).
            var ctor5 = xrViewType.GetConstructor(anyInst, null, new[]
            {
                typeof(Matrix4x4), typeof(Matrix4x4),
                typeof(Rect), typeof(Mesh), typeof(int)
            }, null);
            if (ctor5 != null) { argCount = 5; return ctor5; }
            argCount = 0;
            return null;
        }

        static void FillXrViewArgs(object[] buf, int argCount, Matrix4x4 proj, Matrix4x4 view,
            Rect viewport, Mesh occlusionMesh, int textureArraySlice)
        {
            if (argCount == 5)
            {
                buf[0] = proj;
                buf[1] = view;
                buf[2] = viewport;
                buf[3] = occlusionMesh;
                buf[4] = textureArraySlice;
                return;
            }
            buf[0] = proj;
            buf[1] = view;
            buf[2] = view;
            buf[3] = false;
            buf[4] = viewport;
            buf[5] = occlusionMesh;
            if (argCount == 8)
            {
                buf[6] = null;
                buf[7] = textureArraySlice;
            }
            else
            {
                buf[6] = textureArraySlice;
            }
        }

        internal static HdrpStereoProbeInput ProbeCapability(object pipeline, bool spiRequested, bool multiPassRequested)
        {
            var input = new HdrpStereoProbeInput
            {
                IsUnity6 = HdrpStereoCapability.IsSupportedHdrpUnityVersion(Application.unityVersion),
                IsHdrp = pipeline != null &&
                    pipeline.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset",
                IsD3D11 = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11,
                Supports2DArray = SystemInfo.supports2DArrayTextures,
                SpiRequested = spiRequested,
                MultiPassRequested = multiPassRequested
            };
            if (!input.IsUnity6 || !input.IsHdrp || !input.IsD3D11)
                return input;

            try
            {
                var shaderConfig = Type.GetType("UnityEngine.Rendering.HighDefinition.ShaderConfig, Unity.RenderPipelines.HighDefinition.Config.Runtime", false);
                var maxViewsField = shaderConfig?.GetField("s_XrMaxViews", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (maxViewsField != null)
                    input.XrMaxViews = Convert.ToInt32(maxViewsField.GetValue(null));

                const BindingFlags pubStat = BindingFlags.Public | BindingFlags.Static;
                const BindingFlags pubInst = BindingFlags.Public | BindingFlags.Instance;
                var globalKeywordsProp = typeof(Shader).GetProperty("globalKeywords", pubStat);
                var keywordSpaceProp = typeof(Shader).GetProperty("keywordSpace", pubInst);
                if (globalKeywordsProp == null || keywordSpaceProp == null)
                    return input;

                var localSpaceType = keywordSpaceProp.PropertyType;
                var findKeywordMethod = localSpaceType.GetMethod("FindKeyword", pubInst, null, new[] { typeof(string) }, null);
                var localKeywordNamesProp = localSpaceType.GetProperty("keywordNames", pubInst);
                var localKeywordIsValidProp = findKeywordMethod?.ReturnType.GetProperty("isValid", pubInst);
                var globalElemType = globalKeywordsProp.PropertyType.GetElementType();
                var globalNameProp = globalElemType?.GetProperty("name", pubInst);
                if (globalNameProp == null || (findKeywordMethod == null && localKeywordNamesProp == null))
                    return input;

                input.KeywordApiAvailable = true;

                if (globalKeywordsProp.GetValue(null, null) is Array globals)
                {
                    for (int i = 0; i < globals.Length; ++i)
                    {
                        var gk = globals.GetValue(i);
                        if (gk != null && string.Equals(globalNameProp.GetValue(gk, null) as string,
                                HdrpStereoCapability.StereoInstancingKeyword, StringComparison.Ordinal))
                        {
                            input.HasGlobalStereoInstancingKeyword = true;
                            break;
                        }
                    }
                }

                bool ShaderHasStereoInstancing(Shader s)
                {
                    if (s == null) return false;
                    object space = keywordSpaceProp.GetValue(s, null);
                    if (space == null) return false;
                    if (findKeywordMethod != null && localKeywordIsValidProp != null)
                    {
                        object kw = findKeywordMethod.Invoke(space, new object[] { HdrpStereoCapability.StereoInstancingKeyword });
                        if (kw != null && (bool)localKeywordIsValidProp.GetValue(kw, null))
                            return true;
                    }
                    if (localKeywordNamesProp != null && localKeywordNamesProp.GetValue(space, null) is string[] names)
                    {
                        for (int i = 0; i < names.Length; ++i)
                            if (string.Equals(names[i], HdrpStereoCapability.StereoInstancingKeyword, StringComparison.Ordinal))
                                return true;
                    }
                    return false;
                }

                Shader defaultShader = null;
                var defaultShaderProp = pipeline.GetType().GetProperty("defaultShader", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (defaultShaderProp != null)
                    defaultShader = defaultShaderProp.GetValue(pipeline, null) as Shader;
                if (defaultShader == null)
                    defaultShader = Shader.Find("HDRP/Lit");
                if (defaultShader != null)
                {
                    input.HasDefaultShader = true;
                    input.DefaultShaderSupportsStereoInstancing = ShaderHasStereoInstancing(defaultShader);
                }

                var loaded = Resources.FindObjectsOfTypeAll<Shader>();
                if (loaded != null)
                {
                    int limit = Math.Min(loaded.Length, 512);
                    for (int i = 0; i < limit; ++i)
                    {
                        var s = loaded[i];
                        if (s == null || !HdrpStereoCapability.IsSceneShaderName(s.name)) continue;
                        if (defaultShader != null && (ReferenceEquals(s, defaultShader) ||
                            string.Equals(s.name, defaultShader.name, StringComparison.Ordinal)))
                            continue;
                        ++input.InspectedSceneShaders;
                        if (ShaderHasStereoInstancing(s))
                            ++input.StereoInstancingSceneShaders;
                    }
                }
            }
            catch
            {
                // Fail closed: leave KeywordApiAvailable/shader evidence false so SPI is not assumed.
                input.KeywordApiAvailable = false;
            }
            return input;
        }

        internal static HdrpXrLayout TryCreate(object asset, bool singlePass, bool useOcclusionMesh, Action<string> log)
        {
            var diagnostic = singlePass ? "HDRP_SPI" : "HDRP_MULTIPASS";
            try
            {
                if (asset == null || !UnityPipelineAccess.IsCurrent(asset)) return null;
                var renderer = new HdrpXrLayout(singlePass, useOcclusionMesh, log, diagnostic, asset);
                if (renderer.Ready) return renderer;
                renderer.Dispose();
            }
            catch (Exception ex)
            {
                log?.Invoke(diagnostic + "_UNAVAILABLE reason=" + ex.Message);
            }
            return null;
        }

        HdrpXrLayout(bool singlePass, bool useOcclusionMesh, Action<string> log, string diagnostic, object pipeline)
        {
            this.pipeline = pipeline;
            SinglePass = singlePass;
            this.diagnostic = diagnostic;
            harmony = new Harmony("dev.codex.unityvrinjector.hdrp." + (singlePass ? "spi" : "multipass"));
            passes = new XrLayoutPasses(singlePass, RegisterPass, ReleasePass);
            this.useOcclusionMesh = useOcclusionMesh;
            this.log = log;
            const BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags anyStat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            var coreAsm = Type.GetType("UnityEngine.Experimental.Rendering.XRSystem, Unity.RenderPipelines.Core.Runtime", true).Assembly;
            var xrSystemType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRSystem", true);
            var xrLayoutType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRLayout", true);
            var xrPassType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRPass", true);
            createInfoType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRPassCreateInfo", true);
            var xrViewType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRView", true);
            addCameraMethod = xrLayoutType.GetMethod("AddCamera", anyInst, null, new[] { typeof(Camera), typeof(bool) }, null);
            addPassMethod = xrLayoutType.GetMethod("AddPass", anyInst, null, new[] { typeof(Camera), xrPassType }, null);
            isHdrDisplayOutputActiveGetter = xrPassType.GetProperty("isHDRDisplayOutputActive", anyInst)?.GetGetMethod(true);
            var srcType = typeof(Camera).Assembly.GetType("UnityEngine.Rendering.ScriptableRenderContext", false);
            drawUiOverlayMethod = srcType?.GetMethod("DrawUIOverlay", anyInst, null, new[] { typeof(Camera) }, null);
            var hpType = pipeline.GetType().Assembly.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
            if (hpType != null)
            {
                foreach (var m in hpType.GetMethods(anyInst))
                    if (m.Name == "RenderScreenSpaceOverlayUI") { renderScreenSpaceUiMethod = m; break; }
            }
            createDefaultPassMethod = xrPassType.GetMethod("CreateDefault", anyStat, null, new[] { createInfoType }, null);
            addViewMethod = xrPassType.GetMethod("AddView", anyInst, null, new[] { xrViewType }, null);
            releasePassMethod = xrPassType.GetMethod("Release", anyInst, null, Type.EmptyTypes, null);
            xrPassEnabledGet = xrPassType.GetProperty("enabled", anyInst)?.GetGetMethod(true);
            xrPassViewCountGet = xrPassType.GetProperty("viewCount", anyInst)?.GetGetMethod(true);

            if (singlePass)
            {
                var textureXrType = coreAsm.GetType("UnityEngine.Rendering.TextureXR", true);
                textureXrMaxViewsProp = textureXrType.GetProperty("maxViews", anyStat);
                textureXrSlicesProp = textureXrType.GetProperty("slices", anyStat);
                var slicesGet = textureXrSlicesProp?.GetGetMethod(true);
                if (slicesGet != null)
                    getXrSlices = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), slicesGet, false);
                xrSinglePassAllowedProp = xrSystemType.GetProperty("singlePassAllowed", anyStat);
                rtiSliceCtor = typeof(RenderTargetIdentifier).GetConstructor(new[]
                {
                    typeof(Texture), typeof(int), typeof(CubemapFace), typeof(int)
                });

                if (textureXrMaxViewsProp == null || rtiSliceCtor == null) return;
            }
            xrOcclusionMaterialField = xrSystemType.GetField("s_OcclusionMeshMaterial", anyStat);

            ciRenderTarget = createInfoType.GetField("renderTarget", anyInst);
            ciRenderTargetDesc = createInfoType.GetField("renderTargetDesc", anyInst);
            ciCullingParameters = createInfoType.GetField("cullingParameters", anyInst);
            ciOcclusionMeshMaterial = createInfoType.GetField("occlusionMeshMaterial", anyInst);
            ciOcclusionMeshScale = createInfoType.GetField("occlusionMeshScale", anyInst);
            ciScaledWidth = createInfoType.GetField("renderTargetScaledWidth", anyInst);
            ciScaledHeight = createInfoType.GetField("renderTargetScaledHeight", anyInst);
            ciMultipassId = createInfoType.GetField("multipassId", anyInst);
            ciCullingPassId = createInfoType.GetField("cullingPassId", anyInst);
            ciIsLastCameraPass = createInfoType.GetField("isLastCameraPass", anyInst);

            xrViewCtor = ResolveXrViewCtor(xrViewType, out xrViewCtorArgCount);
            if (xrViewCtorArgCount > 0) viewCtorArgs = new object[xrViewCtorArgCount];

            foreach (var m in typeof(Camera).GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (m.Name != "TryGetCullingParameters") continue;
                var ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].IsOut && ps[0].ParameterType.IsByRef &&
                    ps[0].ParameterType.GetElementType().Name == "ScriptableCullingParameters")
                {
                    tryGetCullingParamsMethod = m;
                    cullingParamsType = ps[0].ParameterType.GetElementType();
                    break;
                }
            }

            if (cullingParamsType != null)
            {
                cpStereoViewProp = cullingParamsType.GetProperty("stereoViewMatrix", anyInst);
                cpStereoProjProp = cullingParamsType.GetProperty("stereoProjectionMatrix", anyInst);
                cpStereoSepProp = cullingParamsType.GetProperty("stereoSeparationDistance", anyInst);
                cpCullingOptionsProp = cullingParamsType.GetProperty("cullingOptions", anyInst);
                cpShadowDistanceProp = cullingParamsType.GetProperty("shadowDistance", anyInst);
                cullingOptionsEnumType = cpCullingOptionsProp?.PropertyType;
            }

            if (addCameraMethod == null || addPassMethod == null || createDefaultPassMethod == null ||
                addViewMethod == null || releasePassMethod == null || xrPassEnabledGet == null ||
                xrPassViewCountGet == null ||
                ciRenderTarget == null || ciRenderTargetDesc == null || ciCullingParameters == null ||
                xrViewCtor == null || viewCtorArgs == null || tryGetCullingParamsMethod == null)
                return;

            try
            {
                Patch(addCameraMethod, nameof(OnAddCamera));
                Patch(isHdrDisplayOutputActiveGetter, nameof(OnIsHdrDisplayOutputActive));
                Patch(drawUiOverlayMethod, nameof(OnDrawUiOverlay));
                Patch(renderScreenSpaceUiMethod, nameof(OnRenderScreenSpaceOverlayUI));
                patched = true;
                log?.Invoke(diagnostic + "_INSTALLED occlusionMesh=" + useOcclusionMesh +
                    " suppressUi=" + (renderScreenSpaceUiMethod != null));
            }
            catch
            {
                try { harmony.UnpatchSelf(); } catch { }
                throw;
            }
        }

        void Patch(MethodInfo target, string name)
        {
            if (target == null) return;
            var prefix = typeof(HdrpXrLayout).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        }

        static bool OnAddCamera(object __instance, Camera camera, bool enableXR)
        {
            if (active == null || !ReferenceEquals(camera, active.activeCamera)) return true;
            active.passes.Register(__instance);
            return false;
        }

        void RegisterPass(object layout, object pass)
        {
            addPassArgBuf[0] = activeCamera;
            addPassArgBuf[1] = pass;
            addPassMethod.Invoke(layout, addPassArgBuf);
        }

        void ReleasePass(object pass) => releasePassMethod.Invoke(pass, null);

        static bool OnDrawUiOverlay(Camera camera) => active == null || !ReferenceEquals(camera, active.activeCamera);
        static bool OnRenderScreenSpaceOverlayUI() => active == null;

        static bool OnIsHdrDisplayOutputActive(ref bool __result)
        {
            if (active == null) return true;
            __result = false;
            return false;
        }

        void EnsureTarget(RenderTexture eye)
        {
            if (stereoArray != null && stereoArray.IsCreated() &&
                stereoArray.width == eye.width && stereoArray.height == eye.height &&
                stereoArray.format == eye.format && stereoArray.sRGB == eye.sRGB)
                return;
            if (stereoArray != null)
            {
                stereoArray.Release();
                Object.Destroy(stereoArray);
                stereoArray = null;
            }
            var rt = new RenderTexture(eye.width, eye.height, 0, eye.format,
                eye.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            rt.dimension = TextureDimension.Tex2DArray;
            rt.volumeDepth = 2;
            rt.antiAliasing = 1;
            rt.useMipMap = false;
            rt.autoGenerateMips = false;
            if (!rt.Create())
            {
                Object.Destroy(rt);
                throw new InvalidOperationException("Cannot allocate HDRP SPI Texture2DArray target.");
            }
            stereoArray = rt;
            stereoArrayRti = rtiSliceCtor.Invoke(new object[] { stereoArray, 0, CubemapFace.Unknown, -1 });
            cachedCreateInfoValid = false;
        }

        void PrepareArray(RenderTexture leftEye)
        {
            EnsureTarget(leftEye);
            if (!maxViewsApplied)
            {
                if (getXrSlices != null) savedMaxViews = getXrSlices();
                else if (textureXrSlicesProp != null) savedMaxViews = Convert.ToInt32(textureXrSlicesProp.GetValue(null, null));
                maxViewsApplied = true;
                textureXrMaxViewsProp.SetValue(null, 2, null);
            }
            else
            {
                int slices = getXrSlices != null ? getXrSlices()
                    : (textureXrSlicesProp != null ? Convert.ToInt32(textureXrSlicesProp.GetValue(null, null)) : 2);
                if (slices < 2) textureXrMaxViewsProp.SetValue(null, 2, null);
            }
            if (xrSinglePassAllowedProp != null)
            {
                if (!singlePassAllowedSaved)
                {
                    savedSinglePassAllowed = Convert.ToBoolean(xrSinglePassAllowedProp.GetValue(null, null));
                    singlePassAllowedSaved = true;
                }
                xrSinglePassAllowedProp.SetValue(null, true, null);
            }
        }

        object CreateInfo(RenderTexture target, int eye)
        {
            var material = ciOcclusionMeshMaterial == null ? null : xrOcclusionMaterialField?.GetValue(null);
            if (SinglePass && cachedCreateInfoValid && ReferenceEquals(material, cachedOcclusionMaterial))
                return cachedCreateInfo;
            object info = Activator.CreateInstance(createInfoType);
            ciRenderTarget.SetValue(info, SinglePass ? stereoArrayRti : (object)new RenderTargetIdentifier(target));
            ciRenderTargetDesc.SetValue(info, target.descriptor);
            if (material != null) ciOcclusionMeshMaterial.SetValue(info, material);
            ciOcclusionMeshScale?.SetValue(info, 1f);
            ciScaledWidth?.SetValue(info, target.width);
            ciScaledHeight?.SetValue(info, target.height);
            ciMultipassId?.SetValue(info, eye);
            ciCullingPassId?.SetValue(info, 0);
            // Only the final pass closes HDRP's EndCameraRendering callbacks.
            ciIsLastCameraPass?.SetValue(info, SinglePass || eye == 1);
            if (SinglePass)
            {
                cachedCreateInfo = info;
                cachedOcclusionMaterial = material;
                cachedCreateInfoValid = true;
            }
            return info;
        }

        object CreatePass(RenderTexture target, int eye, object cullParams)
        {
            var info = CreateInfo(target, eye);
            ciCullingParameters.SetValue(info, cullParams);
            createPassArgBuf[0] = info;
            var pass = createDefaultPassMethod.Invoke(null, createPassArgBuf);
            passes.Own(pass);
            return pass;
        }

        void AddView(object pass, RenderTexture target, Matrix4x4 projection, Matrix4x4 view, Mesh mesh, int slice)
        {
            FillXrViewArgs(viewCtorArgs, xrViewCtorArgCount, projection, view,
                new Rect(0, 0, target.width, target.height), mesh, slice);
            addViewArgBuf[0] = xrViewCtor.Invoke(viewCtorArgs);
            addViewMethod.Invoke(pass, addViewArgBuf);
        }

        void ValidatePass(object pass)
        {
            if (!(bool)xrPassEnabledGet.Invoke(pass, null))
                throw new InvalidOperationException("xr_pass_disabled");
            if ((int)xrPassViewCountGet.Invoke(pass, null) != (SinglePass ? 2 : 1))
                throw new InvalidOperationException("xr_pass_view_count_mismatch");
        }

        unsafe Mesh PrepareOcclusionMesh(int eye)
        {
            if (!useOcclusionMesh) return null;
            int count;
            ulong version;
            if (ReadOpenVrHiddenArea(eye, IntPtr.Zero, 0, out count, out version) != 1 || version == 0)
                return null;
            if (version == occlusionVersions[eye])
                return occlusionMeshes[eye];
            if (occlusionMeshes[eye] != null)
            {
                Object.Destroy(occlusionMeshes[eye]);
                occlusionMeshes[eye] = null;
            }
            occlusionVersions[eye] = version;
            if (count <= 0 || count > 65532 || count % 3 != 0) return null;
            var xy = new float[count * 2];
            fixed (float* p = xy)
            {
                int written;
                ulong current;
                if (ReadOpenVrHiddenArea(eye, (IntPtr)p, count, out written, out current) != 1 ||
                    current != version || written != count) return null;
            }
            var verts = new Vector3[count];
            var indices = new int[count];
            for (int i = 0; i < count; ++i)
            {
                float u = (xy[i * 2] + 1f) * 0.5f;
                float v = (xy[i * 2 + 1] + 1f) * 0.5f;
                if (!(Math.Abs(u) < float.PositiveInfinity && Math.Abs(v) < float.PositiveInfinity)) return null;
                verts[i] = new Vector3(u, v, 0f);
                indices[i] = i;
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "UGEVR XR Occlusion " + eye };
            mesh.vertices = verts;
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            occlusionMeshes[eye] = mesh;
            return mesh;
        }

        static EyeFrustum ExtractEyeFrustum(Matrix4x4 proj, float near, float far)
        {
            double l = near * (-1.0 + proj.m02) / proj.m00;
            double r = near * (1.0 + proj.m02) / proj.m00;
            double b = near * (-1.0 + proj.m12) / proj.m11;
            double t = near * (1.0 + proj.m12) / proj.m11;
            return new EyeFrustum(l, r, b, t, near, far);
        }

        static Matrix4x4 MatrixFromColumnMajor(float[] m)
        {
            var r = new Matrix4x4();
            r.m00 = m[0];  r.m10 = m[1];  r.m20 = m[2];  r.m30 = m[3];
            r.m01 = m[4];  r.m11 = m[5];  r.m21 = m[6];  r.m31 = m[7];
            r.m02 = m[8];  r.m12 = m[9];  r.m22 = m[10]; r.m32 = m[11];
            r.m03 = m[12]; r.m13 = m[13]; r.m23 = m[14]; r.m33 = m[15];
            return r;
        }

        internal static void BuildConservativeStereoUnion(
            RigidPose leftPose, Matrix4x4 leftProj,
            RigidPose rightPose, Matrix4x4 rightProj,
            float near, float far,
            float[] viewBuf16, float[] projBuf16,
            out Matrix4x4 unionView, out Matrix4x4 unionProj)
        {
            var leftFrustum = ExtractEyeFrustum(leftProj, near, far);
            var rightFrustum = ExtractEyeFrustum(rightProj, near, far);
            var union = StereoUnionFrustumBuilder.Build(leftPose, leftFrustum, rightPose, rightFrustum);
            union.WriteViewMatrix(viewBuf16);
            union.WriteProjectionMatrix(projBuf16);
            unionView = MatrixFromColumnMajor(viewBuf16);
            unionProj = MatrixFromColumnMajor(projBuf16);
        }

        static Matrix4x4 ComputeWorldToCameraMatrix(Vector3 pos, Quaternion rot)
        {
            Matrix4x4 m = Matrix4x4.TRS(pos, rot, Vector3.one).inverse;
            m.m20 = -m.m20; m.m21 = -m.m21; m.m22 = -m.m22; m.m23 = -m.m23;
            return m;
        }

        internal bool RenderStereoPair(
            Camera camera,
            RenderTexture leftEye,
            RenderTexture rightEye,
            RigidPose leftPose, Vector3 leftPos, Quaternion leftRot, Matrix4x4 leftProj,
            RigidPose rightPose, Vector3 rightPos, Quaternion rightRot, Matrix4x4 rightProj,
            bool stripShadowCulling,
            bool stripProbeCulling,
            IntPtr timingEvent,
            bool measurePair,
            Action recordOwnedPose)
        {
            if (!Ready || camera == null || leftEye == null || rightEye == null) return false;
            if (active != null || !UnityPipelineAccess.IsCurrent(pipeline)) return false;
            try
            {
                if (SinglePass) PrepareArray(leftEye);
                var leftView = ComputeWorldToCameraMatrix(leftPos, leftRot);
                var rightView = ComputeWorldToCameraMatrix(rightPos, rightRot);
                float ipd = Vector3.Distance(leftPos, rightPos);
                BuildConservativeStereoUnion(
                    leftPose, leftProj, rightPose, rightProj,
                    camera.nearClipPlane, camera.farClipPlane,
                    unionViewBuf, unionProjBuf,
                    out Matrix4x4 unionView, out Matrix4x4 unionProj);

                camera.worldToCameraMatrix = unionView;
                camera.projectionMatrix = unionProj;
                // Single-viewpoint occlusion culling can discard objects visible around an occluder
                // to Left/Right eye parallax; disable it during shared-cull stereo (restored by scope).
                camera.useOcclusionCulling = false;
                camera.rect = new Rect(0, 0, 1, 1);
                camera.targetTexture = null;
                recordOwnedPose?.Invoke();

                cullArgsBuf[0] = null;
                if (!(bool)tryGetCullingParamsMethod.Invoke(camera, cullArgsBuf))
                    return false;
                object cullParams = cullArgsBuf[0];
                cpStereoViewProp?.SetValue(cullParams, unionView, null);
                cpStereoProjProp?.SetValue(cullParams, unionProj, null);
                cpStereoSepProp?.SetValue(cullParams, ipd, null);
                if (stripShadowCulling && cpShadowDistanceProp != null)
                    cpShadowDistanceProp.SetValue(cullParams, 0f, null);
                if ((stripShadowCulling || stripProbeCulling) && cpCullingOptionsProp != null && cullingOptionsEnumType != null)
                {
                    int opts = Convert.ToInt32(cpCullingOptionsProp.GetValue(cullParams, null));
                    if (stripShadowCulling) opts &= ~64; // CullingOptions.ShadowCasters
                    if (stripProbeCulling) opts &= ~8;   // CullingOptions.NeedsReflectionProbes
                    cpCullingOptionsProp.SetValue(cullParams, Enum.ToObject(cullingOptionsEnumType, opts), null);
                }

                Mesh occ0, occ1;
                if (useOcclusionMesh && (occlusionPollCountdown <= 0 || occlusionVersions[0] == 0))
                {
                    occ0 = PrepareOcclusionMesh(0);
                    occ1 = PrepareOcclusionMesh(1);
                    occlusionPollCountdown = 120;
                }
                else
                {
                    --occlusionPollCountdown;
                    occ0 = useOcclusionMesh ? occlusionMeshes[0] : null;
                    occ1 = useOcclusionMesh ? occlusionMeshes[1] : null;
                }
                using (passes)
                {
                    var firstTarget = SinglePass ? stereoArray : leftEye;
                    var secondTarget = SinglePass ? stereoArray : rightEye;
                    var first = CreatePass(firstTarget, 0, cullParams);
                    AddView(first, firstTarget, leftProj, leftView, occ0, 0);
                    if (!SinglePass) ValidatePass(first);
                    var last = SinglePass ? first : CreatePass(secondTarget, 1, cullParams);
                    AddView(last, secondTarget, rightProj, rightView, occ1, SinglePass ? 1 : 0);
                    ValidatePass(last);

                    active = this;
                    activeCamera = camera;
                    try
                    {
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 9);
                        camera.Render();
                        if (!UnityPipelineAccess.IsCurrent(pipeline)) return false;
                        if (measurePair)
                            for (int i = 10; i <= 12; ++i) GL.IssuePluginEvent(timingEvent, i);
                        if (SinglePass && passes.Complete)
                        {
                            Graphics.CopyTexture(stereoArray, 0, 0, leftEye, 0, 0);
                            Graphics.CopyTexture(stereoArray, 1, 0, rightEye, 0, 0);
                        }
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 13);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 14);
                    }
                    finally
                    {
                        active = null;
                        activeCamera = null;
                        addPassArgBuf[0] = addPassArgBuf[1] = null;
                    }
                    if (!passes.Complete)
                        throw new InvalidOperationException("xr_layout_not_registered");
                }

                if (SinglePass && !VerifyRightEyeSliceRendered(camera, leftEye, rightEye)) return false;
                if (!loggedActive)
                {
                    loggedActive = true;
                    log?.Invoke(SinglePass
                        ? "HDRP_SPI_ACTIVE resolution=" + stereoArray.width + "x" + stereoArray.height +
                            " occlusionMesh=" + (occ0 != null && occ1 != null)
                        : "HDRP_MULTIPASS_ACTIVE width=" + leftEye.width + " height=" + leftEye.height +
                            " occlusion=" + (occ0 != null && occ1 != null));
                }
                return true;
            }
            catch (Exception ex)
            {
                faulted = true;
                log?.Invoke(diagnostic + "_FALLBACK reason=" + (ex.InnerException?.Message ?? ex.Message));
                return false;
            }
        }

        // Fail-closed runtime verification that compiled STEREO_INSTANCING_ON variants actually
        // rasterize slice 1. Samples BOTH eyes on every SPI frame until verified:
        // - If left rendered content while right is blank/uniform, immediately fails closed BEFORE
        //   submitting so the caller promotes Multi-Pass XRLayout on the same frame (0 blank submits).
        // - If both eyes remain blank/uniform for 3 frames on the same camera, runs a throttled
        //   unpatched reference render into a separate probe texture (never overwriting leftEye) to
        //   distinguish genuine black loading/splash frames from broken SPI rendering; if the
        //   reference camera produces content while SPI produced uniform eyes, fails closed.
        // - Once right-eye rendering is proven once, probe resources are disposed (0 steady-state cost).
        bool VerifyRightEyeSliceRendered(Camera camera, RenderTexture leftEye, RenderTexture rightEye)
        {
            if (rightEyeSliceVerified) return true;
            ++spiRenderedFrames;
            try
            {
                int camId = camera != null ? camera.GetInstanceID() : 0;
                if (camId != lastProbeCameraId)
                {
                    lastProbeCameraId = camId;
                    rightEyeBlankStreak = 0;
                    referenceProbeCooldown = 0;
                }

                if (sliceProbeRt == null)
                {
                    sliceProbeRt = new RenderTexture(8, 8, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    if (!sliceProbeRt.Create())
                        throw new InvalidOperationException("slice_probe_rt_create_failed");
                }
                if (sliceProbeTex == null)
                    sliceProbeTex = new Texture2D(8, 8, TextureFormat.RGBA32, false);

                bool leftHasContent = SampleHasRenderedContent(leftEye);
                bool rightHasContent = SampleHasRenderedContent(rightEye);
                if (rightHasContent)
                {
                    rightEyeSliceVerified = true;
                    DisposeSliceProbe();
                    log?.Invoke("HDRP_SPI_RIGHT_EYE_VERIFIED frames=" + spiRenderedFrames);
                    return true;
                }
                if (leftHasContent)
                {
                    faulted = true;
                    DisposeSliceProbe();
                    log?.Invoke("HDRP_SPI_FALLBACK reason=right_eye_slice_unrendered");
                    return false;
                }
                ++rightEyeBlankStreak;
                if (rightEyeBlankStreak < 3)
                    return true;

                if (referenceProbeCooldown > 0)
                {
                    --referenceProbeCooldown;
                    return true;
                }
                referenceProbeCooldown = 30;

                if (camera == null)
                    throw new InvalidOperationException("slice_probe_camera_null");
                if (sliceProbeRefRt == null || !sliceProbeRefRt.IsCreated())
                {
                    if (sliceProbeRefRt != null)
                    {
                        sliceProbeRefRt.Release();
                        Object.Destroy(sliceProbeRefRt);
                    }
                    sliceProbeRefRt = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    if (!sliceProbeRefRt.Create())
                        throw new InvalidOperationException("slice_probe_ref_rt_create_failed");
                }

                var savedTarget = camera.targetTexture;
                bool refHasContent;
                try
                {
                    camera.targetTexture = sliceProbeRefRt;
                    camera.Render();
                    refHasContent = SampleHasRenderedContent(sliceProbeRefRt);
                }
                finally
                {
                    if (camera != null) camera.targetTexture = savedTarget;
                }

                if (refHasContent)
                {
                    faulted = true;
                    DisposeSliceProbe();
                    log?.Invoke("HDRP_SPI_FALLBACK reason=spi_unverified_uniform_eyes");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                faulted = true;
                DisposeSliceProbe();
                log?.Invoke("HDRP_SPI_FALLBACK reason=slice_probe_failed:" + ex.Message);
                return false;
            }
        }

        bool SampleHasRenderedContent(RenderTexture source)
        {
            var prevActive = RenderTexture.active;
            try
            {
                Graphics.Blit(source, sliceProbeRt);
                RenderTexture.active = sliceProbeRt;
                sliceProbeTex.ReadPixels(new Rect(0, 0, 8, 8), 0, 0, false);
                var pixels = sliceProbeTex.GetPixels32();
                byte minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
                bool nonBlack = false;
                for (int i = 0; i < pixels.Length; ++i)
                {
                    var p = pixels[i];
                    if (p.r > 3 || p.g > 3 || p.b > 3) nonBlack = true;
                    if (p.r < minR) minR = p.r; if (p.r > maxR) maxR = p.r;
                    if (p.g < minG) minG = p.g; if (p.g > maxG) maxG = p.g;
                    if (p.b < minB) minB = p.b; if (p.b > maxB) maxB = p.b;
                }
                bool hasVariance = (maxR - minR) >= 4 || (maxG - minG) >= 4 || (maxB - minB) >= 4;
                return nonBlack && hasVariance;
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        void DisposeSliceProbe()
        {
            if (sliceProbeRt != null)
            {
                sliceProbeRt.Release();
                Object.Destroy(sliceProbeRt);
                sliceProbeRt = null;
            }
            if (sliceProbeRefRt != null)
            {
                sliceProbeRefRt.Release();
                Object.Destroy(sliceProbeRefRt);
                sliceProbeRefRt = null;
            }
            if (sliceProbeTex != null)
            {
                Object.Destroy(sliceProbeTex);
                sliceProbeTex = null;
            }
        }

        public void Dispose()
        {
            DisposeSliceProbe();
            if (patched)
            {
                try { harmony.UnpatchSelf(); } catch { }
                patched = false;
            }
            if (maxViewsApplied && textureXrMaxViewsProp != null)
            {
                try { textureXrMaxViewsProp.SetValue(null, Math.Max(1, savedMaxViews), null); }
                catch { }
                maxViewsApplied = false;
            }
            if (singlePassAllowedSaved && xrSinglePassAllowedProp != null)
            {
                try { xrSinglePassAllowedProp.SetValue(null, savedSinglePassAllowed, null); }
                catch { }
                singlePassAllowedSaved = false;
            }
            for (int i = 0; i < 2; ++i)
            {
                if (occlusionMeshes[i] != null) Object.Destroy(occlusionMeshes[i]);
                occlusionMeshes[i] = null;
                occlusionVersions[i] = 0;
            }
            if (stereoArray != null)
            {
                stereoArray.Release();
                Object.Destroy(stereoArray);
                stereoArray = null;
            }
        }
    }
}
