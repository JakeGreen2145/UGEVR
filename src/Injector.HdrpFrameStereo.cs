using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Ugevr
{
    // Reversible Unity 6 HDRP FrameSettings VR performance profile.
    // Snapshots HDAdditionalCameraData before eye rendering and restores exact
    // original structs on End() so desktop/non-VR rendering stays untouched.
    internal sealed class HdrpVrFrameProfile
    {
        readonly HdrpVrPerformanceMode mode;
        readonly float lodBiasOverride;
        readonly Action<string> log;
        readonly Type additionalType;
        readonly FieldInfo customRenderingSettingsField;
        readonly FieldInfo customFrameSettingsField;
        readonly FieldInfo overrideMaskField;
        readonly FieldInfo maskBitArrayField;
        readonly MethodInfo setBitMethod;
        readonly MethodInfo setEnabledMethod;
        readonly MethodInfo setLitShaderModeMethod;
        readonly FieldInfo lodBiasModeField;
        readonly FieldInfo lodBiasField;
        readonly FieldInfo maxLodModeField;
        readonly FieldInfo maxLodField;
        readonly FieldInfo materialQualityField;
        readonly object forwardLitMode;
        readonly object overrideLodBiasMode;
        readonly object overrideMaxLodMode;
        readonly object lowMaterialQuality;
        readonly object litShaderModeFieldEnum;
        readonly object lodBiasModeFieldEnum;
        readonly object lodBiasFieldEnum;
        readonly object[] disableFieldEnums;
        readonly uint[] disableFieldBits;
        readonly uint litShaderModeBit;
        readonly uint lodBiasModeBit;
        readonly uint lodBiasBit;
        readonly uint maxLodModeBit;
        readonly uint maxLodBit;
        readonly uint materialQualityBit;
        readonly bool hasMaxLod;
        readonly bool hasMaterialQuality;
        readonly bool canUseForward;
        readonly bool valid;
        bool logged;

        Component activeData;
        Component cachedComponent;
        int cachedCameraId;
        bool savedCustom;
        object savedSettings;
        object savedMask;
        bool savedShadowOverride;
        ShadowQuality savedShadows;
        float savedShadowDistance;
        int cachedDataId;
        object cachedSettings;
        object cachedMask;
        bool cachedForward;
        float cachedLod;

        // Session-scoped reversible QualitySettings tuning (restored on pause/drain/dispose).
        bool sessionQualityApplied;
        bool sessionQualityLogged;
        bool hasSavedSkinWeights;
        object savedSkinWeights;
        AnisotropicFiltering savedAniso;
        bool savedSoftParticles;
        bool savedRealtimeProbes;
        int savedParticleBudget;
        float savedQualityLodBias;
        int savedQualityMaxLod;
        bool hasSavedLodCrossFade;
        bool savedLodCrossFade;
        readonly PropertyInfo skinWeightsProp;
        readonly object twoBonesSkinWeight;
        readonly PropertyInfo lodCrossFadeProp;

        static readonly string[] BalancedDisableFields =
        {
            "MotionVectors",
            "ObjectMotionVectors",
            "TransparentsWriteMotionVector",
            "Refraction",
            "RoughRefraction",
            "Distortion",
            "RoughDistortion",
            "TransparentPrepass",
            "TransparentPostpass",
            "LowResTransparent",
            "ContactShadows",
            "ScreenSpaceShadows",
            "AtmosphericScattering",
            "Volumetrics",
            "ReprojectionForVolumetrics",
            "VolumetricClouds",
            "FullResolutionCloudsForSky",
            "Water",
            "WaterExclusion",
            "WaterDecals",
            "ComputeThickness",
            "HighQualityLineRendering",
            "RayTracing",
            "RaytracingVFX",
            "VirtualTexturing",
            "PlanarProbe",
            "BigTilePrepass",
            "AdaptiveProbeVolume",
            "NormalizeReflectionProbeWithProbeVolume",
            "SubsurfaceScattering",
            "Transmission",
            "SSR",
            "TransparentSSR",
            "SSAO",
            "SSGI",
            "Bloom",
            "DepthOfField",
            "MotionBlur",
            "PaniniProjection",
            "LensDistortion",
            "ChromaticAberration",
            "Vignette",
            "FilmGrain",
            "Dithering",
            "StopNaN",
            "LensFlareDataDriven",
            "LensFlareScreenSpace",
            "AsyncCompute",
            "LightListAsync",
            "SSRAsync",
            "SSAOAsync",
            "ContactShadowsAsync",
            "VolumeVoxelizationsAsync",
            "HighQualityLinesAsync"
        };

        static readonly string[] PerformanceExtraDisableFields =
        {
            "ShadowMaps",
            "Shadowmask",
            "Decals",
            "DecalLayers",
            "RenderingLayerMaskBuffer",
            "LightLayers",
            "Antialiasing",
            "FPTLForForwardOpaque"
        };

        static readonly string[] PerformanceLiteExtraDisableFields =
        {
            "CustomPass",
            "ReflectionProbe",
            "SkyReflection",
            "CustomPostProcess",
            "ColorGrading",
            "AfterPostprocess",
            "ZTestAfterPostProcessTAA",
            "MSAA"
        };

        static readonly string[] UltraFastExtraDisableFields =
        {
            "CustomPass",
            "ReflectionProbe",
            "CustomPostProcess",
            "Postprocess"
        };

        static readonly string[] ForwardFastExtraDisableFields =
        {
            "DepthPrepassWithDeferredRendering",
            "CustomPass",
            "ReflectionProbe",
            "CustomPostProcess",
            "Postprocess"
        };

        internal bool Valid => valid;
        internal HdrpVrPerformanceMode Mode => mode;
        internal bool DisablesShadows => mode != HdrpVrPerformanceMode.Off && mode != HdrpVrPerformanceMode.Balanced;
        internal bool DisablesProbes => mode == HdrpVrPerformanceMode.PerformanceLite ||
            mode == HdrpVrPerformanceMode.UltraFast || mode == HdrpVrPerformanceMode.ForwardFast;

        internal HdrpVrFrameProfile(HdrpVrPerformanceMode mode, float lodBiasOverride, Action<string> log)
        {
            this.mode = mode;
            this.lodBiasOverride = lodBiasOverride;
            this.log = log;
            if (mode == HdrpVrPerformanceMode.Off) return;
            const BindingFlags pubStat = BindingFlags.Public | BindingFlags.Static;
            skinWeightsProp = typeof(QualitySettings).GetProperty("skinWeights", pubStat);
            if (skinWeightsProp != null && skinWeightsProp.PropertyType.IsEnum &&
                Enum.IsDefined(skinWeightsProp.PropertyType, "TwoBones"))
                twoBonesSkinWeight = Enum.Parse(skinWeightsProp.PropertyType, "TwoBones");
            lodCrossFadeProp = typeof(QualitySettings).GetProperty("enableLODCrossFade", pubStat);
            try
            {
                var pipeline = UnityPipelineAccess.GetPipeline?.Invoke();
                if (pipeline == null || pipeline.GetType().FullName != "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                    return;
                var asm = pipeline.GetType().Assembly;
                additionalType = asm.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData", false);
                var fieldEnumType = asm.GetType("UnityEngine.Rendering.HighDefinition.FrameSettingsField", false);
                var litModeType = asm.GetType("UnityEngine.Rendering.HighDefinition.LitShaderMode", false);
                var lodModeType = asm.GetType("UnityEngine.Rendering.HighDefinition.LODBiasMode", false);
                if (additionalType == null || fieldEnumType == null) return;

                const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                customRenderingSettingsField = additionalType.GetField("customRenderingSettings", inst);
                customFrameSettingsField = additionalType.GetField("m_RenderingPathCustomFrameSettings", inst)
                    ?? additionalType.GetField("renderingPathCustomFrameSettings", inst);
                overrideMaskField = additionalType.GetField("renderingPathCustomFrameSettingsOverrideMask", inst);
                if (customRenderingSettingsField == null || customFrameSettingsField == null || overrideMaskField == null)
                    return;

                var fsType = customFrameSettingsField.FieldType;
                var maskType = overrideMaskField.FieldType;
                maskBitArrayField = maskType.GetField("mask", inst);
                if (maskBitArrayField == null) return;

                setBitMethod = maskBitArrayField.FieldType.GetMethod("set_Item", inst, null, new[] { typeof(uint), typeof(bool) }, null);
                setEnabledMethod = fsType.GetMethod("SetEnabled", inst, null, new[] { fieldEnumType, typeof(bool) }, null);
                if (setBitMethod == null || setEnabledMethod == null) return;

                if (litModeType != null)
                {
                    setLitShaderModeMethod = fsType.GetMethod("set_litShaderMode", inst, null, new[] { litModeType }, null);
                    if (Enum.IsDefined(litModeType, "Forward"))
                        forwardLitMode = Enum.Parse(litModeType, "Forward");
                    if (Enum.IsDefined(fieldEnumType, "LitShaderMode"))
                    {
                        litShaderModeFieldEnum = Enum.Parse(fieldEnumType, "LitShaderMode");
                        litShaderModeBit = Convert.ToUInt32(litShaderModeFieldEnum);
                    }
                }

                var settingsProp = pipeline.GetType().GetProperty("currentPlatformRenderPipelineSettings", inst);
                if (settingsProp != null)
                {
                    var rps = settingsProp.GetValue(pipeline, null);
                    var supField = rps?.GetType().GetField("supportedLitShaderMode", inst);
                    if (supField != null)
                    {
                        string supName = supField.GetValue(rps)?.ToString() ?? "";
                        canUseForward = supName.IndexOf("Forward", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        supName.IndexOf("Both", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }

                if (lodModeType != null && Enum.IsDefined(lodModeType, "OverrideQualitySettings"))
                {
                    lodBiasModeField = fsType.GetField("lodBiasMode", inst);
                    lodBiasField = fsType.GetField("lodBias", inst);
                    overrideLodBiasMode = Enum.Parse(lodModeType, "OverrideQualitySettings");
                    if (Enum.IsDefined(fieldEnumType, "LODBiasMode") && Enum.IsDefined(fieldEnumType, "LODBias"))
                    {
                        lodBiasModeFieldEnum = Enum.Parse(fieldEnumType, "LODBiasMode");
                        lodBiasFieldEnum = Enum.Parse(fieldEnumType, "LODBias");
                        lodBiasModeBit = Convert.ToUInt32(lodBiasModeFieldEnum);
                        lodBiasBit = Convert.ToUInt32(lodBiasFieldEnum);
                    }
                }

                var maxLodModeType = asm.GetType("UnityEngine.Rendering.HighDefinition.MaximumLODLevelMode", false);
                if (maxLodModeType != null && Enum.IsDefined(maxLodModeType, "OverrideQualitySettings") &&
                    Enum.IsDefined(fieldEnumType, "MaximumLODLevelMode") && Enum.IsDefined(fieldEnumType, "MaximumLODLevel"))
                {
                    maxLodModeField = fsType.GetField("maximumLODLevelMode", inst);
                    maxLodField = fsType.GetField("maximumLODLevel", inst);
                    overrideMaxLodMode = Enum.Parse(maxLodModeType, "OverrideQualitySettings");
                    maxLodModeBit = Convert.ToUInt32(Enum.Parse(fieldEnumType, "MaximumLODLevelMode"));
                    maxLodBit = Convert.ToUInt32(Enum.Parse(fieldEnumType, "MaximumLODLevel"));
                    hasMaxLod = maxLodModeField != null && maxLodField != null;
                }

                materialQualityField = fsType.GetField("materialQuality", inst);
                if (materialQualityField != null && Enum.IsDefined(fieldEnumType, "MaterialQualityLevel") &&
                    Enum.IsDefined(materialQualityField.FieldType, "Low"))
                {
                    lowMaterialQuality = Enum.Parse(materialQualityField.FieldType, "Low");
                    materialQualityBit = Convert.ToUInt32(Enum.Parse(fieldEnumType, "MaterialQualityLevel"));
                    hasMaterialQuality = true;
                }

                var names = new List<string>(BalancedDisableFields);
                if (mode == HdrpVrPerformanceMode.Performance || mode == HdrpVrPerformanceMode.PerformanceLite ||
                    mode == HdrpVrPerformanceMode.UltraFast || mode == HdrpVrPerformanceMode.Forward ||
                    mode == HdrpVrPerformanceMode.ForwardFast)
                    names.AddRange(PerformanceExtraDisableFields);
                if (mode == HdrpVrPerformanceMode.PerformanceLite)
                    names.AddRange(PerformanceLiteExtraDisableFields);
                if (mode == HdrpVrPerformanceMode.UltraFast)
                    names.AddRange(UltraFastExtraDisableFields);
                if (mode == HdrpVrPerformanceMode.ForwardFast)
                    names.AddRange(ForwardFastExtraDisableFields);

                var enums = new List<object>(names.Count);
                var bits = new List<uint>(names.Count);
                for (int i = 0; i < names.Count; ++i)
                {
                    if (!Enum.IsDefined(fieldEnumType, names[i])) continue;
                    var e = Enum.Parse(fieldEnumType, names[i]);
                    enums.Add(e);
                    bits.Add(Convert.ToUInt32(e));
                }
                disableFieldEnums = enums.ToArray();
                disableFieldBits = bits.ToArray();
                valid = disableFieldEnums.Length > 0;
            }
            catch (Exception ex)
            {
                log?.Invoke("HDRP_VR_PROFILE_UNAVAILABLE reason=" + ex.Message);
                valid = false;
            }
        }

        internal struct Scope : IDisposable
        {
            readonly HdrpVrFrameProfile owner;
            internal Scope(HdrpVrFrameProfile owner) { this.owner = owner; }
            public void Dispose() { owner?.End(); }
        }

        float EffectiveLodBias()
        {
            if (lodBiasOverride > 0f) return lodBiasOverride;
            if (mode == HdrpVrPerformanceMode.UltraFast || mode == HdrpVrPerformanceMode.ForwardFast ||
                mode == HdrpVrPerformanceMode.PerformanceLite) return 0.35f;
            if (mode == HdrpVrPerformanceMode.Performance || mode == HdrpVrPerformanceMode.Forward) return 0.65f;
            return 0f;
        }

        internal void EnsureSessionQuality()
        {
            if (!valid || sessionQualityApplied) return;
            if (mode != HdrpVrPerformanceMode.PerformanceLite &&
                mode != HdrpVrPerformanceMode.UltraFast &&
                mode != HdrpVrPerformanceMode.ForwardFast)
                return;
            try
            {
                hasSavedSkinWeights = false;
                if (skinWeightsProp != null && skinWeightsProp.CanRead && skinWeightsProp.CanWrite && twoBonesSkinWeight != null)
                {
                    savedSkinWeights = skinWeightsProp.GetValue(null, null);
                    hasSavedSkinWeights = true;
                }
                savedAniso = QualitySettings.anisotropicFiltering;
                savedSoftParticles = QualitySettings.softParticles;
                savedRealtimeProbes = QualitySettings.realtimeReflectionProbes;
                savedParticleBudget = QualitySettings.particleRaycastBudget;
                savedQualityLodBias = QualitySettings.lodBias;
                savedQualityMaxLod = QualitySettings.maximumLODLevel;
                hasSavedLodCrossFade = false;
                if (lodCrossFadeProp != null && lodCrossFadeProp.CanRead && lodCrossFadeProp.CanWrite)
                {
                    savedLodCrossFade = (bool)lodCrossFadeProp.GetValue(null, null);
                    hasSavedLodCrossFade = true;
                }

                // Arm rollback before the first mutation so any partial failure restores every field.
                sessionQualityApplied = true;
                if (hasSavedSkinWeights) skinWeightsProp.SetValue(null, twoBonesSkinWeight, null);
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                QualitySettings.softParticles = false;
                QualitySettings.realtimeReflectionProbes = false;
                QualitySettings.particleRaycastBudget = 0;
                float lod = EffectiveLodBias();
                if (lod > 0f && QualitySettings.lodBias > lod) QualitySettings.lodBias = lod;
                if (QualitySettings.maximumLODLevel < 1) QualitySettings.maximumLODLevel = 1;
                if (hasSavedLodCrossFade && savedLodCrossFade)
                    lodCrossFadeProp.SetValue(null, false, null);

                if (!sessionQualityLogged)
                {
                    sessionQualityLogged = true;
                    log?.Invoke("HDRP_VR_SESSION_QUALITY active skin=" + (hasSavedSkinWeights ? skinWeightsProp.GetValue(null, null) : "n/a") +
                        " origSkin=" + (hasSavedSkinWeights ? savedSkinWeights : "n/a") + " lod=" + QualitySettings.lodBias.ToString("0.##") +
                        " maxLod=" + QualitySettings.maximumLODLevel);
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("HDRP_VR_SESSION_QUALITY_ERROR " + ex.Message);
                RestoreSessionQuality();
            }
        }

        internal void RestoreSessionQuality()
        {
            if (!sessionQualityApplied) return;
            sessionQualityApplied = false;
            if (hasSavedSkinWeights && skinWeightsProp != null)
            {
                try { skinWeightsProp.SetValue(null, savedSkinWeights, null); } catch { }
                hasSavedSkinWeights = false;
            }
            try { QualitySettings.anisotropicFiltering = savedAniso; } catch { }
            try { QualitySettings.softParticles = savedSoftParticles; } catch { }
            try { QualitySettings.realtimeReflectionProbes = savedRealtimeProbes; } catch { }
            try { QualitySettings.particleRaycastBudget = savedParticleBudget; } catch { }
            try { QualitySettings.lodBias = savedQualityLodBias; } catch { }
            try { QualitySettings.maximumLODLevel = savedQualityMaxLod; } catch { }
            if (hasSavedLodCrossFade && lodCrossFadeProp != null)
            {
                try { lodCrossFadeProp.SetValue(null, savedLodCrossFade, null); } catch { }
                hasSavedLodCrossFade = false;
            }
        }

        internal Scope Begin(Camera camera)
        {
            if (!valid || camera == null || activeData != null) return default(Scope);
            int camId = camera.GetInstanceID();
            Component data = (cachedCameraId == camId && cachedComponent != null) ? cachedComponent : null;
            if (data == null)
            {
                data = camera.GetComponent(additionalType);
                cachedCameraId = camId;
                cachedComponent = data;
            }
            if (data == null) return default(Scope);
            try
            {
                savedCustom = (bool)customRenderingSettingsField.GetValue(data);
                savedSettings = customFrameSettingsField.GetValue(data);
                savedMask = overrideMaskField.GetValue(data);
                activeData = data;

                int dataId = data.GetInstanceID();
                if (cachedSettings == null || cachedMask == null || cachedDataId != dataId)
                {
                    object fs = customFrameSettingsField.GetValue(data);
                    object maskWrapper = overrideMaskField.GetValue(data);
                    object bitArray = maskBitArrayField.GetValue(maskWrapper);

                    var bitArgs = new object[2];
                    var fsArgs = new object[2];
                    for (int i = 0; i < disableFieldEnums.Length; ++i)
                    {
                        fsArgs[0] = disableFieldEnums[i];
                        fsArgs[1] = false;
                        setEnabledMethod.Invoke(fs, fsArgs);
                        bitArgs[0] = disableFieldBits[i];
                        bitArgs[1] = true;
                        setBitMethod.Invoke(bitArray, bitArgs);
                    }

                    bool appliedForward = false;
                    if ((mode == HdrpVrPerformanceMode.Forward || mode == HdrpVrPerformanceMode.ForwardFast) &&
                        canUseForward && setLitShaderModeMethod != null && forwardLitMode != null && litShaderModeFieldEnum != null)
                    {
                        setLitShaderModeMethod.Invoke(fs, new[] { forwardLitMode });
                        bitArgs[0] = litShaderModeBit;
                        bitArgs[1] = true;
                        setBitMethod.Invoke(bitArray, bitArgs);
                        appliedForward = true;
                    }

                    float effectiveLod = EffectiveLodBias();
                    if (effectiveLod > 0f && lodBiasModeField != null && lodBiasField != null && overrideLodBiasMode != null &&
                        lodBiasModeFieldEnum != null && lodBiasFieldEnum != null)
                    {
                        lodBiasModeField.SetValue(fs, overrideLodBiasMode);
                        lodBiasField.SetValue(fs, effectiveLod);
                        bitArgs[0] = lodBiasModeBit; bitArgs[1] = true; setBitMethod.Invoke(bitArray, bitArgs);
                        bitArgs[0] = lodBiasBit; bitArgs[1] = true; setBitMethod.Invoke(bitArray, bitArgs);
                    }

                    if ((mode == HdrpVrPerformanceMode.PerformanceLite || mode == HdrpVrPerformanceMode.UltraFast ||
                         mode == HdrpVrPerformanceMode.ForwardFast) && hasMaxLod)
                    {
                        maxLodModeField.SetValue(fs, overrideMaxLodMode);
                        maxLodField.SetValue(fs, 1);
                        bitArgs[0] = maxLodModeBit; bitArgs[1] = true; setBitMethod.Invoke(bitArray, bitArgs);
                        bitArgs[0] = maxLodBit; bitArgs[1] = true; setBitMethod.Invoke(bitArray, bitArgs);
                    }

                    if ((mode == HdrpVrPerformanceMode.Performance || mode == HdrpVrPerformanceMode.PerformanceLite ||
                         mode == HdrpVrPerformanceMode.UltraFast || mode == HdrpVrPerformanceMode.ForwardFast) && hasMaterialQuality)
                    {
                        materialQualityField.SetValue(fs, lowMaterialQuality);
                        bitArgs[0] = materialQualityBit; bitArgs[1] = true; setBitMethod.Invoke(bitArray, bitArgs);
                    }

                    maskBitArrayField.SetValue(maskWrapper, bitArray);
                    cachedSettings = fs;
                    cachedMask = maskWrapper;
                    cachedDataId = dataId;
                    cachedForward = appliedForward;
                    cachedLod = effectiveLod;
                }

                customRenderingSettingsField.SetValue(data, true);
                customFrameSettingsField.SetValue(data, cachedSettings);
                overrideMaskField.SetValue(data, cachedMask);

                if (mode != HdrpVrPerformanceMode.Balanced)
                {
                    savedShadows = QualitySettings.shadows;
                    savedShadowDistance = QualitySettings.shadowDistance;
                    savedShadowOverride = true;
                    if (savedShadows != ShadowQuality.Disable) QualitySettings.shadows = ShadowQuality.Disable;
                    if (savedShadowDistance > 0f) QualitySettings.shadowDistance = 0f;
                }

                if (!logged)
                {
                    logged = true;
                    log?.Invoke("HDRP_VR_PROFILE active mode=" + mode + " forward=" + cachedForward +
                        " disabledFields=" + disableFieldEnums.Length + " lodBias=" + cachedLod.ToString("0.##") +
                        " fixedDt=" + Time.fixedDeltaTime.ToString("0.####") +
                        " farClip=" + camera.farClipPlane.ToString("0.#") +
                        " origShadows=" + savedShadows + ":" + savedShadowDistance.ToString("0.#"));
                }
                return new Scope(this);
            }
            catch (Exception ex)
            {
                End();
                log?.Invoke("HDRP_VR_PROFILE_ERROR " + ex.Message);
                return default(Scope);
            }
        }

        void End()
        {
            if (savedShadowOverride)
            {
                savedShadowOverride = false;
                try
                {
                    if (QualitySettings.shadows != savedShadows) QualitySettings.shadows = savedShadows;
                    if (QualitySettings.shadowDistance != savedShadowDistance) QualitySettings.shadowDistance = savedShadowDistance;
                }
                catch { }
            }
            var data = activeData;
            activeData = null;
            if (data == null) return;
            try
            {
                customRenderingSettingsField.SetValue(data, savedCustom);
                customFrameSettingsField.SetValue(data, savedSettings);
                overrideMaskField.SetValue(data, savedMask);
            }
            catch { }
            finally
            {
                savedSettings = null;
                savedMask = null;
            }
        }
    }

    // Unity 6 HDRP Native Multi-Pass XR Stereo with Shared Culling.
    // Runs ONE camera.Render() call containing two XRPass instances (multipassId 0 and 1)
    // that share cullingPassId = 0 with a conservative stereo union frustum while rendering
    // directly into separate Texture2D eye targets (preserving mobile TBDR GMEM binning).
    internal sealed class HdrpSharedStereoCull : IDisposable
    {
        const string HarmonyOwner = "dev.codex.unityvrinjector.hdrp.multipass";

        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrReadHiddenAreaMesh", CallingConvention = CallingConvention.Cdecl)]
        static extern int ReadOpenVrHiddenArea(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);

        [ThreadStatic] static Camera activeCamera;
        [ThreadStatic] static object activePass0;
        [ThreadStatic] static object activePass1;
        [ThreadStatic] static MethodInfo activeAddPass;
        [ThreadStatic] static object[] activeAddPassArgs;
        [ThreadStatic] static bool activePass0Transferred;
        [ThreadStatic] static bool activePass1Transferred;

        readonly Harmony harmony = new Harmony(HarmonyOwner);
        readonly Action<string> log;
        readonly bool useOcclusionMesh;

        readonly Type createInfoType;
        readonly MethodInfo addCameraMethod;
        readonly MethodInfo addPassMethod;
        readonly MethodInfo createDefaultPassMethod;
        readonly MethodInfo addViewMethod;
        readonly MethodInfo releasePassMethod;
        readonly MethodInfo xrPassEnabledGet;
        readonly MethodInfo xrPassViewCountGet;
        readonly MethodInfo isHdrOutputPropGet;
        readonly MethodInfo drawUiOverlayMethod;
        readonly MethodInfo renderScreenSpaceUiMethod;
        readonly ConstructorInfo xrViewCtor;
        readonly int xrViewCtorArgCount;
        readonly FieldInfo xrOcclusionMaterialField;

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

        readonly MethodInfo tryGetCullingParamsMethod;
        readonly PropertyInfo cpStereoViewProp;
        readonly PropertyInfo cpStereoProjProp;
        readonly PropertyInfo cpStereoSepProp;
        readonly PropertyInfo cpCullingOptionsProp;
        readonly PropertyInfo cpShadowDistanceProp;
        readonly Type cullingOptionsEnumType;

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

        bool patched;
        bool faulted;
        bool loggedActive;

        internal bool Ready => patched && !faulted;

        internal static HdrpSharedStereoCull TryCreate(bool useOcclusionMesh, Action<string> log)
        {
            if (!HdrpStereoCapability.IsSupportedHdrpUnityVersion(Application.unityVersion))
                return null;
            var pipeline = UnityPipelineAccess.GetPipeline?.Invoke();
            if (pipeline == null || pipeline.GetType().FullName != "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                return null;
            try
            {
                var inst = new HdrpSharedStereoCull(useOcclusionMesh, log);
                if (inst.Ready) return inst;
                inst.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                log?.Invoke("HDRP_MULTIPASS_UNAVAILABLE reason=" + ex.Message);
                return null;
            }
        }

        HdrpSharedStereoCull(bool useOcclusionMesh, Action<string> log)
        {
            this.useOcclusionMesh = useOcclusionMesh;
            this.log = log;

            const BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags anyStat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            Assembly coreAsm = null;
            Assembly hdrpAsm = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = asm.GetName().Name;
                if (an == "Unity.RenderPipelines.Core.Runtime") coreAsm = asm;
                else if (an == "Unity.RenderPipelines.HighDefinition.Runtime") hdrpAsm = asm;
            }
            if (coreAsm == null) return;

            var xrLayoutType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRLayout", false);
            var xrPassType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRPass", false);
            var xrViewType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRView", false);
            var xrSystemType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRSystem", false);
            createInfoType = coreAsm.GetType("UnityEngine.Experimental.Rendering.XRPassCreateInfo", false);
            if (xrLayoutType == null || xrPassType == null || xrViewType == null || createInfoType == null)
                return;

            addCameraMethod = xrLayoutType.GetMethod("AddCamera", anyInst, null, new[] { typeof(Camera), typeof(bool) }, null);
            addPassMethod = xrLayoutType.GetMethod("AddPass", anyInst, null, new[] { typeof(Camera), xrPassType }, null);
            createDefaultPassMethod = xrPassType.GetMethod("CreateDefault", anyStat, null, new[] { createInfoType }, null);
            addViewMethod = xrPassType.GetMethod("AddView", anyInst, null, new[] { xrViewType }, null);
            releasePassMethod = xrPassType.GetMethod("Release", anyInst, null, Type.EmptyTypes, null);
            xrPassEnabledGet = xrPassType.GetProperty("enabled", anyInst)?.GetGetMethod(true);
            xrPassViewCountGet = xrPassType.GetProperty("viewCount", anyInst)?.GetGetMethod(true);
            xrPassEnabledGet = xrPassType.GetProperty("enabled", anyInst)?.GetGetMethod(true);
            xrPassViewCountGet = xrPassType.GetProperty("viewCount", anyInst)?.GetGetMethod(true);
            isHdrOutputPropGet = xrPassType.GetProperty("isHDRDisplayOutputActive", anyInst)?.GetGetMethod(true);
            drawUiOverlayMethod = typeof(Camera).Assembly.GetType("UnityEngine.Rendering.ScriptableRenderContext", false)?
                .GetMethod("DrawUIOverlay", anyInst, null, new[] { typeof(Camera) }, null);
            var hpType = hdrpAsm?.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
            if (hpType != null)
            {
                foreach (var m in hpType.GetMethods(anyInst))
                    if (m.Name == "RenderScreenSpaceOverlayUI") { renderScreenSpaceUiMethod = m; break; }
            }
            xrOcclusionMaterialField = xrSystemType?.GetField("s_OcclusionMeshMaterial", anyStat);

            xrViewCtor = HdrpSinglePassStereo.ResolveXrViewCtor(xrViewType, out xrViewCtorArgCount);
            if (xrViewCtorArgCount > 0) viewCtorArgs = new object[xrViewCtorArgCount];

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

            foreach (var m in typeof(Camera).GetMethods(anyInst))
            {
                if (m.Name == "TryGetCullingParameters" && m.GetParameters().Length == 1)
                {
                    tryGetCullingParamsMethod = m;
                    break;
                }
            }
            if (tryGetCullingParamsMethod != null)
            {
                var cpType = tryGetCullingParamsMethod.GetParameters()[0].ParameterType.GetElementType();
                if (cpType != null)
                {
                    cpStereoViewProp = cpType.GetProperty("stereoViewMatrix", anyInst);
                    cpStereoProjProp = cpType.GetProperty("stereoProjectionMatrix", anyInst);
                    cpStereoSepProp = cpType.GetProperty("stereoSeparationDistance", anyInst);
                    cpCullingOptionsProp = cpType.GetProperty("cullingOptions", anyInst);
                    cpShadowDistanceProp = cpType.GetProperty("shadowDistance", anyInst);
                    cullingOptionsEnumType = cpCullingOptionsProp?.PropertyType;
                }
            }

            if (addCameraMethod == null || addPassMethod == null || createDefaultPassMethod == null ||
                addViewMethod == null || releasePassMethod == null || xrPassEnabledGet == null ||
                xrPassViewCountGet == null ||
                xrViewCtor == null || viewCtorArgs == null ||
                ciRenderTarget == null || ciRenderTargetDesc == null || ciCullingParameters == null ||
                tryGetCullingParamsMethod == null)
                return;

            try
            {
                var prefix = typeof(HdrpSharedStereoCull).GetMethod("OnAddCamera", anyStat);
                harmony.Patch(addCameraMethod, prefix: new HarmonyMethod(prefix));
                if (isHdrOutputPropGet != null)
                {
                    var hdrPrefix = typeof(HdrpSharedStereoCull).GetMethod("OnIsHdrDisplayOutputActive", anyStat);
                    harmony.Patch(isHdrOutputPropGet, prefix: new HarmonyMethod(hdrPrefix));
                }
                if (drawUiOverlayMethod != null)
                {
                    var uiPrefix = typeof(HdrpSharedStereoCull).GetMethod("OnDrawUiOverlay", anyStat);
                    harmony.Patch(drawUiOverlayMethod, prefix: new HarmonyMethod(uiPrefix));
                }
                if (renderScreenSpaceUiMethod != null)
                {
                    var ssUiPrefix = typeof(HdrpSharedStereoCull).GetMethod("OnRenderScreenSpaceOverlayUI", anyStat);
                    harmony.Patch(renderScreenSpaceUiMethod, prefix: new HarmonyMethod(ssUiPrefix));
                }
                patched = true;
            }
            catch
            {
                try { harmony.UnpatchSelf(); } catch { }
                patched = false;
                throw;
            }
            log?.Invoke("HDRP_MULTIPASS_INSTALLED occlusionMesh=" + useOcclusionMesh +
                " suppressUi=" + (renderScreenSpaceUiMethod != null));
        }

        static bool OnDrawUiOverlay(Camera camera)
        {
            return activeCamera == null || !ReferenceEquals(camera, activeCamera);
        }

        static bool OnRenderScreenSpaceOverlayUI()
        {
            return activeCamera == null;
        }

        static bool OnAddCamera(object __instance, Camera camera, bool enableXR)
        {
            if (activeCamera == null || !ReferenceEquals(camera, activeCamera) ||
                activePass0 == null || activePass1 == null)
                return true;
            var args = activeAddPassArgs;
            args[0] = camera;
            args[1] = activePass0;
            activeAddPass.Invoke(__instance, args);
            activePass0Transferred = true;
            args[1] = activePass1;
            activeAddPass.Invoke(__instance, args);
            activePass1Transferred = true;
            return false;
        }

        static bool OnIsHdrDisplayOutputActive(ref bool __result)
        {
            if (activeCamera == null) return true;
            __result = false;
            return false;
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
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, name = "UGEVR XR MP Occlusion " + eye };
            mesh.vertices = verts;
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            occlusionMeshes[eye] = mesh;
            return mesh;
        }

        object CreateEyePass(RenderTexture eye, object cullParams, int multipassId, bool isLastCameraPass,
            Matrix4x4 proj, Matrix4x4 view, Mesh occlusionMesh)
        {
            object info = Activator.CreateInstance(createInfoType);
            ciRenderTarget.SetValue(info, new RenderTargetIdentifier(eye));
            ciRenderTargetDesc.SetValue(info, eye.descriptor);
            ciCullingParameters.SetValue(info, cullParams);
            if (ciOcclusionMeshMaterial != null && xrOcclusionMaterialField != null)
                ciOcclusionMeshMaterial.SetValue(info, xrOcclusionMaterialField.GetValue(null));
            if (ciOcclusionMeshScale != null) ciOcclusionMeshScale.SetValue(info, 1f);
            if (ciScaledWidth != null) ciScaledWidth.SetValue(info, eye.width);
            if (ciScaledHeight != null) ciScaledHeight.SetValue(info, eye.height);
            if (ciMultipassId != null) ciMultipassId.SetValue(info, multipassId);
            if (ciCullingPassId != null) ciCullingPassId.SetValue(info, 0);
            // Mark the final eye pass as isLastCameraPass=true so HDRP invokes balanced
            // EndCameraRendering callbacks; 2D UI is suppressed separately by Harmony prefixes.
            if (ciIsLastCameraPass != null) ciIsLastCameraPass.SetValue(info, isLastCameraPass);

            createPassArgBuf[0] = info;
            object pass = createDefaultPassMethod.Invoke(null, createPassArgBuf);
            try
            {
                HdrpSinglePassStereo.FillXrViewArgs(viewCtorArgs, xrViewCtorArgCount,
                    proj, view, new Rect(0, 0, eye.width, eye.height), occlusionMesh, 0);
                addViewArgBuf[0] = xrViewCtor.Invoke(viewCtorArgs);
                addViewMethod.Invoke(pass, addViewArgBuf);
                bool enabled = (bool)xrPassEnabledGet.Invoke(pass, null);
                int views = (int)xrPassViewCountGet.Invoke(pass, null);
                if (!enabled || views != 1)
                    throw new InvalidOperationException(!enabled ? "xr_pass_disabled" : "xr_pass_view_count_mismatch");
                return pass;
            }
            catch
            {
                try { releasePassMethod.Invoke(pass, null); } catch { }
                throw;
            }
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
            if (!HdrpSinglePassStereo.IsHdrpPipelineActive()) return false;
            try
            {
                Matrix4x4 leftView = ComputeWorldToCameraMatrix(leftPos, leftRot);
                Matrix4x4 rightView = ComputeWorldToCameraMatrix(rightPos, rightRot);

                float ipd = Vector3.Distance(leftPos, rightPos);
                HdrpSinglePassStereo.BuildConservativeStereoUnion(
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
                object pass0 = CreateEyePass(leftEye, cullParams, 0, false, leftProj, leftView, occ0);
                object pass1 = null;
                bool pass0Transferred = false;
                bool pass1Transferred = false;
                try
                {
                    pass1 = CreateEyePass(rightEye, cullParams, 1, true, rightProj, rightView, occ1);
                    activeCamera = camera;
                    activePass0 = pass0;
                    activePass1 = pass1;
                    activeAddPass = addPassMethod;
                    activeAddPassArgs = addPassArgBuf;
                    activePass0Transferred = false;
                    activePass1Transferred = false;
                    try
                    {
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 9);
                        camera.Render();
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 10);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 11);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 12);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 13);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 14);
                    }
                    finally
                    {
                        pass0Transferred = activePass0Transferred;
                        pass1Transferred = activePass1Transferred;
                        activeCamera = null;
                        activePass0 = null;
                        activePass1 = null;
                        activeAddPass = null;
                        activeAddPassArgs = null;
                        activePass0Transferred = false;
                        activePass1Transferred = false;
                    }
                }
                finally
                {
                    // Once AddPass transfers a pass into XRLayout, Unity's XRSystem.EndLayout()
                    // owns releasing it. Only release passes that were never transferred.
                    if (pass1 != null && !pass1Transferred) { try { releasePassMethod.Invoke(pass1, null); } catch { } }
                    if (pass0 != null && !pass0Transferred) { try { releasePassMethod.Invoke(pass0, null); } catch { } }
                }

                if (!pass0Transferred || !pass1Transferred)
                {
                    faulted = true;
                    log?.Invoke("HDRP_MULTIPASS_FALLBACK reason=xr_layout_not_registered");
                    return false;
                }

                if (!loggedActive)
                {
                    loggedActive = true;
                    log?.Invoke("HDRP_MULTIPASS_ACTIVE width=" + leftEye.width + " height=" + leftEye.height +
                        " occlusion=" + (occ0 != null && occ1 != null));
                }
                return true;
            }
            catch (Exception ex)
            {
                faulted = true;
                log?.Invoke("HDRP_MULTIPASS_FALLBACK reason=" + ex.Message);
                return false;
            }
        }

        public void Dispose()
        {
            if (patched)
            {
                try { if (addCameraMethod != null) harmony.Unpatch(addCameraMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (isHdrOutputPropGet != null) harmony.Unpatch(isHdrOutputPropGet, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (drawUiOverlayMethod != null) harmony.Unpatch(drawUiOverlayMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (renderScreenSpaceUiMethod != null) harmony.Unpatch(renderScreenSpaceUiMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
                patched = false;
            }
            for (int i = 0; i < 2; ++i)
            {
                if (occlusionMeshes[i] != null)
                {
                    Object.Destroy(occlusionMeshes[i]);
                    occlusionMeshes[i] = null;
                }
            }
        }
    }

    // Unity 6 HDRP Single-Pass Instanced (SPI) Stereo route (opt-in).
    internal sealed class HdrpSinglePassStereo : IDisposable
    {
        const string HarmonyOwner = "dev.codex.unityvrinjector.hdrp.spi";

        [DllImport("UnityVRRenderBridge.dll", EntryPoint = "UgevrReadHiddenAreaMesh", CallingConvention = CallingConvention.Cdecl)]
        static extern int ReadOpenVrHiddenArea(int eye, IntPtr pairs, int capacity, out int count, out ulong generation);

        [ThreadStatic] static Camera activeCamera;
        [ThreadStatic] static object activePass;
        [ThreadStatic] static MethodInfo activeAddPass;
        [ThreadStatic] static object[] activeAddPassArgs;
        [ThreadStatic] static bool activePassTransferred;

        readonly Harmony harmony = new Harmony(HarmonyOwner);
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
        int nextUniformProbeFrame;
        int uniformProbeCameraId;
        bool rightEyeSliceVerified;
        RenderTexture sliceProbeRt;
        Texture2D sliceProbeTex;
        bool patched;
        bool faulted;
        bool loggedActive;

        internal bool Ready => patched && !faulted;

        internal static bool IsHdrpPipelineActive()
        {
            var pipeline = UnityPipelineAccess.GetPipeline?.Invoke();
            return pipeline != null &&
                pipeline.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset";
        }

        internal static ConstructorInfo ResolveXrViewCtor(Type xrViewType, out int argCount)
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
                typeof(Matrix4x4), typeof(Matrix4x4), typeof(Rect), typeof(Mesh), typeof(int)
            }, null);
            if (ctor5 != null) { argCount = 5; return ctor5; }
            argCount = 0;
            return null;
        }

        internal static void FillXrViewArgs(object[] buf, int argCount, Matrix4x4 proj, Matrix4x4 view,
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

        internal static HdrpStereoProbeInput ProbeCapability(bool spiRequested, bool multiPassRequested)
        {
            var pipeline = UnityPipelineAccess.GetPipeline?.Invoke();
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

        internal static HdrpSinglePassStereo TryCreate(bool useOcclusionMesh, HdrpStereoDecision decision, Action<string> log)
        {
            if (!decision.SpiAdmitted)
            {
                log?.Invoke("HDRP_SPI_SKIPPED reason=" + decision.Reason);
                return null;
            }
            try
            {
                var spi = new HdrpSinglePassStereo(useOcclusionMesh, log);
                if (spi.Ready) return spi;
                spi.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                log?.Invoke("HDRP_SPI_UNAVAILABLE reason=" + ex.Message);
                return null;
            }
        }

        HdrpSinglePassStereo(bool useOcclusionMesh, Action<string> log)
        {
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
            var textureXrType = coreAsm.GetType("UnityEngine.Rendering.TextureXR", true);

            addCameraMethod = xrLayoutType.GetMethod("AddCamera", anyInst, null, new[] { typeof(Camera), typeof(bool) }, null);
            addPassMethod = xrLayoutType.GetMethod("AddPass", anyInst, null, new[] { typeof(Camera), xrPassType }, null);
            isHdrDisplayOutputActiveGetter = xrPassType.GetProperty("isHDRDisplayOutputActive", anyInst)?.GetGetMethod(true);
            drawUiOverlayMethod = typeof(Camera).Assembly.GetType("UnityEngine.Rendering.ScriptableRenderContext", false)?
                .GetMethod("DrawUIOverlay", anyInst, null, new[] { typeof(Camera) }, null);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name == "Unity.RenderPipelines.HighDefinition.Runtime")
                {
                    var hpType = asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                    if (hpType != null)
                    {
                        foreach (var m in hpType.GetMethods(anyInst))
                            if (m.Name == "RenderScreenSpaceOverlayUI") { renderScreenSpaceUiMethod = m; break; }
                    }
                    break;
                }
            }
            createDefaultPassMethod = xrPassType.GetMethod("CreateDefault", anyStat, null, new[] { createInfoType }, null);
            addViewMethod = xrPassType.GetMethod("AddView", anyInst, null, new[] { xrViewType }, null);
            releasePassMethod = xrPassType.GetMethod("Release", anyInst, null, Type.EmptyTypes, null);
            xrPassEnabledGet = xrPassType.GetProperty("enabled", anyInst)?.GetGetMethod(true);
            xrPassViewCountGet = xrPassType.GetProperty("viewCount", anyInst)?.GetGetMethod(true);

            textureXrMaxViewsProp = textureXrType.GetProperty("maxViews", anyStat);
            textureXrSlicesProp = textureXrType.GetProperty("slices", anyStat);
            var slicesGet = textureXrSlicesProp?.GetGetMethod(true);
            if (slicesGet != null)
                getXrSlices = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), slicesGet, false);
            xrSinglePassAllowedProp = xrSystemType.GetProperty("singlePassAllowed", anyStat);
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

            rtiSliceCtor = typeof(RenderTargetIdentifier).GetConstructor(new[]
            {
                typeof(Texture), typeof(int), typeof(CubemapFace), typeof(int)
            });

            if (addCameraMethod == null || addPassMethod == null || createDefaultPassMethod == null ||
                addViewMethod == null || releasePassMethod == null || xrPassEnabledGet == null ||
                xrPassViewCountGet == null || textureXrMaxViewsProp == null ||
                ciRenderTarget == null || ciRenderTargetDesc == null || ciCullingParameters == null ||
                xrViewCtor == null || viewCtorArgs == null || tryGetCullingParamsMethod == null || rtiSliceCtor == null)
                return;

            try
            {
                var prefix = typeof(HdrpSinglePassStereo).GetMethod("OnAddCamera", BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(addCameraMethod, prefix: new HarmonyMethod(prefix));
                if (isHdrDisplayOutputActiveGetter != null)
                {
                    var hdrPrefix = typeof(HdrpSinglePassStereo).GetMethod("OnIsHdrDisplayOutputActive", BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(isHdrDisplayOutputActiveGetter, prefix: new HarmonyMethod(hdrPrefix));
                }
                if (drawUiOverlayMethod != null)
                {
                    var uiPrefix = typeof(HdrpSinglePassStereo).GetMethod("OnDrawUiOverlay", BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(drawUiOverlayMethod, prefix: new HarmonyMethod(uiPrefix));
                }
                if (renderScreenSpaceUiMethod != null)
                {
                    var ssPrefix = typeof(HdrpSinglePassStereo).GetMethod("OnRenderScreenSpaceOverlayUI", BindingFlags.Static | BindingFlags.NonPublic);
                    harmony.Patch(renderScreenSpaceUiMethod, prefix: new HarmonyMethod(ssPrefix));
                }
                patched = true;
            }
            catch
            {
                try { harmony.UnpatchSelf(); } catch { }
                patched = false;
                throw;
            }
            log?.Invoke("HDRP_SPI_INSTALLED occlusionMesh=" + useOcclusionMesh +
                " suppressUi=" + (renderScreenSpaceUiMethod != null));
        }

        static bool OnAddCamera(object __instance, Camera camera, bool enableXR)
        {
            if (activeCamera == null || !ReferenceEquals(camera, activeCamera) || activePass == null)
                return true;
            var args = activeAddPassArgs;
            args[0] = camera;
            args[1] = activePass;
            activeAddPass.Invoke(__instance, args);
            activePassTransferred = true;
            return false;
        }

        static bool OnDrawUiOverlay(Camera camera)
        {
            return activeCamera == null || !ReferenceEquals(camera, activeCamera);
        }

        static bool OnRenderScreenSpaceOverlayUI()
        {
            return activeCamera == null;
        }

        static bool OnIsHdrDisplayOutputActive(ref bool __result)
        {
            if (activeCamera == null) return true;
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

        void EnsureCachedCreateInfo()
        {
            object occMat = (ciOcclusionMeshMaterial != null && xrOcclusionMaterialField != null)
                ? xrOcclusionMaterialField.GetValue(null) : null;
            if (cachedCreateInfoValid && cachedCreateInfo != null &&
                ReferenceEquals(occMat, cachedOcclusionMaterial))
                return;
            object info = Activator.CreateInstance(createInfoType);
            ciRenderTarget.SetValue(info, stereoArrayRti);
            ciRenderTargetDesc.SetValue(info, stereoArray.descriptor);
            if (ciOcclusionMeshMaterial != null && occMat != null)
                ciOcclusionMeshMaterial.SetValue(info, occMat);
            if (ciOcclusionMeshScale != null) ciOcclusionMeshScale.SetValue(info, 1f);
            if (ciScaledWidth != null) ciScaledWidth.SetValue(info, stereoArray.width);
            if (ciScaledHeight != null) ciScaledHeight.SetValue(info, stereoArray.height);
            if (ciMultipassId != null) ciMultipassId.SetValue(info, 0);
            if (ciCullingPassId != null) ciCullingPassId.SetValue(info, 0);
            // Single-pass stereo is the sole/final camera pass, so mark isLastCameraPass=true
            // for balanced EndCameraRendering callbacks; 2D UI is suppressed by Harmony prefixes.
            if (ciIsLastCameraPass != null) ciIsLastCameraPass.SetValue(info, true);
            cachedCreateInfo = info;
            cachedOcclusionMaterial = occMat;
            cachedCreateInfoValid = true;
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
            if (!IsHdrpPipelineActive()) return false;
            try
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

                Matrix4x4 leftView = Matrix4x4.TRS(leftPos, leftRot, Vector3.one).inverse;
                leftView.m20 = -leftView.m20; leftView.m21 = -leftView.m21; leftView.m22 = -leftView.m22; leftView.m23 = -leftView.m23;
                Matrix4x4 rightView = Matrix4x4.TRS(rightPos, rightRot, Vector3.one).inverse;
                rightView.m20 = -rightView.m20; rightView.m21 = -rightView.m21; rightView.m22 = -rightView.m22; rightView.m23 = -rightView.m23;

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

                EnsureCachedCreateInfo();
                ciCullingParameters.SetValue(cachedCreateInfo, cullParams);

                createPassArgBuf[0] = cachedCreateInfo;
                object pass = createDefaultPassMethod.Invoke(null, createPassArgBuf);
                bool passTransferred = false;
                try
                {
                    var vp = new Rect(0, 0, stereoArray.width, stereoArray.height);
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
                    FillXrViewArgs(viewCtorArgs, xrViewCtorArgCount, leftProj, leftView, vp, occ0, 0);
                    addViewArgBuf[0] = xrViewCtor.Invoke(viewCtorArgs);
                    addViewMethod.Invoke(pass, addViewArgBuf);
                    FillXrViewArgs(viewCtorArgs, xrViewCtorArgCount, rightProj, rightView, vp, occ1, 1);
                    addViewArgBuf[0] = xrViewCtor.Invoke(viewCtorArgs);
                    addViewMethod.Invoke(pass, addViewArgBuf);

                    bool enabled = (bool)xrPassEnabledGet.Invoke(pass, null);
                    int views = (int)xrPassViewCountGet.Invoke(pass, null);
                    if (!enabled || views != 2)
                        throw new InvalidOperationException(!enabled ? "xr_pass_disabled" : "xr_pass_view_count_mismatch");

                    activeCamera = camera;
                    activePass = pass;
                    activeAddPass = addPassMethod;
                    activeAddPassArgs = addPassArgBuf;
                    activePassTransferred = false;
                    try
                    {
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 9);
                        camera.Render();
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 10);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 11);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 12);
                        passTransferred = activePassTransferred;
                        if (passTransferred)
                        {
                            Graphics.CopyTexture(stereoArray, 0, 0, leftEye, 0, 0);
                            Graphics.CopyTexture(stereoArray, 1, 0, rightEye, 0, 0);
                        }
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 13);
                        if (measurePair) GL.IssuePluginEvent(timingEvent, 14);
                    }
                    finally
                    {
                        passTransferred = activePassTransferred;
                        activeCamera = null;
                        activePass = null;
                        activeAddPass = null;
                        activeAddPassArgs = null;
                        activePassTransferred = false;
                    }
                }
                finally
                {
                    // Once AddPass transfers a pass into XRLayout, Unity's XRSystem.EndLayout()
                    // owns releasing it. Only release the pass if it was never transferred.
                    if (pass != null && !passTransferred)
                    {
                        try { releasePassMethod.Invoke(pass, null); } catch { }
                    }
                }

                if (!passTransferred)
                {
                    faulted = true;
                    log?.Invoke("HDRP_SPI_FALLBACK reason=xr_layout_not_registered");
                    return false;
                }

                if (!VerifyRightEyeSliceRendered(camera, leftEye, rightEye))
                    return false;

                if (!loggedActive)
                {
                    loggedActive = true;
                    log?.Invoke("HDRP_SPI_ACTIVE resolution=" + stereoArray.width + "x" + stereoArray.height +
                        " occlusionMesh=" + (occlusionMeshes[0] != null && occlusionMeshes[1] != null));
                }
                return true;
            }
            catch (Exception ex)
            {
                faulted = true;
                log?.Invoke("HDRP_SPI_FALLBACK reason=" + (ex.InnerException?.Message ?? ex.Message));
                return false;
            }
        }

        // Fail-closed runtime verification that compiled STEREO_INSTANCING_ON variants actually
        // rasterize slice 1. Checks every SPI frame starting on frame 1 until verified:
        // - If left rendered content while right is blank/uniform, immediately fails closed BEFORE
        //   submitting so the caller promotes Multi-Pass XRLayout on the same frame (0 blank submits).
        // - If both eyes remain blank/uniform for 3 frames (e.g. black loading/fade-in screen OR
        //   broken uniform-black SPI), renders a single unpatched non-SPI reference check to leftEye:
        //   * if the reference render has visible content while SPI was blank, fails closed immediately;
        //   * if the reference render is also uniform, the scene itself is genuinely black/loading,
        //     so verification defers cleanly until the scene fades in or the camera changes.
        // - Once right-eye rendering is proven once, probe resources are disposed (0 steady-state cost).
        bool VerifyRightEyeSliceRendered(Camera camera, RenderTexture leftEye, RenderTexture rightEye)
        {
            if (rightEyeSliceVerified) return true;
            int camId = camera != null ? camera.GetInstanceID() : 0;
            if (nextUniformProbeFrame > 0 && camId == uniformProbeCameraId && Time.frameCount < nextUniformProbeFrame)
                return true;
            nextUniformProbeFrame = 0;
            ++spiRenderedFrames;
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
                if (rightEyeBlankStreak >= 3)
                {
                    // Distinguish a genuinely black splash/loading screen from broken SPI
                    // by running one unpatched flat reference render to leftEye (activeCamera is null).
                    bool referenceHasContent = false;
                    if (camera != null)
                    {
                        var savedTarget = camera.targetTexture;
                        try
                        {
                            camera.targetTexture = leftEye;
                            camera.Render();
                            referenceHasContent = SampleHasRenderedContent(leftEye);
                        }
                        finally
                        {
                            camera.targetTexture = savedTarget;
                        }
                    }
                    if (referenceHasContent)
                    {
                        faulted = true;
                        DisposeSliceProbe();
                        log?.Invoke("HDRP_SPI_FALLBACK reason=spi_unverified_uniform_eyes");
                        return false;
                    }
                    rightEyeBlankStreak = 0;
                    uniformProbeCameraId = camId;
                    nextUniformProbeFrame = Time.frameCount + 30;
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
            if (sliceProbeTex != null)
            {
                Object.Destroy(sliceProbeTex);
                sliceProbeTex = null;
            }
        }

        public void Dispose()
        {
            activeCamera = null;
            activePass = null;
            activeAddPass = null;
            activeAddPassArgs = null;
            activePassTransferred = false;
            DisposeSliceProbe();
            if (patched)
            {
                try { if (addCameraMethod != null) harmony.Unpatch(addCameraMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (isHdrDisplayOutputActiveGetter != null) harmony.Unpatch(isHdrDisplayOutputActiveGetter, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (drawUiOverlayMethod != null) harmony.Unpatch(drawUiOverlayMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
                try { if (renderScreenSpaceUiMethod != null) harmony.Unpatch(renderScreenSpaceUiMethod, HarmonyPatchType.All, HarmonyOwner); } catch { }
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
