using System;
using System.Collections.Generic;
using System.Reflection;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    BuiltInVrFrameProfile builtInVrProfile;
    BuiltInVrPerformanceMode builtInVrPerformanceMode = BuiltInVrPerformanceMode.Off;

    // Reversible Built-in RP VR performance profile for Steam Frame standalone.
    // Caps expensive global QualitySettings once per session (re-syncing safely on
    // camera transitions if the game applied startup graphics settings) and reversibly
    // neutralizes VR-hazardous / GPU-heavy Post-Processing Stack v2 and camera image
    // effects strictly during stereo eye rendering.
    sealed class BuiltInVrFrameProfile : IDisposable
    {
        readonly BuiltInVrPerformanceMode mode;
        readonly BuiltInVrProfileLimits limits;
        readonly Action<string> log;
        readonly PostFxNeutralizer neutralizer;
        readonly SrpLegacyPostProcessScanner legacyScanner;

        // Reflective skinWeights (Unity 2019+; absent in Unity 2017/2018)
        readonly PropertyInfo skinWeightsProp;
        readonly object twoBonesSkinWeight;

        // Reflective PostProcessLayer (PPv2) antialiasingMode & enabled access
        readonly Type ppLayerType;
        readonly FieldInfo ppAaModeField;
        readonly PropertyInfo ppAaModeProp;
        readonly object ppAaNoneValue;

        // Reflective PostProcessingBehaviour (PPv1) profile & model enabled access
        readonly Type ppv1BehaviourType;
        readonly FieldInfo ppv1ProfileField;
        readonly PropertyInfo ppv1ProfileProp;
        readonly PropertyInfo ppv1ModelEnabledProp;
        readonly List<FieldInfo> ppv1HazardModelFields = new List<FieldInfo>(10);

        // Session-level QualitySettings restoration state
        bool sessionApplied;
        ShadowQuality savedShadows;
        ShadowResolution savedShadowRes;
        int savedCascades;
        int savedAntiAliasing;
        bool savedSoftParticles;
        bool savedRealtimeProbes;
        AnisotropicFiltering savedAniso;
        int savedParticleBudget;
        bool hasSavedSkinWeights;
        object savedSkinWeights;

        // Applied session-level values for foreign-edit detection on camera transitions
        ShadowQuality appliedShadows;
        ShadowResolution appliedShadowRes;
        int appliedCascades;
        int appliedAntiAliasing;
        bool appliedSoftParticles;
        bool appliedRealtimeProbes;
        AnisotropicFiltering appliedAniso;
        int appliedParticleBudget;

        // Per-camera cached scan state
        int cachedCameraId;
        int ppScanCooldown;
        int lastPpv2Targets;
        Behaviour cachedPpLayer;
        Behaviour cachedPpv1Behaviour;
        readonly List<object> disabledPpv1Models = new List<object>(10);
        readonly List<string> disabledPpv1Names = new List<string>(10);
        readonly List<Behaviour> cachedCameraEffects = new List<Behaviour>(8);
        readonly List<Behaviour> disabledCameraEffects = new List<Behaviour>(8);
        readonly List<string> cachedCameraEffectNames = new List<string>(8);
        readonly List<string> allCameraBehaviourNames = new List<string>(12);
        int loggedCameraId;

        // Per-pair active scope state
        bool scopeActive;
        float savedShadowDist;
        bool changedShadowDist;
        float savedLodBias;
        bool changedLodBias;
        int savedPixelLights;
        bool changedPixelLights;
        bool changedPpLayerEnabled;
        bool changedPpv1Enabled;
        bool changedPpAaMode;
        object savedPpAaMode;
        PostFxNeutralizer.Scope postFxScope;

        public bool Valid { get { return limits.Enabled; } }

        public BuiltInVrFrameProfile(BuiltInVrPerformanceMode mode, Action<string> log = null)
        {
            this.mode = mode;
            this.limits = BuiltInVrFrameProfilePolicy.Resolve(mode);
            this.log = log;
            if (!limits.Enabled) return;

            neutralizer = new PostFxNeutralizer(enabledHazards: limits.PostFxHazards);
            legacyScanner = SrpLegacyPostProcessScanner.CreateForUnity();

            skinWeightsProp = typeof(QualitySettings).GetProperty("skinWeights", BindingFlags.Static | BindingFlags.Public);
            if (skinWeightsProp != null && skinWeightsProp.PropertyType.IsEnum &&
                Enum.IsDefined(skinWeightsProp.PropertyType, "TwoBones"))
                twoBonesSkinWeight = Enum.Parse(skinWeightsProp.PropertyType, "TwoBones");

            ppLayerType = ResolveTypeByFullName("UnityEngine.Rendering.PostProcessing.PostProcessLayer",
                "Unity.Postprocessing.Runtime", "Assembly-CSharp-firstpass");
            if (ppLayerType != null)
            {
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                ppAaModeField = ppLayerType.GetField("antialiasingMode", inst);
                ppAaModeProp = ppAaModeField == null ? ppLayerType.GetProperty("antialiasingMode", inst) : null;
                Type aaType = ppAaModeField != null ? ppAaModeField.FieldType :
                              ppAaModeProp != null ? ppAaModeProp.PropertyType : null;
                if (aaType != null && aaType.IsEnum)
                {
                    if (Enum.IsDefined(aaType, "None")) ppAaNoneValue = Enum.Parse(aaType, "None");
                    else ppAaNoneValue = Enum.ToObject(aaType, 0);
                }
            }

            ppv1BehaviourType = ResolveTypeByFullName("UnityEngine.PostProcessing.PostProcessingBehaviour",
                "Assembly-CSharp", "Assembly-CSharp-firstpass");
            if (ppv1BehaviourType != null)
            {
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                ppv1ProfileField = ppv1BehaviourType.GetField("profile", inst);
                ppv1ProfileProp = ppv1ProfileField == null ? ppv1BehaviourType.GetProperty("profile", inst) : null;
                Type profileType = ppv1ProfileField != null ? ppv1ProfileField.FieldType :
                                   ppv1ProfileProp != null ? ppv1ProfileProp.PropertyType : null;
                Type modelBaseType = ResolveTypeByFullName("UnityEngine.PostProcessing.PostProcessingModel",
                    ppv1BehaviourType.Assembly.GetName().Name, null);
                if (modelBaseType != null)
                    ppv1ModelEnabledProp = modelBaseType.GetProperty("enabled", BindingFlags.Instance | BindingFlags.Public);
                if (profileType != null && ppv1ModelEnabledProp != null && ppv1ModelEnabledProp.CanRead && ppv1ModelEnabledProp.CanWrite)
                {
                    AddPpv1ModelIfHazardous(profileType, "ambientOcclusion", PostFxHazardKind.AmbientOcclusion);
                    AddPpv1ModelIfHazardous(profileType, "motionBlur", PostFxHazardKind.MotionBlur);
                    AddPpv1ModelIfHazardous(profileType, "depthOfField", PostFxHazardKind.DepthOfField);
                    AddPpv1ModelIfHazardous(profileType, "vignette", PostFxHazardKind.Vignette);
                    AddPpv1ModelIfHazardous(profileType, "chromaticAberration", PostFxHazardKind.ChromaticAberration);
                    AddPpv1ModelIfHazardous(profileType, "grain", PostFxHazardKind.FilmGrain);
                    AddPpv1ModelIfHazardous(profileType, "screenSpaceReflection", PostFxHazardKind.ScreenSpaceReflections);
                    AddPpv1ModelIfHazardous(profileType, "bloom", PostFxHazardKind.Bloom);
                    if (limits.DisablePostProcessAntialiasing)
                    {
                        var aaField = profileType.GetField("antialiasing", BindingFlags.Instance | BindingFlags.Public);
                        if (aaField != null) ppv1HazardModelFields.Add(aaField);
                    }
                }
            }
        }

        void AddPpv1ModelIfHazardous(Type profileType, string fieldName, PostFxHazardKind hazard)
        {
            if ((limits.PostFxHazards & hazard) == PostFxHazardKind.None) return;
            var f = profileType.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public);
            if (f != null) ppv1HazardModelFields.Add(f);
        }

        static Type ResolveTypeByFullName(string fullName, string primaryAssembly, string secondaryAssembly)
        {
            if (!string.IsNullOrEmpty(primaryAssembly))
            {
                var t = Type.GetType(fullName + ", " + primaryAssembly, false);
                if (t != null) return t;
            }
            if (!string.IsNullOrEmpty(secondaryAssembly))
            {
                var t = Type.GetType(fullName + ", " + secondaryAssembly, false);
                if (t != null) return t;
            }
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; ++i)
            {
                try
                {
                    var t = assemblies[i].GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        public struct Scope : IDisposable
        {
            readonly BuiltInVrFrameProfile owner;
            internal Scope(BuiltInVrFrameProfile owner) { this.owner = owner; }
            public void Dispose() { if (owner != null) owner.End(); }
        }

        public void EnsureSessionQuality(bool cameraChanged = false)
        {
            if (!limits.Enabled) return;
            if (sessionApplied && !cameraChanged) return;
            try
            {
                if (!sessionApplied)
                {
                    savedShadows = QualitySettings.shadows;
                    savedShadowRes = QualitySettings.shadowResolution;
                    savedCascades = QualitySettings.shadowCascades;
                    savedAntiAliasing = QualitySettings.antiAliasing;
                    savedSoftParticles = QualitySettings.softParticles;
                    savedRealtimeProbes = QualitySettings.realtimeReflectionProbes;
                    savedAniso = QualitySettings.anisotropicFiltering;
                    savedParticleBudget = QualitySettings.particleRaycastBudget;
                    hasSavedSkinWeights = false;
                    if (skinWeightsProp != null && skinWeightsProp.CanRead && skinWeightsProp.CanWrite && twoBonesSkinWeight != null)
                    {
                        savedSkinWeights = skinWeightsProp.GetValue(null, null);
                        hasSavedSkinWeights = true;
                    }
                    // Arm rollback before first write so partial failures restore every field.
                    sessionApplied = true;
                }
                else
                {
                    // Game may have loaded its graphics preset during scene transition.
                    // Update our saved desktop baseline for any field the game changed,
                    // then re-apply VR caps so VR stays smooth and restoration stays accurate.
                    if (QualitySettings.shadows != appliedShadows) savedShadows = QualitySettings.shadows;
                    if (QualitySettings.shadowResolution != appliedShadowRes) savedShadowRes = QualitySettings.shadowResolution;
                    if (QualitySettings.shadowCascades != appliedCascades) savedCascades = QualitySettings.shadowCascades;
                    if (QualitySettings.antiAliasing != appliedAntiAliasing) savedAntiAliasing = QualitySettings.antiAliasing;
                    if (QualitySettings.softParticles != appliedSoftParticles) savedSoftParticles = QualitySettings.softParticles;
                    if (QualitySettings.realtimeReflectionProbes != appliedRealtimeProbes) savedRealtimeProbes = QualitySettings.realtimeReflectionProbes;
                    if (QualitySettings.anisotropicFiltering != appliedAniso) savedAniso = QualitySettings.anisotropicFiltering;
                    if (QualitySettings.particleRaycastBudget != appliedParticleBudget) savedParticleBudget = QualitySettings.particleRaycastBudget;
                }

                ShadowQuality maxShadows = (ShadowQuality)limits.MaxShadowQuality;
                if ((int)QualitySettings.shadows > (int)maxShadows) QualitySettings.shadows = maxShadows;
                ShadowResolution maxRes = (ShadowResolution)limits.MaxShadowResolution;
                if ((int)QualitySettings.shadowResolution > (int)maxRes) QualitySettings.shadowResolution = maxRes;
                if (QualitySettings.shadowCascades > limits.MaxShadowCascades) QualitySettings.shadowCascades = limits.MaxShadowCascades;
                if (QualitySettings.antiAliasing > limits.MaxAntiAliasing) QualitySettings.antiAliasing = limits.MaxAntiAliasing;
                if (limits.DisableSoftParticles && QualitySettings.softParticles) QualitySettings.softParticles = false;
                if (limits.DisableRealtimeProbes && QualitySettings.realtimeReflectionProbes) QualitySettings.realtimeReflectionProbes = false;
                if (limits.DisableAnisotropic && QualitySettings.anisotropicFiltering != AnisotropicFiltering.Disable)
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                if (limits.ZeroParticleRaycastBudget && QualitySettings.particleRaycastBudget > 0)
                    QualitySettings.particleRaycastBudget = 0;
                if (limits.TwoBoneSkinWeights && hasSavedSkinWeights)
                    skinWeightsProp.SetValue(null, twoBonesSkinWeight, null);

                appliedShadows = QualitySettings.shadows;
                appliedShadowRes = QualitySettings.shadowResolution;
                appliedCascades = QualitySettings.shadowCascades;
                appliedAntiAliasing = QualitySettings.antiAliasing;
                appliedSoftParticles = QualitySettings.softParticles;
                appliedRealtimeProbes = QualitySettings.realtimeReflectionProbes;
                appliedAniso = QualitySettings.anisotropicFiltering;
                appliedParticleBudget = QualitySettings.particleRaycastBudget;
            }
            catch (Exception ex)
            {
                if (log != null) log("BUILTIN_VR_SESSION_QUALITY_ERROR " + ex.Message);
                RestoreSessionQuality();
            }
        }

        public void RestoreSessionQuality()
        {
            if (!sessionApplied) return;
            sessionApplied = false;
            try { QualitySettings.shadows = savedShadows; } catch { }
            try { QualitySettings.shadowResolution = savedShadowRes; } catch { }
            try { QualitySettings.shadowCascades = savedCascades; } catch { }
            try { QualitySettings.antiAliasing = savedAntiAliasing; } catch { }
            try { QualitySettings.softParticles = savedSoftParticles; } catch { }
            try { QualitySettings.realtimeReflectionProbes = savedRealtimeProbes; } catch { }
            try { QualitySettings.anisotropicFiltering = savedAniso; } catch { }
            try { QualitySettings.particleRaycastBudget = savedParticleBudget; } catch { }
            if (hasSavedSkinWeights && skinWeightsProp != null)
            {
                try { skinWeightsProp.SetValue(null, savedSkinWeights, null); } catch { }
                hasSavedSkinWeights = false;
            }
        }

        void RefreshCameraCache(Camera camera)
        {
            int id = camera.GetInstanceID();
            bool camChanged = id != cachedCameraId;
            if (!camChanged && (lastPpv2Targets > 0 || --ppScanCooldown > 0))
                return;

            if (camChanged)
            {
                cachedCameraId = id;
                cachedCameraEffects.Clear();
                cachedCameraEffectNames.Clear();
                allCameraBehaviourNames.Clear();
                cachedPpLayer = null;
                cachedPpv1Behaviour = null;
                var behaviours = camera.GetComponents<MonoBehaviour>();
                if (behaviours != null)
                {
                    for (int i = 0; i < behaviours.Length; ++i)
                    {
                        var b = behaviours[i];
                        if (b == null) continue;
                        var t = b.GetType();
                        if (b.enabled && allCameraBehaviourNames.Count < 16)
                            allCameraBehaviourNames.Add(t.Name);
                        if (ppLayerType != null && ppLayerType.IsAssignableFrom(t))
                        {
                            cachedPpLayer = b;
                            continue;
                        }
                        if (ppv1BehaviourType != null && ppv1BehaviourType.IsAssignableFrom(t))
                        {
                            cachedPpv1Behaviour = b;
                            continue;
                        }
                        if (BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect(t.Name, mode, neutralizer.Catalog))
                        {
                            cachedCameraEffects.Add(b);
                            cachedCameraEffectNames.Add(t.Name);
                        }
                    }
                }
                EnsureSessionQuality(cameraChanged: true);
            }

            // Re-scan PPv2 volumes on camera change or while no volumes have been discovered yet.
            neutralizer.Clear();
            lastPpv2Targets = 0;
            if (legacyScanner != null && legacyScanner.IsBindingValid)
            {
                var summary = legacyScanner.ScanAndRegister(camera, neutralizer);
                lastPpv2Targets = summary.TargetsRegistered;
            }
            ppScanCooldown = 60;
        }

        public Scope Begin(Camera camera)
        {
            if (!limits.Enabled || camera == null || scopeActive)
                return default(Scope);

            EnsureSessionQuality(cameraChanged: false);
            RefreshCameraCache(camera);

            scopeActive = true;
            changedShadowDist = changedLodBias = changedPixelLights = false;
            changedPpLayerEnabled = changedPpv1Enabled = changedPpAaMode = false;
            disabledCameraEffects.Clear();
            disabledPpv1Models.Clear();
            disabledPpv1Names.Clear();

            try
            {
                savedShadowDist = QualitySettings.shadowDistance;
                if (savedShadowDist > limits.MaxShadowDistance)
                {
                    QualitySettings.shadowDistance = limits.MaxShadowDistance;
                    changedShadowDist = true;
                }

                savedLodBias = QualitySettings.lodBias;
                if (savedLodBias > limits.MaxLodBias)
                {
                    QualitySettings.lodBias = limits.MaxLodBias;
                    changedLodBias = true;
                }

                savedPixelLights = QualitySettings.pixelLightCount;
                if (savedPixelLights > limits.MaxPixelLightCount)
                {
                    QualitySettings.pixelLightCount = limits.MaxPixelLightCount;
                    changedPixelLights = true;
                }

                if (cachedPpLayer != null && cachedPpLayer.enabled)
                {
                    if (limits.DisableEntirePostProcessLayer)
                    {
                        cachedPpLayer.enabled = false;
                        changedPpLayerEnabled = true;
                    }
                    else
                    {
                        if (limits.DisablePostProcessAntialiasing && ppAaNoneValue != null)
                        {
                            if (ppAaModeField != null)
                            {
                                savedPpAaMode = ppAaModeField.GetValue(cachedPpLayer);
                                if (!Equals(savedPpAaMode, ppAaNoneValue))
                                {
                                    ppAaModeField.SetValue(cachedPpLayer, ppAaNoneValue);
                                    changedPpAaMode = true;
                                }
                            }
                            else if (ppAaModeProp != null && ppAaModeProp.CanRead && ppAaModeProp.CanWrite)
                            {
                                savedPpAaMode = ppAaModeProp.GetValue(cachedPpLayer, null);
                                if (!Equals(savedPpAaMode, ppAaNoneValue))
                                {
                                    ppAaModeProp.SetValue(cachedPpLayer, ppAaNoneValue, null);
                                    changedPpAaMode = true;
                                }
                            }
                        }
                        if (lastPpv2Targets > 0)
                            postFxScope = neutralizer.BeginScope();
                    }
                }

                if (cachedPpv1Behaviour != null && cachedPpv1Behaviour.enabled)
                {
                    if (limits.DisableEntirePostProcessLayer)
                    {
                        cachedPpv1Behaviour.enabled = false;
                        changedPpv1Enabled = true;
                    }
                    else if (ppv1HazardModelFields.Count > 0 && ppv1ModelEnabledProp != null)
                    {
                        object profile = ppv1ProfileField != null ? ppv1ProfileField.GetValue(cachedPpv1Behaviour) :
                                         ppv1ProfileProp != null ? ppv1ProfileProp.GetValue(cachedPpv1Behaviour, null) : null;
                        if (profile != null)
                        {
                            for (int i = 0; i < ppv1HazardModelFields.Count; ++i)
                            {
                                var f = ppv1HazardModelFields[i];
                                object model = f.GetValue(profile);
                                if (model == null) continue;
                                if ((bool)ppv1ModelEnabledProp.GetValue(model, null))
                                {
                                    disabledPpv1Models.Add(model);
                                    disabledPpv1Names.Add(f.Name);
                                    ppv1ModelEnabledProp.SetValue(model, false, null);
                                }
                            }
                        }
                    }
                }

                for (int i = 0; i < cachedCameraEffects.Count; ++i)
                {
                    var eff = cachedCameraEffects[i];
                    if (eff != null && eff.enabled)
                    {
                        eff.enabled = false;
                        disabledCameraEffects.Add(eff);
                    }
                }

                int camId = camera.GetInstanceID();
                if (camId != loggedCameraId && log != null)
                {
                    loggedCameraId = camId;
                    log("BUILTIN_VR_PROFILE mode=" + mode + " camera=" + camera.name +
                        " path=" + camera.actualRenderingPath + " hdr=" + camera.allowHDR + " msaa=" + camera.allowMSAA +
                        " shadows=" + QualitySettings.shadows + " shadowRes=" + QualitySettings.shadowResolution +
                        " cascades=" + QualitySettings.shadowCascades + " shadowDist=" + QualitySettings.shadowDistance.ToString("0.#") +
                        " lod=" + QualitySettings.lodBias.ToString("0.##") + " pixelLights=" + QualitySettings.pixelLightCount +
                        " ppLayer=" + (cachedPpLayer != null) + " ppAaDisabled=" + changedPpAaMode +
                        " ppv2Targets=" + lastPpv2Targets +
                        " ppv1=" + (cachedPpv1Behaviour != null) + " ppv1Disabled=" + (disabledPpv1Names.Count == 0 ? "none" : string.Join(",", disabledPpv1Names.ToArray())) +
                        " camEffects=" + (cachedCameraEffectNames.Count == 0 ? "none" : string.Join(",", cachedCameraEffectNames.ToArray())) +
                        " activeBehaviours=" + (allCameraBehaviourNames.Count == 0 ? "none" : string.Join(",", allCameraBehaviourNames.ToArray())));
                }
                return new Scope(this);
            }
            catch (Exception ex)
            {
                if (log != null) log("BUILTIN_VR_PROFILE_ERROR " + ex.Message);
                End();
                return default(Scope);
            }
        }

        void End()
        {
            if (!scopeActive) return;
            scopeActive = false;

            for (int i = disabledCameraEffects.Count - 1; i >= 0; --i)
            {
                var eff = disabledCameraEffects[i];
                if (eff != null)
                {
                    try { eff.enabled = true; } catch { }
                }
            }
            disabledCameraEffects.Clear();

            for (int i = disabledPpv1Models.Count - 1; i >= 0; --i)
            {
                try { ppv1ModelEnabledProp.SetValue(disabledPpv1Models[i], true, null); } catch { }
            }
            disabledPpv1Models.Clear();
            disabledPpv1Names.Clear();

            if (changedPpv1Enabled && cachedPpv1Behaviour != null)
            {
                try { cachedPpv1Behaviour.enabled = true; } catch { }
                changedPpv1Enabled = false;
            }

            try { postFxScope.Dispose(); } catch { }
            postFxScope = default(PostFxNeutralizer.Scope);

            if (changedPpAaMode && cachedPpLayer != null)
            {
                try
                {
                    if (ppAaModeField != null) ppAaModeField.SetValue(cachedPpLayer, savedPpAaMode);
                    else if (ppAaModeProp != null && ppAaModeProp.CanWrite) ppAaModeProp.SetValue(cachedPpLayer, savedPpAaMode, null);
                }
                catch { }
                changedPpAaMode = false;
            }
            if (changedPpLayerEnabled && cachedPpLayer != null)
            {
                try { cachedPpLayer.enabled = true; } catch { }
                changedPpLayerEnabled = false;
            }

            if (changedPixelLights)
            {
                try { QualitySettings.pixelLightCount = savedPixelLights; } catch { }
                changedPixelLights = false;
            }
            if (changedLodBias)
            {
                try { QualitySettings.lodBias = savedLodBias; } catch { }
                changedLodBias = false;
            }
            if (changedShadowDist)
            {
                try { QualitySettings.shadowDistance = savedShadowDist; } catch { }
                changedShadowDist = false;
            }
        }

        public void Dispose()
        {
            End();
            RestoreSessionQuality();
            neutralizer?.Clear();
            cachedCameraEffects.Clear();
            cachedCameraEffectNames.Clear();
            allCameraBehaviourNames.Clear();
            cachedPpLayer = null;
            cachedPpv1Behaviour = null;
            cachedCameraId = 0;
            loggedCameraId = 0;
        }
    }
}
