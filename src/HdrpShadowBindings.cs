using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // Resolve one complete HDRP draw path before publishing its owner. A partial
    // patch set is rolled back even if a backend throws after registering a hook.
    internal sealed class HdrpShadowBindings : IDisposable
    {
        readonly SrpHookSet hooks;
        internal bool Installed => hooks != null;
        internal readonly bool RenderGraph;
        internal readonly bool CameraRelative;

        readonly Func<object, Camera> getHdCamera;
        readonly Func<object, Vector3> getHdCameraWorldPos;
        readonly Func<object, int> getShadowRequestCount;
        readonly Func<object, int> getCascadeCount;
        readonly Func<object, object> getShadowDataBuffer;
        readonly Func<object, object> getDirectionalShadowDataBuffer;
        readonly Func<object, object> getCascadeAtlas;
        readonly Func<object, object> getPunctualAtlas;
        readonly Action<object, Vector4[]> readDirectionalSphereCascades;
        readonly Func<object, int, int> readDirectionalLightIndex;
        readonly Func<int> getCameraRelativeRendering;
        internal readonly HdrpShadowBufferAdapter Buffers;

        // HDRP 14 RenderGraph atlas/pass-data accessors
        readonly Func<object, bool> getAtlasUseSharedTexture;
        readonly Func<object, int> getAtlasBlurAlgorithm;
        readonly Func<object, int> getAtlasWidth;
        readonly Func<object, int> getAtlasHeight;
        readonly Func<object, object> getAtlasShadowRequestsList;
        internal readonly Func<object, object> PassRequests;

        // These are HDRP resources. Frame, camera and light authorization belongs to SrpShadowCapture.
        internal struct ShadowPass
        {
            internal object Manager, Atlas, ShadowBuffer, DirectionalBuffer, AtlasRequests;
            internal int Count, Width, Height, Light, LightIndex;
            internal Vector3 Position;
        }

        internal HdrpShadowBindings(ISrpHookBackend backend, Type hdrpType, Type mgrType,
            Type hdCamType, Type shaderConfigType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            getCameraRelativeRendering = CompileStaticIntFieldGetter(shaderConfigType, "s_CameraRelativeRendering");
            if (getCameraRelativeRendering == null)
                return;
            CameraRelative = getCameraRelativeRendering() != 0;

            // Bind HDCamera.camera (and mainViewConstants.worldSpaceCameraPos when camera-relative).
            getHdCamera = HdrpCameraAccess.Bind(hdCamType);
            if (getHdCamera == null) return;
            getHdCameraWorldPos = CompileHdCameraWorldPosGetter(hdCamType);
            if (CameraRelative && getHdCameraWorldPos == null)
                return;

            // Bind HDShadowManager state/buffer/atlas fields shared across HDRP 7 and HDRP 14.
            var reqCountField = mgrType.GetField("m_ShadowRequestCount", instAny);
            var cascadeCountField = mgrType.GetField("m_CascadeCount", instAny);
            var shadowBufField = mgrType.GetField("m_ShadowDataBuffer", instAny);
            var dirBufField = mgrType.GetField("m_DirectionalShadowDataBuffer", instAny);
            var cascadeAtlasField = mgrType.GetField("m_CascadeAtlas", instAny);
            var punctualAtlasField = mgrType.GetField("m_Atlas", instAny);

            if (reqCountField == null || reqCountField.FieldType != typeof(int) ||
                cascadeCountField == null || cascadeCountField.FieldType != typeof(int) ||
                shadowBufField == null || dirBufField == null ||
                cascadeAtlasField == null || punctualAtlasField == null)
                return;

            getShadowRequestCount = SrpReflection.TryBindFieldGetter<int>(reqCountField);
            getCascadeCount = SrpReflection.TryBindFieldGetter<int>(cascadeCountField);
            getShadowDataBuffer = SrpReflection.TryBindFieldGetter<object>(shadowBufField);
            getDirectionalShadowDataBuffer = SrpReflection.TryBindFieldGetter<object>(dirBufField);
            getCascadeAtlas = SrpReflection.TryBindFieldGetter<object>(cascadeAtlasField);
            getPunctualAtlas = SrpReflection.TryBindFieldGetter<object>(punctualAtlasField);
            readDirectionalSphereCascades = CompileDirectionalSphereCascadeReader(mgrType);

            if (getShadowRequestCount == null || getCascadeCount == null ||
                getShadowDataBuffer == null || getDirectionalShadowDataBuffer == null ||
                getCascadeAtlas == null || getPunctualAtlas == null ||
                readDirectionalSphereCascades == null)
                return;

            // Try non-RenderGraph HDRP 7 path first.
            bool ShadowDraw(ParameterInfo[] args) => args.Length == 4 && args[3].ParameterType == hdCamType;
            var renderShadowMapsMethod = FindDraw(hdrpType, "RenderShadowMaps", ShadowDraw);
            var renderShadowsMethod = FindDraw(mgrType, "RenderShadows", ShadowDraw);
            var syncDataMethod = mgrType.GetMethod("SyncData", instAny, null, Type.EmptyTypes, null);
            var bindResourcesMethod = FindDraw(mgrType, "BindResources", args => args.Length == 1, unique: false);
            var prepareParams = SrpReflection.FindSingleMethodByName(hdrpType, "PrepareShadowGlobalParameters", instAny);
            var pushParams = SrpReflection.FindSingleMethodByName(
                hdrpType, "PushShadowGlobalParams", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            bool hasNonRgPath = renderShadowMapsMethod != null && renderShadowsMethod != null &&
                                syncDataMethod != null && syncDataMethod.ReturnType == typeof(void) &&
                                bindResourcesMethod != null && prepareParams != null && pushParams != null;

            RenderGraph = !hasNonRgPath;
            readDirectionalLightIndex = BindDirectionalLightIndex(mgrType, RenderGraph);
            if (readDirectionalLightIndex == null) return;
            if (CameraRelative || RenderGraph)
            {
                Buffers = HdrpShadowBufferAdapter.TryCreate(mgrType, RenderGraph);
                if (Buffers == null) return;
            }

            if (hasNonRgPath)
            {
                var helper = BindLightReader(renderShadowsMethod.GetParameters()[2].ParameterType, out var suffix);
                if (helper == null) return;
                hooks = new SrpHookSet(backend, "hdrp.shadow");
                try
                {
                    hooks.Patch(renderShadowsMethod, Required(helper, "BeforeRenderShadows" + suffix),
                        Required(helper, "AfterRenderShadows" + suffix));
                    hooks.Patch(syncDataMethod, Hook("BeforeSyncData"), CameraRelative ? Hook("AfterSyncData") : null);
                    hooks.Patch(renderShadowMapsMethod, finalizer: Hook("AfterRenderShadowMaps"));
                }
                catch { Dispose(); throw; }
                return;
            }

            var rgExecuteMethod = FindDraw(hdrpType, "ExecuteWithRenderGraph", args => true);
            var rgPrepareGpuShadowDatasMethod = FindDraw(mgrType, "PrepareGPUShadowDatas",
                args => args.Length == 2 && args[1].ParameterType == hdCamType);
            var pushGlobalMethod = FindDraw(mgrType, "PushGlobalParameters", args => args.Length == 1, unique: false);
            if (rgExecuteMethod == null || rgPrepareGpuShadowDatasMethod == null || pushGlobalMethod == null)
                return;

            var graphHelper = BindLightReader(rgPrepareGpuShadowDatasMethod.GetParameters()[0].ParameterType,
                out var graphSuffix);
            if (graphHelper == null) return;
            var rgCullType = graphHelper.GetGenericArguments()[0];

            if (!rgCullType.IsValueType) return;
            var rgRenderShadowsMethod = FindDraw(mgrType, "RenderShadows", args =>
                args.Length == 5 && args[2].ParameterType == hdCamType && args[4].ParameterType.IsByRef &&
                (args[3].ParameterType == rgCullType || args[3].ParameterType == rgCullType.MakeByRefType()));
            if (rgRenderShadowsMethod == null) return;

            // Walk HDShadowAtlas hierarchy (HDDynamicShadowAtlas : HDShadowAtlas) for RenderShadowMaps + shared/blur metadata.
            Type atlasDeclType = FindAtlasRenderShadowMapsMethod(cascadeAtlasField.FieldType, rgCullType, out var rgAtlasRenderShadowMapsMethod);
            if (atlasDeclType == null || rgAtlasRenderShadowMapsMethod == null)
                return;

            var atlasReqsField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_ShadowRequests");
            var atlasSharedField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_UseSharedTexture");
            var atlasBlurField = FindFieldInHierarchy(cascadeAtlasField.FieldType, "m_BlurAlgorithm");
            getAtlasShadowRequestsList = SrpReflection.TryBindFieldGetter<object>(atlasReqsField);
            getAtlasUseSharedTexture = SrpReflection.TryBindFieldGetter<bool>(atlasSharedField);
            getAtlasBlurAlgorithm = SrpReflection.TryBindIntOrEnumField(atlasBlurField);
            getAtlasWidth = BindIntPropertyOrFieldGetter(cascadeAtlasField.FieldType, "width");
            getAtlasHeight = BindIntPropertyOrFieldGetter(cascadeAtlasField.FieldType, "height");
            if (getAtlasShadowRequestsList == null || getAtlasUseSharedTexture == null ||
                getAtlasBlurAlgorithm == null || getAtlasWidth == null || getAtlasHeight == null)
                return;

            // Dynamically discover the RenderGraph RenderFunc<RenderShadowMapsPassData> lambda via IL ldftn scan.
            FieldInfo passDataShadowReqsField = null;
            var rgAtlasRenderShadowMapsFuncMethod = HdrpMethodBodyScanner.FindUniqueLdftnTarget(
                rgAtlasRenderShadowMapsMethod,
                candidate =>
                {
                    if (candidate.ReturnType != typeof(void)) return false;
                    var ps = candidate.GetParameters();
                    if (ps.Length != 2) return false;
                    var dataType = ps[0].ParameterType;
                    if (dataType == null || dataType.IsValueType) return false;
                    var reqField = dataType.GetField("shadowRequests", instAny);
                    if (reqField == null || reqField.FieldType != atlasReqsField.FieldType)
                        return false;
                    passDataShadowReqsField = reqField;
                    return true;
                });

            if (rgAtlasRenderShadowMapsFuncMethod == null || passDataShadowReqsField == null)
                return;

            PassRequests = SrpReflection.TryBindFieldGetter<object>(passDataShadowReqsField);
            if (PassRequests == null)
                return;

            hooks = new SrpHookSet(backend, "hdrp.rgshadow");
            try
            {
                hooks.Patch(rgPrepareGpuShadowDatasMethod,
                    postfix: Required(graphHelper, "AfterPrepareGpuShadowDatas" + graphSuffix));
                hooks.Patch(rgRenderShadowsMethod, Hook("BeforeRenderShadowsRg"), Hook("AfterRenderShadowsRg"));
                hooks.Patch(rgAtlasRenderShadowMapsMethod, postfix: Hook("AfterAtlasRenderShadowMaps"));
                hooks.Patch(rgAtlasRenderShadowMapsFuncMethod, Hook("BeforeAtlasRenderShadowMapsFunc"),
                    Hook("AfterAtlasRenderShadowMapsFunc"), finalizer: Hook("FinalizeAtlasRenderShadowMapsFunc"));
                hooks.Patch(rgExecuteMethod, finalizer: Hook("AfterExecuteWithRenderGraph"));
            }
            catch { Dispose(); throw; }
        }

        public void Dispose() => hooks?.Dispose();

        static MethodInfo Hook(string name) => Required(typeof(HdrpShadowPassSuppressor), name);

        static MethodInfo Required(Type type, string name) =>
            type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(type.FullName, name);

        static Type BindLightReader(Type parameter, out string suffix)
        {
            suffix = parameter.IsByRef ? "ByRef" : "ByVal";
            var type = parameter.IsByRef ? parameter.GetElementType() : parameter;
            if (type == null) return null;
            var helper = typeof(HdrpShadowHookHelper<>).MakeGenericType(type);
            return helper.GetField("ReadVisibleLightId").GetValue(null) != null ? helper : null;
        }

        internal Camera CameraOf(object hdCamera)
        {
            if (hdCamera == null) return null;
            try { return getHdCamera(hdCamera); }
            catch { return null; }
        }

        internal bool ReadResources(object manager, int cascadeCount, out ShadowPass pass)
        {
            pass = default;
            if (manager == null || (getCameraRelativeRendering() != 0) != CameraRelative) return false;
            pass.Manager = manager;

            // HDRP stores the highest cascade index, not the number of cascades.
            int count = pass.Count = getShadowRequestCount(manager);
            if (count <= 0 || count > StereoShadowCascadePlanner.MaxCascades ||
                getCascadeCount(manager) != count - 1 || count < cascadeCount) return false;
            pass.Atlas = getCascadeAtlas(manager);
            pass.ShadowBuffer = getShadowDataBuffer(manager);
            pass.DirectionalBuffer = getDirectionalShadowDataBuffer(manager);
            if (pass.Atlas == null || pass.ShadowBuffer == null || pass.DirectionalBuffer == null ||
                getPunctualAtlas(manager) == null) return false;
            if (RenderGraph)
            {
                pass.Width = getAtlasWidth(pass.Atlas);
                pass.Height = getAtlasHeight(pass.Atlas);
                pass.AtlasRequests = getAtlasShadowRequestsList(pass.Atlas);
                if (pass.AtlasRequests == null || pass.Width <= 0 || pass.Height <= 0 ||
                    !getAtlasUseSharedTexture(pass.Atlas) || getAtlasBlurAlgorithm(pass.Atlas) != 0) return false;
            }

            pass.LightIndex = readDirectionalLightIndex(manager, count);
            return pass.LightIndex >= 0;
        }

        internal bool ReadPass<T>(object manager, int cascadeCount, object hdCamera,
            SrpVisibleLightIdentity.RefIndexedIntReader<T> readLight, ref T results, out ShadowPass pass)
        {
            if (!ReadResources(manager, cascadeCount, out pass) || readLight == null) return false;
            if (CameraRelative)
            {
                pass.Position = getHdCameraWorldPos(hdCamera);
                if (!IsFinite(pass.Position)) return false;
            }
            pass.Light = readLight(ref results, pass.LightIndex);
            return pass.Light != 0;
        }

        readonly Vector4[] scratchDirectionalSpheres = new Vector4[StereoShadowCascadePlanner.MaxCascades];

        internal bool TrySnapshot(SrpShadowCapture capture, in ShadowPass pass)
        {
            readDirectionalSphereCascades(pass.Manager, scratchDirectionalSpheres);
            NormalizeDirectionalSpheresToWorld(pass.Count, CameraRelative, pass.Position);
            return capture.CoversCascades(scratchDirectionalSpheres, pass.Count, true) &&
                (Buffers == null || Buffers.SnapshotEye0(pass.Manager, pass.Count));
        }

        void NormalizeDirectionalSpheresToWorld(int activeCascades, bool camRel, Vector3 camPos)
        {
            if (!camRel) return;
            int count = activeCascades < scratchDirectionalSpheres.Length ? activeCascades : scratchDirectionalSpheres.Length;
            for (int c = 0; c < count; ++c)
            {
                Vector4 s = scratchDirectionalSpheres[c];
                if (s.w > 0f)
                {
                    s.x += camPos.x;
                    s.y += camPos.y;
                    s.z += camPos.z;
                    scratchDirectionalSpheres[c] = s;
                }
            }
        }

        internal static bool IsFinite(Vector3 v)
            => !float.IsNaN(v.x) && !float.IsInfinity(v.x) &&
               !float.IsNaN(v.y) && !float.IsInfinity(v.y) &&
               !float.IsNaN(v.z) && !float.IsInfinity(v.z);

        // Every patched method must have one compatible overload. Optional
        // supporting methods are only checked for presence and never patched.
        static MethodInfo FindDraw(Type type, string name, Func<ParameterInfo[], bool> compatible, bool unique = true)
        {
            MethodInfo found = null;
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (method.Name != name || method.ReturnType != typeof(void) || !compatible(method.GetParameters())) continue;
                if (!unique) return method;
                if (found != null) return null;
                found = method;
            }
            return found;
        }

        static Type FindAtlasRenderShadowMapsMethod(Type atlasType, Type cullType, out MethodInfo foundMethod)
        {
            foundMethod = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = atlasType; t != null && t != typeof(object); t = t.BaseType)
            {
                var methods = t.GetMethods(flags);
                MethodInfo match = null;
                for (int i = 0; i < methods.Length; ++i)
                {
                    var m = methods[i];
                    if (m.Name != "RenderShadowMaps" || m.ReturnType == typeof(void)) continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 5 &&
                        (ps[1].ParameterType == cullType ||
                         (ps[1].ParameterType.IsByRef && ps[1].ParameterType.GetElementType() == cullType)))
                    {
                        if (match != null) return null;
                        match = m;
                    }
                }
                if (match != null)
                {
                    foundMethod = match;
                    return t;
                }
            }
            return null;
        }

        static FieldInfo FindFieldInHierarchy(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var f = t.GetField(name, flags);
                if (f != null) return f;
            }
            return null;
        }

        static Func<object, int> BindIntPropertyOrFieldGetter(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                var prop = t.GetProperty(name, flags);
                if (prop?.PropertyType == typeof(int) && prop.GetGetMethod(true) != null)
                {
                    try { return SrpReflection.BindGetter<int>(t, prop, true); }
                    catch { return null; }
                }
                var field = t.GetField(name, flags);
                if (field != null && field.FieldType == typeof(int))
                    return SrpReflection.TryBindFieldGetter<int>(field);
            }
            return null;
        }

        static Func<object, Vector3> CompileHdCameraWorldPosGetter(Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var viewConstField = hdCamType.GetField("mainViewConstants", instAny);
            if (viewConstField != null && viewConstField.FieldType.IsValueType)
            {
                var worldPosField = viewConstField.FieldType.GetField("worldSpaceCameraPos", instAny);
                if (worldPosField == null || worldPosField.FieldType != typeof(Vector3))
                    return null;
                return SrpReflection.TryCompile<Func<object, Vector3>>("Ugevr_GetHdCamWorldPos", il =>
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, hdCamType);
                    il.Emit(OpCodes.Ldflda, viewConstField);
                    il.Emit(OpCodes.Ldfld, worldPosField);
                });
            }

            var viewConstProp = hdCamType.GetProperty("mainViewConstants", instAny);
            if (viewConstProp != null && viewConstProp.PropertyType.IsValueType)
            {
                var getter = viewConstProp.GetGetMethod(true);
                var worldPosField = viewConstProp.PropertyType.GetField("worldSpaceCameraPos", instAny);
                if (getter == null || worldPosField == null || worldPosField.FieldType != typeof(Vector3))
                    return null;
                return SrpReflection.TryCompile<Func<object, Vector3>>("Ugevr_GetHdCamWorldPosProp", il =>
                {
                    var local = il.DeclareLocal(viewConstProp.PropertyType);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass, hdCamType);
                    il.Emit(getter.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, getter);
                    il.Emit(OpCodes.Stloc, local);
                    il.Emit(OpCodes.Ldloca, local);
                    il.Emit(OpCodes.Ldfld, worldPosField);
                });
            }
            return null;
        }

        internal static Type ResolveHdrpShaderConfigType(Assembly hdrpAsm)
        {
            const string fullName = "UnityEngine.Rendering.HighDefinition.ShaderConfig";
            var direct = Type.GetType(fullName + ", Unity.RenderPipelines.HighDefinition.Config.Runtime", false);
            if (direct != null) return direct;
            if (hdrpAsm != null)
            {
                var inSame = hdrpAsm.GetType(fullName, false);
                if (inSame != null) return inSame;
            }
            return UnityPipelineAccess.FindLoadedType(fullName);
        }

        static Func<int> CompileStaticIntFieldGetter(Type type, string fieldName)
        {
            if (type == null || string.IsNullOrEmpty(fieldName)) return null;
            var field = type.GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(int)) return null;
            return SrpReflection.TryCompile<Func<int>>("Ugevr_GetStaticInt_" + fieldName, il =>
            {
                il.Emit(OpCodes.Ldsfld, field);
            });
        }

        static Func<object, int, int> BindDirectionalLightIndex(Type mgrType, bool requireCacheFlags)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = mgrType.GetField("m_ShadowRequests", flags);
            var requests = SrpReflection.TryBindFieldGetter<object[]>(field);
            if (requests == null) return null;

            var type = field.FieldType.GetElementType();
            var light = SrpReflection.TryBindFieldGetter<int>(type.GetField("lightIndex", flags));
            var slot = SrpReflection.TryBindFieldGetter<int>(type.GetField("shadowIndex", flags));
            var map = SrpReflection.TryBindIntOrEnumField(type.GetField("shadowMapType", flags));
            if (light == null || slot == null || map == null) return null;

            // HDRP 14 requires all three flags. Older versions may expose a subset.
            var cacheFlags = new List<Func<object, bool>>(3);
            foreach (var name in new[] { "isInCachedAtlas", "isMixedCached", "shouldUseCachedShadowData" })
            {
                var flag = type.GetField(name, flags);
                if (!requireCacheFlags && flag?.FieldType != typeof(bool)) continue;
                var read = SrpReflection.TryBindFieldGetter<bool>(flag);
                if (read == null) return null;
                cacheFlags.Add(read);
            }

            // Every accepted request is (same light, sequential slot, CascadedDirectional).
            // Count and light index therefore identify the entire ordered set.
            return (manager, count) =>
            {
                var entries = requests(manager);
                if (entries == null || entries.Length < count) return -1;
                int index = -1;
                for (int i = 0; i < count; ++i)
                {
                    var request = entries[i];
                    if (request == null || slot(request) != i || map(request) != 0) return -1;
                    foreach (var cached in cacheFlags)
                        if (cached(request)) return -1;
                    int current = light(request);
                    if (i == 0) index = current;
                    else if (current != index) return -1;
                }
                return index;
            };
        }

        static Action<object, Vector4[]> CompileDirectionalSphereCascadeReader(Type mgrType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var dirDataField = mgrType.GetField("m_DirectionalShadowData", instAny);
            if (dirDataField == null || !dirDataField.FieldType.IsValueType)
                return null;

            FieldInfo fixedElemField;
            var spheresField = HdrpShadowBufferAdapter.ValidateFixedFloatBuffer(
                dirDataField.FieldType,
                "sphereCascades",
                StereoShadowCascadePlanner.MaxCascades * 4,
                out fixedElemField);
            if (spheresField == null || fixedElemField == null)
                return null;

            var vecType = typeof(Vector4);
            var fx = vecType.GetField("x", BindingFlags.Instance | BindingFlags.Public);
            var fy = vecType.GetField("y", BindingFlags.Instance | BindingFlags.Public);
            var fz = vecType.GetField("z", BindingFlags.Instance | BindingFlags.Public);
            var fw = vecType.GetField("w", BindingFlags.Instance | BindingFlags.Public);
            if (fx == null || fy == null || fz == null || fw == null)
                return null;

            return SrpReflection.TryCompile<Action<object, Vector4[]>>("Ugevr_ReadHdrpDirectionalSpheres", il =>
            {
                var pinnedFloat = il.DeclareLocal(typeof(float).MakeByRefType(), true);
                var vecFields = new[] { fx, fy, fz, fw };

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldflda, dirDataField);
                il.Emit(OpCodes.Ldflda, spheresField);
                il.Emit(OpCodes.Ldflda, fixedElemField);
                il.Emit(OpCodes.Stloc, pinnedFloat);

                for (int c = 0; c < StereoShadowCascadePlanner.MaxCascades; ++c)
                {
                    for (int comp = 0; comp < 4; ++comp)
                    {
                        int byteOffset = (c * 4 + comp) * 4;
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Ldelema, vecType);
                        il.Emit(OpCodes.Ldloc, pinnedFloat);
                        il.Emit(OpCodes.Conv_U);
                        if (byteOffset != 0)
                        {
                            il.Emit(OpCodes.Ldc_I4, byteOffset);
                            il.Emit(OpCodes.Conv_U);
                            il.Emit(OpCodes.Add);
                        }
                        il.Emit(OpCodes.Ldind_R4);
                        il.Emit(OpCodes.Stfld, vecFields[comp]);
                    }
                }

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_U);
                il.Emit(OpCodes.Stloc, pinnedFloat);
            });
        }

    }

    internal static class HdrpShadowHookHelper<TCullingResults>
    {
        public static readonly SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> ReadVisibleLightId =
            SrpVisibleLightIdentity.CompileCullingResultsLightIdReader<TCullingResults>();

        public static bool BeforeRenderShadowsByVal(object __instance, TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static bool BeforeRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static void AfterRenderShadowsByVal(object __instance, TCullingResults __2, object __3, bool __runOriginal)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3, __runOriginal);
        }

        public static void AfterRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3, bool __runOriginal)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3, __runOriginal);
        }

        public static void AfterPrepareGpuShadowDatasByVal(object __instance, TCullingResults __0, object __1)
        {
            HdrpShadowPassSuppressor.AfterPrepareGpuShadowDatasCore(__instance, ReadVisibleLightId, ref __0, __1);
        }

        public static void AfterPrepareGpuShadowDatasByRef(object __instance, ref TCullingResults __0, object __1)
        {
            HdrpShadowPassSuppressor.AfterPrepareGpuShadowDatasCore(__instance, ReadVisibleLightId, ref __0, __1);
        }
    }
}
