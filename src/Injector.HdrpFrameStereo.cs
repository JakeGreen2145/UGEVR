using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Reversible Unity 6 HDRP FrameSettings VR performance profile.
    // Snapshots HDAdditionalCameraData before eye rendering and restores exact
    // original structs on End() so desktop/non-VR rendering stays untouched.
    internal sealed class HdrpVrFrameProfile
    {
        readonly HdrpVrPerformanceMode mode;
        readonly float lodBiasOverride;
        readonly bool preserveMotionVectors;
        readonly Action<string> log;
        readonly Type additionalType;
        readonly FieldInfo customRenderingSettingsField;
        readonly FieldInfo customFrameSettingsField;
        readonly FieldInfo overrideMaskField;
        readonly FieldInfo antialiasingField;
        readonly object noneAntialiasing;
        readonly bool disablesAntialiasing;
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
        Camera cachedCamera;
        bool savedCustom;
        object savedSettings;
        object savedMask;
        bool savedAntialiasingOverride;
        object savedAntialiasing;
        bool savedShadowOverride;
        ShadowQuality savedShadows;
        float savedShadowDistance;
        object cachedSettings;
        object cachedMask;
        bool cachedForward;
        float cachedLod;

        // Session-scoped reversible QualitySettings tuning (restored on pause/drain/dispose).
        bool sessionQualityApplied;
        bool sessionQualityLogged;
        // Unity 2017 loads the profile type even on Built-in. Its CoreModule
        // predates SkinWeights, so resolve the optional enum only on HDRP.
        readonly PropertyInfo skinWeightsProp;
        readonly object twoBones;
        object savedSkinWeights;
        AnisotropicFiltering savedAniso;
        bool savedSoftParticles;
        bool savedRealtimeProbes;
        int savedParticleBudget;
        float savedQualityLodBias;
        int savedQualityMaxLod;
        bool hasSavedLodCrossFade;
        bool savedLodCrossFade;
        readonly PropertyInfo lodCrossFadeProp;

        static readonly string[] MotionVectorDisableFields =
        {
            "MotionVectors",
            "ObjectMotionVectors",
            "TransparentsWriteMotionVector"
        };

        static readonly string[] BalancedDisableFields =
        {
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
        internal bool PreserveMotionVectors => preserveMotionVectors;
        internal int DisabledFieldCount => disableFieldEnums == null ? 0 : disableFieldEnums.Length;
        internal bool DisablesShadows => mode != HdrpVrPerformanceMode.Off && mode != HdrpVrPerformanceMode.Balanced;
        internal bool DisablesProbes => mode == HdrpVrPerformanceMode.PerformanceLite ||
            mode == HdrpVrPerformanceMode.UltraFast || mode == HdrpVrPerformanceMode.ForwardFast;

        internal HdrpVrFrameProfile(object pipeline, HdrpVrPerformanceMode mode, float lodBiasOverride, Action<string> log,
            bool preserveMotionVectors = false)
        {
            this.mode = mode;
            this.lodBiasOverride = lodBiasOverride;
            this.preserveMotionVectors = preserveMotionVectors;
            this.log = log;
            if (mode == HdrpVrPerformanceMode.Off) return;
            const BindingFlags pubStat = BindingFlags.Public | BindingFlags.Static;
            lodCrossFadeProp = typeof(QualitySettings).GetProperty("enableLODCrossFade", pubStat);
            try
            {
                if (pipeline == null || pipeline.GetType().FullName != "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                    return;
                skinWeightsProp = typeof(QualitySettings).GetProperty("skinWeights", pubStat);
                if (skinWeightsProp != null && skinWeightsProp.CanRead && skinWeightsProp.CanWrite &&
                    skinWeightsProp.PropertyType.IsEnum && Enum.IsDefined(skinWeightsProp.PropertyType, "TwoBones"))
                    twoBones = Enum.Parse(skinWeightsProp.PropertyType, "TwoBones");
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
                antialiasingField = additionalType.GetField("antialiasing", inst);
                if (antialiasingField != null && !antialiasingField.IsStatic && !antialiasingField.IsInitOnly &&
                    antialiasingField.FieldType.IsEnum && Enum.IsDefined(antialiasingField.FieldType, "None"))
                    noneAntialiasing = Enum.Parse(antialiasingField.FieldType, "None");
                else
                    antialiasingField = null;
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

                var names = new List<string>(BalancedDisableFields.Length + MotionVectorDisableFields.Length);
                if (!preserveMotionVectors)
                    names.AddRange(MotionVectorDisableFields);
                names.AddRange(BalancedDisableFields);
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
                    if (names[i] == "Antialiasing") disablesAntialiasing = true;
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
                if (twoBones != null) savedSkinWeights = skinWeightsProp.GetValue(null, null);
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
                if (twoBones != null) skinWeightsProp.SetValue(null, twoBones, null);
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
                    log?.Invoke("HDRP_VR_SESSION_QUALITY active skin=" + (twoBones ?? "unchanged") +
                        " origSkin=" + savedSkinWeights + " lod=" + QualitySettings.lodBias.ToString("0.##") +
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
            try { if (savedSkinWeights != null) skinWeightsProp.SetValue(null, savedSkinWeights, null); } catch { }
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
            if (!ReferenceEquals(camera, cachedCamera) || cachedComponent == null)
            {
                // Unity may recycle instance IDs after scene or component replacement.
                cachedSettings = cachedMask = null;
                cachedCamera = camera;
                cachedComponent = camera.GetComponent(additionalType);
            }
            var data = cachedComponent;
            if (data == null) return default(Scope);
            try
            {
                savedCustom = (bool)customRenderingSettingsField.GetValue(data);
                savedSettings = customFrameSettingsField.GetValue(data);
                savedMask = overrideMaskField.GetValue(data);
                savedAntialiasingOverride = false;
                savedAntialiasing = null;
                if (disablesAntialiasing && antialiasingField != null && noneAntialiasing != null)
                {
                    savedAntialiasing = antialiasingField.GetValue(data);
                    savedAntialiasingOverride = true;
                }
                activeData = data;

                if (cachedSettings == null || cachedMask == null)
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
                    cachedForward = appliedForward;
                    cachedLod = effectiveLod;
                }

                customRenderingSettingsField.SetValue(data, true);
                customFrameSettingsField.SetValue(data, cachedSettings);
                overrideMaskField.SetValue(data, cachedMask);
                // Keep HDAdditionalCameraData.antialiasing consistent with disabled FrameSettings.Antialiasing
                // so HDRP eye passes do not validate TAA history that HDRP will not populate.
                if (savedAntialiasingOverride)
                    antialiasingField.SetValue(data, noneAntialiasing);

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
                        " preserveMotionVectors=" + preserveMotionVectors +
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
            bool restoreAa = savedAntialiasingOverride;
            var aaValue = savedAntialiasing;
            savedAntialiasingOverride = false;
            savedAntialiasing = null;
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
            if (restoreAa && aaValue != null && antialiasingField != null)
            {
                try { antialiasingField.SetValue(data, aaValue); } catch { }
            }
        }
    }
}
