using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    // Registrations belong to one source camera and pipeline. HDRP and
    // Built-in also register resources on the prepared eye cameras.
    internal sealed class SrpPostFxTargets
    {
        internal readonly PostFxNeutralizer Effects;
        internal readonly List<object> SafetyComponents;
        readonly System.Action<object> collectSafety;
        readonly SrpDispatchChokepoint pipeline;
        readonly SrpVolumePostFxScanner volumeScanner;
        readonly SrpRendererFeatureScanner rendererFeatureScanner;
        readonly SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner;
        readonly SrpLegacyPostProcessScanner legacyPostProcessScanner;
        readonly List<MonoBehaviour> scratchBehaviours;
        int scannedPipelineChangeCount;
        bool scannedSourceHdrpCustomEnabled;
        bool scannedSourceLegacyLayerEnabled;
        Camera scannedSourceCamera;
        EyeScanCache hdrpEyes, legacyEyes;
        internal SrpVolumeScanSummary Volume { get; private set; }
        internal SrpRendererFeatureScanSummary RendererFeature { get; private set; }
        internal SrpHdrpFrameSettingsScanSummary HdrpFrameSettings { get; private set; }
        internal SrpLegacyPostProcessScanSummary LegacyPostProcess { get; private set; }

        internal SrpPostFxTargets(SrpDispatchChokepoint pipeline, bool neutralize,
            SrpPostFxStereoSafetyGuard safety, SrpVolumePostFxScanner volumeScanner,
            SrpRendererFeatureScanner rendererFeatureScanner, SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner,
            SrpLegacyPostProcessScanner legacyPostProcessScanner)
        {
            this.pipeline = pipeline;
            this.volumeScanner = volumeScanner;
            if (safety != null)
            {
                SafetyComponents = new List<object>(safety.Config.MaxComponents);
                collectSafety = component => { if (safety.Matches(component)) SafetyComponents.Add(component); };
            }
            if (!neutralize) return;
            Effects = new PostFxNeutralizer(SrpRendererFeatureScanner.DefaultRendererFeatureHazards);
            scratchBehaviours = new List<MonoBehaviour>(16);
            this.rendererFeatureScanner = rendererFeatureScanner;
            this.hdrpFrameSettingsScanner = hdrpFrameSettingsScanner;
            this.legacyPostProcessScanner = legacyPostProcessScanner;
        }

        internal void ScanSource(Camera camera)
        {
            pipeline.PollPipelineChange();
            int pipelineChanges = pipeline.PipelineChangeCount;
            bool isBuiltIn = pipeline.CachedDescriptor.Kind == RenderPipelineKind.BuiltIn;
            bool sourceHdrpCustomNow = hdrpFrameSettingsScanner != null &&
                                       hdrpFrameSettingsScanner.IsCustomRenderingSettingsEnabled(camera);
            bool sourceLegacyLayerNow = isBuiltIn && legacyPostProcessScanner != null &&
                                        legacyPostProcessScanner.IsLayerEnabled(camera);
            if (scannedSourceCamera == camera && scannedPipelineChangeCount == pipelineChanges &&
                scannedSourceHdrpCustomEnabled == sourceHdrpCustomNow && scannedSourceLegacyLayerEnabled == sourceLegacyLayerNow)
                return;
            scannedSourceCamera = camera;
            scannedPipelineChangeCount = pipelineChanges;
            scannedSourceHdrpCustomEnabled = sourceHdrpCustomNow;
            scannedSourceLegacyLayerEnabled = sourceLegacyLayerNow;
            hdrpEyes = legacyEyes = default;
            if (Effects != null)
            {
                Effects.Clear();
                camera.GetComponents(scratchBehaviours);
                foreach (var component in scratchBehaviours)
                    if (component != null) Effects.RegisterTarget(component);
                scratchBehaviours.Clear();
            }
            SafetyComponents?.Clear();
            bool legacy = isBuiltIn && legacyPostProcessScanner != null && legacyPostProcessScanner.IsBindingValid;
            Volume = legacy ? default : volumeScanner?.ScanAndRegister(Effects, collectSafety) ?? default;
            if (!Volume.Succeeded) SafetyComponents?.Clear();
            if (Effects == null) return;

            LegacyPostProcess = legacy ? legacyPostProcessScanner.ScanAndRegister(camera, Effects) : default;
            RendererFeature = rendererFeatureScanner?.ScanAndRegister(camera, Effects) ?? default;
            HdrpFrameSettings = hdrpFrameSettingsScanner?.ScanAndRegister(camera, Effects) ?? default;
        }

        // A camera replacement or disabling a previously active layer invalidates
        // registrations for both eyes of that kind. The other eye registers again on use.
        struct EyeScanCache
        {
            struct Entry
            {
                public int CameraId, Pipeline;
                public bool Enabled, Valid;
            }
            Entry left, right;

            public bool NeedsScan(int eye, int id, int pipeline, bool enabled, out bool evict)
            {
                var cached = eye == 0 ? left : right;
                evict = cached.Valid && (cached.CameraId != id || (cached.Enabled && !enabled));
                if (!evict && cached.Valid && cached.Pipeline == pipeline && cached.Enabled == enabled)
                    return false;
                if (evict) left = right = default;
                var current = new Entry { CameraId = id, Pipeline = pipeline, Enabled = enabled, Valid = true };
                if (eye == 0) left = current;
                else right = current;
                return true;
            }
        }

        internal void ScanEye(int eye, Camera camera)
        {
            if ((hdrpFrameSettingsScanner == null && legacyPostProcessScanner == null) ||
                (eye != 0 && eye != 1)) return;
            int id = camera.GetInstanceID();
            if (scannedSourceCamera == camera) return;
            if (hdrpFrameSettingsScanner != null && hdrpEyes.NeedsScan(eye, id, pipeline.PipelineChangeCount,
                hdrpFrameSettingsScanner.IsCustomRenderingSettingsEnabled(camera), out bool evictHdrp))
            {
                if (evictHdrp)
                {
                    Effects.RemoveTargetsByKind(PostFxTargetKind.HdrpFrameSettings);
                    hdrpFrameSettingsScanner.ClearCameraDataCache();
                    HdrpFrameSettings = scannedSourceCamera != null
                        ? hdrpFrameSettingsScanner.ScanAndRegister(scannedSourceCamera, Effects) : default;
                }
                var scan = hdrpFrameSettingsScanner.ScanAndRegister(camera, Effects);
                if (scan.Succeeded && scan.TargetsRegistered > 0)
                    HdrpFrameSettings = new SrpHdrpFrameSettingsScanSummary(
                        HdrpFrameSettings.CamerasInspected + scan.CamerasInspected,
                        HdrpFrameSettings.FieldsInspected + scan.FieldsInspected,
                        HdrpFrameSettings.TargetsRegistered + scan.TargetsRegistered, true);
            }

            if (legacyPostProcessScanner != null && pipeline.Descriptor.Kind == RenderPipelineKind.BuiltIn &&
                legacyEyes.NeedsScan(eye, id, pipeline.PipelineChangeCount,
                    legacyPostProcessScanner.IsLayerEnabled(camera), out bool evictLegacy))
            {
                if (evictLegacy)
                {
                    Effects.RemoveTargetsByKind(PostFxTargetKind.LegacyPostProcess);
                    legacyPostProcessScanner.ClearCameraLayerCache();
                    LegacyPostProcess = scannedSourceCamera != null
                        ? legacyPostProcessScanner.ScanAndRegister(scannedSourceCamera, Effects) : default;
                }
                var scan = legacyPostProcessScanner.ScanAndRegister(camera, Effects);
                if (scan.Succeeded && scan.TargetsRegistered > 0)
                    LegacyPostProcess = new SrpLegacyPostProcessScanSummary(
                        LegacyPostProcess.CamerasInspected + scan.CamerasInspected,
                        LegacyPostProcess.LayersActive + scan.LayersActive,
                        LegacyPostProcess.VolumesInspected + scan.VolumesInspected,
                        LegacyPostProcess.ProfilesScanned + scan.ProfilesScanned,
                        LegacyPostProcess.TargetsRegistered + scan.TargetsRegistered, true);
            }
        }

        internal void Invalidate()
        {
            scannedSourceCamera = null;
            hdrpEyes = legacyEyes = default;
            Volume = default;
            RendererFeature = default;
            HdrpFrameSettings = default;
            LegacyPostProcess = default;
            ClearCameraCaches();
        }

        internal void ClearCameraCaches()
        {
            SafetyComponents?.Clear();
            hdrpFrameSettingsScanner?.ClearCameraDataCache();
            legacyPostProcessScanner?.ClearCameraLayerCache();
        }
    }
}
