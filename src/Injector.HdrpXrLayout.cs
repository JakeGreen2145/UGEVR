using System;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Ugevr
{
    // Shared SRP renderer. The legacy Frame entry points keep their existing
    // profile, timing, hidden-area mesh and fallback contract.
    internal sealed class HdrpXrLayout : IXrLayoutRenderer
    {
        [ThreadStatic] static HdrpXrLayout active;
        static HdrpXrLayout installed;
        Camera activeCamera;
        XrLayoutPasses passes;
        readonly object pipeline;
        readonly SrpHookSet hooks;
        readonly string diagnostic;
        readonly bool coordinated, universal;
        readonly SrpCoordinatorRuntimeHost host;
        readonly SrpOcclusionAdmission frameAdmission;
        readonly XrLayoutBindings bindings;
        readonly Func<bool> displayActive;
        Exception registrationError;
        public bool SinglePass { get; private set; }
        public SrpXrLayoutStereoMode Mode => !Ready ? SrpXrLayoutStereoMode.FallbackSingleContext :
            SrpSinglePassStereoCapabilityDetector.SliceDecision(SinglePass && slicesVerified).Mode;

        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrReadHiddenAreaMesh", CallingConvention = CallingConvention.Cdecl)]
        static extern int ReadOpenVrHiddenArea(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);

        readonly Action<string> log;
        readonly bool useOcclusionMesh;
        readonly Func<int> getXrSlices;
        readonly Action<int> setMaxViews;
        readonly Func<bool> getSinglePass;
        readonly Action<bool> setSinglePass;
        RenderTexture stereoArray;
        RenderTargetIdentifier stereoArrayRti = default;
        int occlusionPollCountdown;
        readonly float[] unionViewBuf = new float[16];
        readonly float[] unionProjBuf = new float[16];
        readonly Mesh[] occlusionMeshes = new Mesh[2];
        readonly ulong[] occlusionVersions = new ulong[2];
        int savedMaxViews = 1;
        bool maxViewsApplied;
        bool savedSinglePassAllowed;
        bool singlePassAllowedSaved;
        bool slicesVerified;
        RenderTexture sliceProbeRt;
        Texture2D sliceProbeTex;
        bool patched;
        bool faulted;
        bool loggedActive;

        public bool Ready => patched && !faulted;

        internal static HdrpStereoProbeInput ProbeCapability(object pipeline, bool spiRequested, bool multiPassRequested)
        {
            var request = SrpSinglePassStereoCapabilityDetector.ReadRequest();
            if (request == XrLayoutRequest.Off || request == XrLayoutRequest.Invalid)
                spiRequested = multiPassRequested = false;
            if (request == XrLayoutRequest.Multipass) { spiRequested = false; multiPassRequested = true; }
            if (request == XrLayoutRequest.Spi) spiRequested = multiPassRequested = true;
            var input = new HdrpStereoProbeInput
            {
                IsUnity6 = HdrpStereoCapability.IsSupportedHdrpUnityVersion(Application.unityVersion),
                IsHdrp = pipeline != null &&
                    pipeline.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset",
                IsD3D11 = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11,
#if UGEVR_UNITY53
                Supports2DArray = false,
#else
                Supports2DArray = SystemInfo.supports2DArrayTextures && SystemInfo.supportsInstancing,
#endif
                SpiRequested = spiRequested,
                MultiPassRequested = multiPassRequested
            };
            if (!input.IsUnity6 || !input.IsHdrp || !input.IsD3D11)
                return input;

            return HdrpStereoCapability.FrameProbe(ProbeShaders(pipeline, input, false));
        }

        static HdrpStereoProbeInput ProbeShaders(object pipeline, HdrpStereoProbeInput input, bool universal)
        {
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
                    defaultShader = Shader.Find(universal ? "Universal Render Pipeline/Lit" : "HDRP/Lit");
                if (defaultShader != null)
                {
                    input.HasDefaultShader = true;
                    input.DefaultShaderSupportsStereoInstancing = ShaderHasStereoInstancing(defaultShader);
                }

                var loaded = Resources.FindObjectsOfTypeAll<Shader>();
                if (loaded != null)
                {
                    int limit = loaded.Length;
                    for (int i = 0; i < limit; ++i)
                    {
                        var s = loaded[i];
                        if (s == null || !HdrpStereoCapability.IsSceneShaderName(s.name)) continue;
                        if (ReferenceEquals(s, defaultShader)) continue;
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

        internal static HdrpXrLayout TryCreateCoordinated(object asset, SrpCoordinatorRuntimeHost host, Action<string> log)
        {
            if (!host.Config.AllowSharedLayout || asset == null || installed != null || !UnityPipelineAccess.IsCurrent(asset)) return null;
            var request = SrpSinglePassStereoCapabilityDetector.ReadRequest();
            var kind = SrpPipelineClassifier.ClassifyAsset(asset);
            bool universal = kind == RenderPipelineKind.Universal;
            string version = Application.unityVersion, api = SystemInfo.graphicsDeviceType.ToString();
            bool frame = IntPtr.Size == 8 && UnifiedPerformancePreset.IsFrameArm64Session();
            bool desktop = !frame && IntPtr.Size == 8 && Application.platform == RuntimePlatform.WindowsPlayer &&
                string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "AMD64", StringComparison.OrdinalIgnoreCase);
            XrLayoutDecision Decide(bool bound, bool arrays, bool keywords) =>
                SrpSinglePassStereoCapabilityDetector.DecideLayout(request, kind, version, desktop, frame,
                    api, bound, arrays, keywords, false);
            var decision = Decide(true, false, false);
            HdrpXrLayout result = null;
            if (decision.Mode != SrpXrLayoutStereoMode.FallbackSingleContext)
            {
#if UGEVR_UNITY53
                bool arrays = false;
#else
                const CopyTextureSupport copy = CopyTextureSupport.Basic | CopyTextureSupport.DifferentTypes;
                bool arrays = request != XrLayoutRequest.Multipass && SystemInfo.supportsInstancing &&
                    SystemInfo.supports2DArrayTextures && (SystemInfo.copyTextureSupport & copy) == copy;
#endif
                bool keywords = false;
                if (arrays)
                {
                    var probe = ProbeShaders(asset, default, universal);
                    keywords = SrpSinglePassStereoCapabilityDetector.CanProbeSlices(kind, probe);
                }
                try
                {
                    result = new HdrpXrLayout(keywords, false, log, "SRP_XRLAYOUT", asset, host, universal);
                    decision = Decide(true, arrays && (!keywords || result.SinglePass), keywords);
                }
                catch (Exception ex)
                {
                    string reason = (ex.InnerException ?? ex).Message;
                    decision = reason == "urp_xr_display_unavailable"
                        ? new XrLayoutDecision(SrpXrLayoutStereoMode.FallbackSingleContext, reason)
                        : Decide(false, false, false);
                    log?.Invoke("SRP_XRLAYOUT binding=" + reason);
                }
            }
            log?.Invoke("SRP_XRLAYOUT pipeline=" + kind + " requested=" + request +
                " mode=" + decision.Mode + " reason=" + decision.Reason);
            return result;
        }

        HdrpXrLayout(bool singlePass, bool useOcclusionMesh, Action<string> log, string diagnostic, object pipeline,
            SrpCoordinatorRuntimeHost host = null, bool universal = false)
        {
            if (installed != null) throw new InvalidOperationException("xr_layout_already_owned");
            this.pipeline = pipeline;
            this.host = host;
            coordinated = host != null;
            if (!coordinated) frameAdmission = new SrpOcclusionAdmission();
            this.universal = universal;
            this.diagnostic = diagnostic;
            this.useOcclusionMesh = useOcclusionMesh;
            this.log = log;
            const BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags anyStat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var system = Type.GetType("UnityEngine.Experimental.Rendering.XRSystem, Unity.RenderPipelines.Core.Runtime", true);
            var core = system.Assembly;
            Type Xr(string name) => core.GetType("UnityEngine.Experimental.Rendering." + name, true);
            var asm = pipeline.GetType().Assembly;
            var urpPass = universal ? asm.GetType("UnityEngine.Rendering.Universal.XRPassUniversal", true) : null;
            bindings = XrLayoutBindings.Bind(system, Xr("XRLayout"), Xr("XRPass"), Xr("XRPassCreateInfo"), Xr("XRView"),
                typeof(Camera).Assembly.GetType("UnityEngine.Rendering.ScriptableCullingParameters", true), urpPass);
            if (coordinated)
                displayActive = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),
                    system.GetProperty("displayActive", anyStat).GetGetMethod(true));
            if (singlePass)
            {
                try
                {
                    var texture = core.GetType("UnityEngine.Rendering.TextureXR", true);
                    getXrSlices = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), texture.GetProperty("slices", anyStat).GetGetMethod(true));
                    setMaxViews = (Action<int>)Delegate.CreateDelegate(typeof(Action<int>), texture.GetProperty("maxViews", anyStat).GetSetMethod(true));
                    var allowed = system.GetProperty("singlePassAllowed", anyStat);
                    getSinglePass = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), allowed.GetGetMethod(true));
                    setSinglePass = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), allowed.GetSetMethod(true));
                    SinglePass = true;
                }
                catch { if (!coordinated) throw; }
            }
            passes = new XrLayoutPasses(SinglePass, RegisterPass, bindings.Release);
            hooks = new SrpHookSet(null, "xrlayout.passes");
            try
            {
                Patch(bindings.AddCamera, nameof(OnAddCamera));
                foreach (var start in bindings.Starts) Patch(start, nameof(OnStartSinglePass));
                hooks.Patch(bindings.EndLayout, postfix: Callback(nameof(OnEndLayout)));
                if (!coordinated)
                {
                    var hp = asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                    if (hp != null)
                        foreach (var method in hp.GetMethods(anyInst))
                            if (method.Name == "RenderScreenSpaceOverlayUI" && method.ReturnType == typeof(void))
                            { Patch(method, nameof(OnRenderScreenSpaceOverlayUI)); break; }
                }
                installed = this;
                patched = true;
                log?.Invoke(diagnostic + "_INSTALLED occlusionMesh=" + useOcclusionMesh);
            }
            catch { Dispose(); throw; }
        }

        static MethodInfo Callback(string name) => typeof(HdrpXrLayout).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
        void Patch(MethodInfo target, string name)
        {
            hooks.Patch(XrLayoutBindings.RequireHook(target), prefix: Callback(name));
        }

        // The pipeline owns NewLayout/EndLayout. Only replace AddCamera on its
        // live layout, never allocate a nested layout or touch another camera.
        static bool OnAddCamera(object __instance, Camera __0)
        {
            if (active == null || !ReferenceEquals(__0, active.activeCamera)) return true;
            active.bindings.Scope.Enter();
            try
            {
                if (active.coordinated && active.displayActive()) return true;
                var read = active.bindings.ViewportScale;
                if (read != null && !XrLayoutBindings.ViewportAvailable(read))
                {
                    active.registrationError = new InvalidOperationException("urp_xr_display_unavailable");
                    return true;
                }
                if (active.registrationError == null) active.passes.Register(__instance);
            }
            catch (Exception error)
            {
                // Let the pipeline close its own layout and release any transferred pass.
                active.registrationError = error;
            }
            return false;
        }

        void RegisterPass(object layout, object pass) => bindings.Register(layout, activeCamera, pass);
        static void OnStartSinglePass(object __instance) => active?.passes.ObserveStart(__instance);
        static void OnEndLayout() => active?.bindings.Scope.OnEnd();
        static bool OnRenderScreenSpaceOverlayUI() => active == null;

        void EnsureTarget(RenderTexture eye)
        {
#if UGEVR_UNITY53
            throw new NotSupportedException("Texture arrays require Unity 5.4.");
#else
            if (stereoArray != null && stereoArray.IsCreated() &&
                stereoArray.dimension == TextureDimension.Tex2DArray && stereoArray.volumeDepth == 2 &&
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
            try
            {
                rt.dimension = TextureDimension.Tex2DArray;
                rt.volumeDepth = 2;
                rt.antiAliasing = 1;
                rt.useMipMap = false;
#if !UGEVR_UNITY54
                rt.autoGenerateMips = false;
#endif
                if (!rt.Create() || !rt.IsCreated() || rt.dimension != TextureDimension.Tex2DArray ||
                    rt.volumeDepth != 2 || rt.format != eye.format || rt.sRGB != eye.sRGB)
                    throw new InvalidOperationException("xr_array_target_unavailable");
                // XRPass.InitBase selects all slices on the supplied texture.
                stereoArrayRti = new RenderTargetIdentifier(rt);
                stereoArray = rt;
                slicesVerified = false;
            }
            catch
            {
                rt.Release();
                Object.Destroy(rt);
                throw;
            }
#endif
        }

        void PrepareArray(RenderTexture leftEye)
        {
            EnsureTarget(leftEye);
            if (!maxViewsApplied)
            {
                savedMaxViews = getXrSlices();
                maxViewsApplied = true;
            }
            if (getXrSlices() != 2) setMaxViews(2);
            if (getXrSlices() != 2) throw new InvalidOperationException("xr_array_slices");
            if (!singlePassAllowedSaved)
            {
                savedSinglePassAllowed = getSinglePass();
                singlePassAllowedSaved = true;
            }
            if (!getSinglePass()) setSinglePass(true);
            if (!getSinglePass()) throw new InvalidOperationException("xr_single_pass_disabled");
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
#if UGEVR_UNITY54
            mesh.SetIndices(indices, MeshTopology.Triangles, 0);
#else
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
#endif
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

        static RigidPose Pose(ref SrpEyeView eye)
        {
            var p = eye.Position;
            var q = eye.Rotation;
            return new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
        }

        public bool Draw(Camera camera, ref SrpEyeView left, ref SrpEyeView right)
        {
            if (bindings.ViewportScale != null && !XrLayoutBindings.ViewportAvailable(bindings.ViewportScale))
                throw new InvalidOperationException("urp_xr_display_unavailable");
            if (displayActive()) throw new InvalidOperationException("xr_display_owned");
            try
            {
                if (SinglePass && !slicesVerified)
                {
                    try { EnsureTarget(left.Target); }
                    catch (InvalidOperationException) { Downgrade("array_target_unavailable"); }
                }
                bool result = DrawPrepared(camera, ref left, ref right);
                if (result || faulted || !SinglePass || !UnityPipelineAccess.IsCurrent(pipeline)) return result;
                // A candidate draw with no provable disparity is never submitted.
                Downgrade("stereo_slices_unverified");
                return DrawPrepared(camera, ref left, ref right);
            }
            finally
            {
                RestoreArraySettings();
#if !UGEVR_UNITY52
                if (universal && camera)
                {
                    camera.ResetStereoProjectionMatrices();
                    camera.ResetStereoViewMatrices();
                }
#endif
            }
        }

        bool DrawPrepared(Camera camera, ref SrpEyeView left, ref SrpEyeView right) =>
            RenderStereoPair(camera, left.Target, right.Target,
                Pose(ref left), left.Position, left.Rotation, left.Projection,
                Pose(ref right), right.Position, right.Rotation, right.Projection,
                false, false, IntPtr.Zero, false, null, left.View, right.View);

        void Downgrade(string reason)
        {
            RestoreArraySettings();
            DisposeSliceProbe();
            if (stereoArray != null)
            {
                stereoArray.Release();
                Object.Destroy(stereoArray);
                stereoArray = null;
            }
            SinglePass = false;
            passes = new XrLayoutPasses(false, RegisterPass, bindings.Release);
            log?.Invoke("SRP_XRLAYOUT mode=MultiPassSharedCull reason=" + reason);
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
            Action recordOwnedPose, Matrix4x4 preparedLeft = default, Matrix4x4 preparedRight = default)
        {
            if (!Ready || camera == null || leftEye == null || rightEye == null) return false;
            if (active != null || !UnityPipelineAccess.IsCurrent(pipeline)) return false;
            try
            {
                long frameGeneration = 0;
                if (coordinated ? !host.LayoutAdmitted :
                    !frameAdmission.Admit(camera.useOcclusionCulling, out frameGeneration)) return false;
                if (SinglePass) PrepareArray(leftEye);
                var leftView = coordinated ? preparedLeft : ComputeWorldToCameraMatrix(leftPos, leftRot);
                var rightView = coordinated ? preparedRight : ComputeWorldToCameraMatrix(rightPos, rightRot);
                float ipd = Vector3.Distance(leftPos, rightPos);
                BuildConservativeStereoUnion(
                    leftPose, leftProj, rightPose, rightProj,
                    camera.nearClipPlane, camera.farClipPlane,
                    unionViewBuf, unionProjBuf,
                    out Matrix4x4 unionView, out Matrix4x4 unionProj);

                if (coordinated ? !host.LayoutAdmitted : frameGeneration != frameAdmission.SceneGeneration) return false;
                camera.worldToCameraMatrix = unionView;
                camera.projectionMatrix = unionProj;
                // Single-viewpoint occlusion culling can discard objects visible around an occluder
                // to Left/Right eye parallax; disable it during shared-cull stereo (restored by scope).
                camera.useOcclusionCulling = false;
                camera.rect = new Rect(0, 0, 1, 1);
                camera.targetTexture = null;
                recordOwnedPose?.Invoke();

                bindings.Cull(camera, unionView, unionProj, ipd, stripShadowCulling, stripProbeCulling);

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
                    passes.Build(bindings, leftEye, rightEye, stereoArray, stereoArrayRti,
                        leftProj, leftView, occ0, rightProj, rightView, occ1);

                    registrationError = null;
                    try
                    {
                        active = this;
                        activeCamera = camera;
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 9);
                        camera.Render();
                        if (registrationError != null) throw new InvalidOperationException("xr_registration_failed", registrationError);
                        if (!passes.Consumed || !bindings.Scope.Ended ||
                            (coordinated ? !host.LayoutAdmitted : frameGeneration != frameAdmission.SceneGeneration))
                            throw new InvalidOperationException("xr_incomplete_layout");
                        if (!UnityPipelineAccess.IsCurrent(pipeline)) return false;
                        if (measurePair)
                            for (int i = 10; i <= 12; ++i) GL.IssuePluginEvent(timingEvent, i);
                        if (SinglePass)
                        {
#if UGEVR_UNITY53
                            throw new NotSupportedException("Array slices require Unity 5.4.");
#else
                            Graphics.CopyTexture(stereoArray, 0, 0, leftEye, 0, 0);
                            Graphics.CopyTexture(stereoArray, 1, 0, rightEye, 0, 0);
#endif
                        }
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 13);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 14);
                    }
                    finally
                    {
                        try { bindings.Scope.Dispose(); }
                        finally
                        {
                            active = null;
                            activeCamera = null;
                        }
                    }
                }

                if (SinglePass && !VerifySlices(leftEye, rightEye)) return false;
                if (!loggedActive)
                {
                    loggedActive = true;
                    if (coordinated) log?.Invoke("SRP_XRLAYOUT mode=" + Mode +
                        (SinglePass ? " reason=stereo_slices_verified" : " reason=both_targets_consumed"));
                    else log?.Invoke(SinglePass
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

        // Both routes withhold the trial draw until both eyes prove disparity.
        bool VerifySlices(RenderTexture leftEye, RenderTexture rightEye)
        {
            if (slicesVerified) return true;
            try
            {
                if (sliceProbeRt == null)
                {
                    sliceProbeRt = new RenderTexture(8, 8, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    if (!sliceProbeRt.Create())
                        throw new InvalidOperationException("slice_probe_rt_create_failed");
                }
                if (sliceProbeTex == null)
                    sliceProbeTex = new Texture2D(8, 8, TextureFormat.RGBA32, false);

                slicesVerified = SrpSinglePassStereoCapabilityDetector.DistinctSlices(
                    Sample(leftEye), Sample(rightEye));
            }
            catch { slicesVerified = false; }
            finally { DisposeSliceProbe(); }

            if (!slicesVerified && !coordinated)
            {
                // The Frame owner releases a faulted renderer and retries
                // multipass on this same pair if that route was admitted.
                faulted = true;
                log?.Invoke("HDRP_SPI_FALLBACK reason=stereo_slices_unverified");
            }
            return slicesVerified;
        }

        Color32[] Sample(RenderTexture source)
        {
            var prevActive = RenderTexture.active;
            try
            {
                Graphics.Blit(source, sliceProbeRt);
                RenderTexture.active = sliceProbeRt;
                sliceProbeTex.ReadPixels(new Rect(0, 0, 8, 8), 0, 0, false);
                return sliceProbeTex.GetPixels32();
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
            if (sliceProbeTex != null)
            {
                Object.Destroy(sliceProbeTex);
                sliceProbeTex = null;
            }
        }

        void RestoreArraySettings()
        {
            if (maxViewsApplied)
            {
                try { setMaxViews(savedMaxViews); } catch { }
                maxViewsApplied = false;
            }
            if (singlePassAllowedSaved)
            {
                try { setSinglePass(savedSinglePassAllowed); } catch { }
                singlePassAllowedSaved = false;
            }
        }

        public void Dispose()
        {
            frameAdmission?.Dispose();
            hooks?.Dispose();
            if (ReferenceEquals(installed, this)) installed = null;
            patched = false;
            RestoreArraySettings();
            DisposeSliceProbe();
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
