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

        // Session-level QualitySettings per-property ownership and restoration state
        bool sessionApplied;
        bool ownsCascades, ownsAntiAliasing;
        bool ownsRealtimeProbes, ownsAniso, ownsParticleBudget, ownsSkinWeights;
#if !UGEVR_LIMITED_QUALITY_SETTINGS
        bool ownsSoftParticles, ownsShadows, ownsShadowRes;
        ShadowQuality savedShadows;
        ShadowResolution savedShadowRes;
        bool savedSoftParticles;
#endif
        int savedCascades;
        int savedAntiAliasing;
        bool savedRealtimeProbes;
        AnisotropicFiltering savedAniso;
        int savedParticleBudget;
        object savedSkinWeights;

        // Applied session-level values for foreign-edit detection on transitions and restore
#if !UGEVR_LIMITED_QUALITY_SETTINGS
        ShadowQuality appliedShadows;
        ShadowResolution appliedShadowRes;
        bool appliedSoftParticles;
#endif
        int appliedCascades;
        int appliedAntiAliasing;
        bool appliedRealtimeProbes;
        AnisotropicFiltering appliedAniso;
        int appliedParticleBudget;
        object appliedSkinWeights;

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
                sessionApplied = true;

                // Reconcile any foreign game edits before applying caps so we never
                // clobber game graphics settings or restore stale values.
#if !UGEVR_LIMITED_QUALITY_SETTINGS
                ShadowQuality curShadows = QualitySettings.shadows;
                if (ownsShadows && curShadows != appliedShadows) ownsShadows = false;
                ShadowQuality maxShadows = (ShadowQuality)limits.MaxShadowQuality;
                if ((int)curShadows > (int)maxShadows)
                {
                    if (!ownsShadows) { savedShadows = curShadows; ownsShadows = true; }
                    appliedShadows = maxShadows;
                    QualitySettings.shadows = maxShadows;
                    appliedShadows = QualitySettings.shadows;
                }

                ShadowResolution curRes = QualitySettings.shadowResolution;
                if (ownsShadowRes && curRes != appliedShadowRes) ownsShadowRes = false;
                ShadowResolution maxRes = (ShadowResolution)limits.MaxShadowResolution;
                if ((int)curRes > (int)maxRes)
                {
                    if (!ownsShadowRes) { savedShadowRes = curRes; ownsShadowRes = true; }
                    appliedShadowRes = maxRes;
                    QualitySettings.shadowResolution = maxRes;
                    appliedShadowRes = QualitySettings.shadowResolution;
                }
#endif

                int curCascades = QualitySettings.shadowCascades;
                if (ownsCascades && curCascades != appliedCascades) ownsCascades = false;
                if (curCascades > limits.MaxShadowCascades)
                {
                    if (!ownsCascades) { savedCascades = curCascades; ownsCascades = true; }
                    appliedCascades = limits.MaxShadowCascades;
                    QualitySettings.shadowCascades = limits.MaxShadowCascades;
                    appliedCascades = QualitySettings.shadowCascades;
                }

                int curAa = QualitySettings.antiAliasing;
                if (ownsAntiAliasing && curAa != appliedAntiAliasing) ownsAntiAliasing = false;
                if (curAa > limits.MaxAntiAliasing)
                {
                    if (!ownsAntiAliasing) { savedAntiAliasing = curAa; ownsAntiAliasing = true; }
                    appliedAntiAliasing = limits.MaxAntiAliasing;
                    QualitySettings.antiAliasing = limits.MaxAntiAliasing;
                    appliedAntiAliasing = QualitySettings.antiAliasing;
                }

#if !UGEVR_LIMITED_QUALITY_SETTINGS
                bool curSoft = QualitySettings.softParticles;
                if (ownsSoftParticles && curSoft != appliedSoftParticles) ownsSoftParticles = false;
                if (limits.DisableSoftParticles && curSoft)
                {
                    if (!ownsSoftParticles) { savedSoftParticles = curSoft; ownsSoftParticles = true; }
                    appliedSoftParticles = false;
                    QualitySettings.softParticles = false;
                    appliedSoftParticles = QualitySettings.softParticles;
                }
#endif

                bool curProbes = QualitySettings.realtimeReflectionProbes;
                if (ownsRealtimeProbes && curProbes != appliedRealtimeProbes) ownsRealtimeProbes = false;
                if (limits.DisableRealtimeProbes && curProbes)
                {
                    if (!ownsRealtimeProbes) { savedRealtimeProbes = curProbes; ownsRealtimeProbes = true; }
                    appliedRealtimeProbes = false;
                    QualitySettings.realtimeReflectionProbes = false;
                    appliedRealtimeProbes = QualitySettings.realtimeReflectionProbes;
                }

                AnisotropicFiltering curAniso = QualitySettings.anisotropicFiltering;
                if (ownsAniso && curAniso != appliedAniso) ownsAniso = false;
                if (limits.DisableAnisotropic && curAniso != AnisotropicFiltering.Disable)
                {
                    if (!ownsAniso) { savedAniso = curAniso; ownsAniso = true; }
                    appliedAniso = AnisotropicFiltering.Disable;
                    QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                    appliedAniso = QualitySettings.anisotropicFiltering;
                }

                int curParticles = QualitySettings.particleRaycastBudget;
                if (ownsParticleBudget && curParticles != appliedParticleBudget) ownsParticleBudget = false;
                if (limits.ZeroParticleRaycastBudget && curParticles > 0)
                {
                    if (!ownsParticleBudget) { savedParticleBudget = curParticles; ownsParticleBudget = true; }
                    appliedParticleBudget = 0;
                    QualitySettings.particleRaycastBudget = 0;
                    appliedParticleBudget = QualitySettings.particleRaycastBudget;
                }

                if (limits.TwoBoneSkinWeights && skinWeightsProp != null &&
                    skinWeightsProp.CanRead && skinWeightsProp.CanWrite && twoBonesSkinWeight != null)
                {
                    object curSkin = skinWeightsProp.GetValue(null, null);
                    if (ownsSkinWeights && !Equals(curSkin, appliedSkinWeights)) ownsSkinWeights = false;
                    // Only cap higher skin weight counts (e.g., FourBones/Unlimited -> TwoBones);
                    // never upgrade OneBone to TwoBones.
                    if (curSkin != null && Convert.ToInt32(curSkin) > Convert.ToInt32(twoBonesSkinWeight))
                    {
                        if (!ownsSkinWeights) { savedSkinWeights = curSkin; ownsSkinWeights = true; }
                        appliedSkinWeights = twoBonesSkinWeight;
                        skinWeightsProp.SetValue(null, twoBonesSkinWeight, null);
                        appliedSkinWeights = skinWeightsProp.GetValue(null, null);
                    }
                }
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
#if !UGEVR_LIMITED_QUALITY_SETTINGS
            if (ownsShadows)
            {
                ownsShadows = false;
                try { if (QualitySettings.shadows == appliedShadows) QualitySettings.shadows = savedShadows; } catch { }
            }
            if (ownsShadowRes)
            {
                ownsShadowRes = false;
                try { if (QualitySettings.shadowResolution == appliedShadowRes) QualitySettings.shadowResolution = savedShadowRes; } catch { }
            }
#endif
            if (ownsCascades)
            {
                ownsCascades = false;
                try { if (QualitySettings.shadowCascades == appliedCascades) QualitySettings.shadowCascades = savedCascades; } catch { }
            }
            if (ownsAntiAliasing)
            {
                ownsAntiAliasing = false;
                try { if (QualitySettings.antiAliasing == appliedAntiAliasing) QualitySettings.antiAliasing = savedAntiAliasing; } catch { }
            }
#if !UGEVR_LIMITED_QUALITY_SETTINGS
            if (ownsSoftParticles)
            {
                ownsSoftParticles = false;
                try { if (QualitySettings.softParticles == appliedSoftParticles) QualitySettings.softParticles = savedSoftParticles; } catch { }
            }
#endif
            if (ownsRealtimeProbes)
            {
                ownsRealtimeProbes = false;
                try { if (QualitySettings.realtimeReflectionProbes == appliedRealtimeProbes) QualitySettings.realtimeReflectionProbes = savedRealtimeProbes; } catch { }
            }
            if (ownsAniso)
            {
                ownsAniso = false;
                try { if (QualitySettings.anisotropicFiltering == appliedAniso) QualitySettings.anisotropicFiltering = savedAniso; } catch { }
            }
            if (ownsParticleBudget)
            {
                ownsParticleBudget = false;
                try { if (QualitySettings.particleRaycastBudget == appliedParticleBudget) QualitySettings.particleRaycastBudget = savedParticleBudget; } catch { }
            }
            if (ownsSkinWeights && skinWeightsProp != null)
            {
                ownsSkinWeights = false;
                try
                {
                    if (Equals(skinWeightsProp.GetValue(null, null), appliedSkinWeights))
                        skinWeightsProp.SetValue(null, savedSkinWeights, null);
                }
                catch { }
            }
        }

        bool HasDestroyedCachedBehaviour()
        {
            if (!ReferenceEquals(cachedPpLayer, null) && cachedPpLayer == null) return true;
            if (!ReferenceEquals(cachedPpv1Behaviour, null) && cachedPpv1Behaviour == null) return true;
            for (int i = 0; i < cachedCameraEffects.Count; ++i)
                if (cachedCameraEffects[i] == null) return true;
            return false;
        }

        void RefreshCameraCache(Camera camera)
        {
            int id = camera.GetInstanceID();
            bool camChanged = id != cachedCameraId;
            bool destroyed = !camChanged && HasDestroyedCachedBehaviour();
            if (!camChanged && !destroyed && --ppScanCooldown > 0)
                return;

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
            if (camChanged)
                EnsureSessionQuality(cameraChanged: true);

            // Periodically refresh PPv2 volumes (and camera components) even after targets are
            // discovered so scene changes or replacement runtime profiles on persistent cameras
            // cannot bypass neutralization.
            neutralizer.Clear();
            lastPpv2Targets = 0;
            if (legacyScanner != null && legacyScanner.IsBindingValid)
            {
                var summary = legacyScanner.ScanAndRegister(camera, neutralizer);
                lastPpv2Targets = summary.TargetsRegistered;
            }
            ppScanCooldown = lastPpv2Targets > 0 ? 180 : 60;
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
#if !UGEVR_LIMITED_QUALITY_SETTINGS
                        " shadows=" + QualitySettings.shadows + " shadowRes=" + QualitySettings.shadowResolution +
#endif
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
