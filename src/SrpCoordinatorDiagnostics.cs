using System.Globalization;
using System.Text;

namespace Ugevr
{
    // Zero-allocation diagnostic snapshot of SrpCoordinatorRuntimeHost telemetry
    // across Built-in, URP, HDRP, and Custom SRP paths.
    public readonly struct SrpCoordinatorDiagnostics
    {
        public readonly RenderPipelineKind PipelineKind;
        public readonly bool Active;
        public readonly bool Faulted;
        public readonly int VolumesInspected;
        public readonly int VolumeProfilesScanned;
        public readonly int VolumeHazardsRegistered;
        public readonly int RendererFeaturesInspected;
        public readonly int RendererFeatureHazardsRegistered;
        public int RendererFeaturesScanned => RendererFeaturesInspected;
        public readonly int HdrpFrameSettingsTargetsRegistered;
        public readonly int LegacyPostProcessTargetsRegistered;
        public readonly int PostFxRegisteredTargets;
        public readonly int PostFxActiveSuppressed;
        public readonly int PostFxGameMutatedCount;
        public readonly long PairsStarted;
        public readonly long SharedCullHits;
        public readonly long SharedCullFallbacks;
        public readonly long SingleContextPairs, SingleContextFallbacks;
        public readonly string LeftCullFallback, RightCullFallback;
        public readonly long CullHandoffsCaptured;
        public readonly long CullHandoffsApplied;
        public readonly bool HasActiveCullReuse;
        public readonly long ShadowPassesSaved;
        public readonly long ShadowFallbacks;
        public readonly long ShadowHandoffsCaptured;
        public readonly long ShadowHandoffsApplied;
        public readonly bool HasActiveShadowHandoff;
        public readonly long EyeTargetParityFailures;
        public readonly SrpEyeTargetParityIssue LastEyeTargetParityStatus;
        public readonly long OverlayCamerasObserved;
        public readonly long CameraStackOverflows;
        public readonly long DynamicResolutionScopesApplied;
        public readonly long DynamicResolutionRollbackFailures;
        public readonly long OverlayStereoScopesApplied;
        public readonly long OverlayStereoRollbackFailures;
        public readonly long MsaaHdrMismatches;
        public readonly SrpMsaaHdrStatus LastMsaaHdrStatus;
        public readonly SrpMsaaHdrMismatchFlags LastMsaaHdrFlags;
        public readonly SrpStereoRenderCapability LastStereoCapability;
        public readonly SrpStereoCapabilityFlags LastStereoCapabilityFlags;
        public readonly long PostFxScopesApplied;
        public readonly long PostFxRollbackFailures;
        public readonly long RenderScaleChecks;
        public readonly long RenderScaleFailures;
        public readonly SrpRenderScaleStatus LastRenderScaleStatus;
        public readonly SrpRenderScaleFlags LastRenderScaleFlags;
        public readonly long ProjectionParityChecks;
        public readonly long ProjectionParityFailures;
        public readonly SrpStereoProjectionParityStatus LastProjectionParityStatus;
        public readonly SrpStereoProjectionParityFlags LastProjectionParityFlags;
        public readonly long ShaderStateScopesApplied;
        public readonly long ShaderStateRollbackFailures;
        public readonly SrpStereoQualityPreset LastQualityPreset;
        public readonly SrpStereoHeadroomState LastHeadroomState;
        public readonly float LastRecommendedRenderScale;
        public readonly int LastRecommendedMaxMsaaSamples;
        public readonly long PerformancePairSamples;
        public readonly long RenderScaleChanges;
        public readonly SrpFoveationTier LastFoveationTier;
        public readonly SrpFoveationAggressiveness LastFoveationAggressiveness;
        public readonly long RollbackCount;
        public readonly long FaultCount;
        public readonly long DispatchEventCount;
        public readonly int PipelineChangeCount;

        public SrpCoordinatorDiagnostics(
            RenderPipelineKind pipelineKind,
            bool active,
            bool faulted,
            int volumesInspected,
            int volumeProfilesScanned,
            int volumeHazardsRegistered,
            int rendererFeaturesInspected,
            int rendererFeatureHazardsRegistered,
            int postFxRegisteredTargets,
            int postFxActiveSuppressed,
            int postFxGameMutatedCount,
            long pairsStarted,
            long sharedCullHits,
            long sharedCullFallbacks,
            long shadowPassesSaved,
            long shadowFallbacks,
            long rollbackCount,
            long faultCount,
            long dispatchEventCount,
            int pipelineChangeCount,
            int hdrpFrameSettingsTargetsRegistered = 0,
            int legacyPostProcessTargetsRegistered = 0,
            long shadowHandoffsCaptured = 0,
            long shadowHandoffsApplied = 0,
            bool hasActiveShadowHandoff = false,
            long cullHandoffsCaptured = 0,
            long cullHandoffsApplied = 0,
            bool hasActiveCullReuse = false,
            long eyeTargetParityFailures = 0,
            SrpEyeTargetParityIssue lastEyeTargetParityStatus = SrpEyeTargetParityIssue.None,
            long overlayCamerasObserved = 0,
            long cameraStackOverflows = 0,
            long dynamicResolutionScopesApplied = 0,
            long dynamicResolutionRollbackFailures = 0,
            long overlayStereoScopesApplied = 0,
            long overlayStereoRollbackFailures = 0,
            long msaaHdrMismatches = 0,
            SrpMsaaHdrStatus lastMsaaHdrStatus = SrpMsaaHdrStatus.Disabled,
            SrpMsaaHdrMismatchFlags lastMsaaHdrFlags = SrpMsaaHdrMismatchFlags.None,
            SrpStereoRenderCapability lastStereoCapability = SrpStereoRenderCapability.Disabled,
            SrpStereoCapabilityFlags lastStereoCapabilityFlags = SrpStereoCapabilityFlags.None,
            long postFxScopesApplied = 0,
            long postFxRollbackFailures = 0,
            long renderScaleChecks = 0,
            long renderScaleFailures = 0,
            SrpRenderScaleStatus lastRenderScaleStatus = SrpRenderScaleStatus.Disabled,
            SrpRenderScaleFlags lastRenderScaleFlags = SrpRenderScaleFlags.None,
            long projectionParityChecks = 0,
            long projectionParityFailures = 0,
            SrpStereoProjectionParityStatus lastProjectionParityStatus = SrpStereoProjectionParityStatus.Disabled,
            SrpStereoProjectionParityFlags lastProjectionParityFlags = SrpStereoProjectionParityFlags.None,
            long shaderStateScopesApplied = 0,
            long shaderStateRollbackFailures = 0,
            SrpStereoQualityPreset lastQualityPreset = SrpStereoQualityPreset.Balanced,
            SrpStereoHeadroomState lastHeadroomState = SrpStereoHeadroomState.Disabled,
            float lastRecommendedRenderScale = 1.0f,
            int lastRecommendedMaxMsaaSamples = 1,
            SrpFoveationTier lastFoveationTier = SrpFoveationTier.Disabled,
            SrpFoveationAggressiveness lastFoveationAggressiveness = SrpFoveationAggressiveness.Off,
            long performancePairSamples = 0,
            long renderScaleChanges = 0,
            long singleContextPairs = 0,
            long singleContextFallbacks = 0,
            string leftCullFallback = null,
            string rightCullFallback = null)
        {
            PipelineKind = pipelineKind;
            Active = active;
            Faulted = faulted;
            VolumesInspected = volumesInspected;
            VolumeProfilesScanned = volumeProfilesScanned;
            VolumeHazardsRegistered = volumeHazardsRegistered;
            RendererFeaturesInspected = rendererFeaturesInspected;
            RendererFeatureHazardsRegistered = rendererFeatureHazardsRegistered;
            HdrpFrameSettingsTargetsRegistered = hdrpFrameSettingsTargetsRegistered;
            LegacyPostProcessTargetsRegistered = legacyPostProcessTargetsRegistered;
            PostFxRegisteredTargets = postFxRegisteredTargets;
            PostFxActiveSuppressed = postFxActiveSuppressed;
            PostFxGameMutatedCount = postFxGameMutatedCount;
            PairsStarted = pairsStarted;
            SharedCullHits = sharedCullHits;
            SharedCullFallbacks = sharedCullFallbacks;
            SingleContextPairs = singleContextPairs;
            SingleContextFallbacks = singleContextFallbacks;
            LeftCullFallback = leftCullFallback;
            RightCullFallback = rightCullFallback;
            CullHandoffsCaptured = cullHandoffsCaptured;
            CullHandoffsApplied = cullHandoffsApplied;
            HasActiveCullReuse = hasActiveCullReuse;
            ShadowPassesSaved = shadowPassesSaved;
            ShadowFallbacks = shadowFallbacks;
            ShadowHandoffsCaptured = shadowHandoffsCaptured;
            ShadowHandoffsApplied = shadowHandoffsApplied;
            HasActiveShadowHandoff = hasActiveShadowHandoff;
            EyeTargetParityFailures = eyeTargetParityFailures;
            LastEyeTargetParityStatus = lastEyeTargetParityStatus;
            OverlayCamerasObserved = overlayCamerasObserved;
            CameraStackOverflows = cameraStackOverflows;
            DynamicResolutionScopesApplied = dynamicResolutionScopesApplied;
            DynamicResolutionRollbackFailures = dynamicResolutionRollbackFailures;
            OverlayStereoScopesApplied = overlayStereoScopesApplied;
            OverlayStereoRollbackFailures = overlayStereoRollbackFailures;
            MsaaHdrMismatches = msaaHdrMismatches;
            LastMsaaHdrStatus = lastMsaaHdrStatus;
            LastMsaaHdrFlags = lastMsaaHdrFlags;
            LastStereoCapability = lastStereoCapability;
            LastStereoCapabilityFlags = lastStereoCapabilityFlags;
            PostFxScopesApplied = postFxScopesApplied;
            PostFxRollbackFailures = postFxRollbackFailures;
            RenderScaleChecks = renderScaleChecks;
            RenderScaleFailures = renderScaleFailures;
            LastRenderScaleStatus = lastRenderScaleStatus;
            LastRenderScaleFlags = lastRenderScaleFlags;
            ProjectionParityChecks = projectionParityChecks;
            ProjectionParityFailures = projectionParityFailures;
            LastProjectionParityStatus = lastProjectionParityStatus;
            LastProjectionParityFlags = lastProjectionParityFlags;
            ShaderStateScopesApplied = shaderStateScopesApplied;
            ShaderStateRollbackFailures = shaderStateRollbackFailures;
            LastQualityPreset = lastQualityPreset;
            LastHeadroomState = lastHeadroomState;
            LastRecommendedRenderScale = lastRecommendedRenderScale;
            LastRecommendedMaxMsaaSamples = lastRecommendedMaxMsaaSamples;
            PerformancePairSamples = performancePairSamples;
            RenderScaleChanges = renderScaleChanges;
            LastFoveationTier = lastFoveationTier;
            LastFoveationAggressiveness = lastFoveationAggressiveness;
            RollbackCount = rollbackCount;
            FaultCount = faultCount;
            DispatchEventCount = dispatchEventCount;
            PipelineChangeCount = pipelineChangeCount;
        }

        // Formats a single-line structured diagnostic checkpoint string.
        // Call only on startup, periodic checkpoints, or shutdown (never per-frame).
        public static string FormatLine(SrpCoordinatorDiagnostics d)
        {
            return FormatLine(ref d);
        }

        internal static string FormatLine(ref SrpCoordinatorDiagnostics d)
        {
            var sb = new StringBuilder(768);
            sb.Append("SRP_COORDINATOR_STATS pipeline=").Append(d.PipelineKind);
            sb.Append(" active=").Append(d.Active ? "true" : "false");
            sb.Append(" faulted=").Append(d.Faulted ? "true" : "false");
            sb.Append(" pairs=").Append(d.PairsStarted.ToString(CultureInfo.InvariantCulture));
            sb.Append(" volumes=").Append(d.VolumesInspected.ToString(CultureInfo.InvariantCulture));
            sb.Append(" profiles=").Append(d.VolumeProfilesScanned.ToString(CultureInfo.InvariantCulture));
            sb.Append(" volHazards=").Append(d.VolumeHazardsRegistered.ToString(CultureInfo.InvariantCulture));
            sb.Append(" features=").Append(d.RendererFeaturesInspected.ToString(CultureInfo.InvariantCulture));
            sb.Append(" featHazards=").Append(d.RendererFeatureHazardsRegistered.ToString(CultureInfo.InvariantCulture));
            sb.Append(" hdrpFrameTargets=").Append(d.HdrpFrameSettingsTargetsRegistered.ToString(CultureInfo.InvariantCulture));
            sb.Append(" legacyPostFxTargets=").Append(d.LegacyPostProcessTargetsRegistered.ToString(CultureInfo.InvariantCulture));
            sb.Append(" postFxTargets=").Append(d.PostFxRegisteredTargets.ToString(CultureInfo.InvariantCulture));
            sb.Append(" postFxSuppressed=").Append(d.PostFxActiveSuppressed.ToString(CultureInfo.InvariantCulture));
            sb.Append(" postFxMutated=").Append(d.PostFxGameMutatedCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cullHits=").Append(d.SharedCullHits.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cullFallbacks=").Append(d.SharedCullFallbacks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" singleContextPairs=").Append(d.SingleContextPairs.ToString(CultureInfo.InvariantCulture));
            sb.Append(" singleContextFallbacks=").Append(d.SingleContextFallbacks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" leftCullFallback=").Append(d.LeftCullFallback ?? "none");
            sb.Append(" rightCullFallback=").Append(d.RightCullFallback ?? "none");
            sb.Append(" cullHandoffsCaptured=").Append(d.CullHandoffsCaptured.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cullHandoffsApplied=").Append(d.CullHandoffsApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cullReuseActive=").Append(d.HasActiveCullReuse ? "true" : "false");
            sb.Append(" shadowSaved=").Append(d.ShadowPassesSaved.ToString(CultureInfo.InvariantCulture));
            sb.Append(" shadowFallbacks=").Append(d.ShadowFallbacks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" shadowHandoffsCaptured=").Append(d.ShadowHandoffsCaptured.ToString(CultureInfo.InvariantCulture));
            sb.Append(" shadowHandoffsApplied=").Append(d.ShadowHandoffsApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" shadowHandoffActive=").Append(d.HasActiveShadowHandoff ? "true" : "false");
            sb.Append(" eyeTargetParityFailures=").Append(d.EyeTargetParityFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lastEyeTargetParity=").Append(d.LastEyeTargetParityStatus);
            sb.Append(" overlaysObserved=").Append(d.OverlayCamerasObserved.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cameraStackOverflows=").Append(d.CameraStackOverflows.ToString(CultureInfo.InvariantCulture));
            sb.Append(" dynResScopesApplied=").Append(d.DynamicResolutionScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" dynResRollbackFailures=").Append(d.DynamicResolutionRollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overlayStereoScopesApplied=").Append(d.OverlayStereoScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" overlayStereoRollbackFailures=").Append(d.OverlayStereoRollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" msaaHdrMismatches=").Append(d.MsaaHdrMismatches.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lastMsaaHdrStatus=").Append(d.LastMsaaHdrStatus);
            sb.Append(" lastMsaaHdrFlags=").Append(d.LastMsaaHdrFlags);
            sb.Append(" lastStereoCapability=").Append(d.LastStereoCapability);
            sb.Append(" lastStereoCapabilityFlags=").Append(d.LastStereoCapabilityFlags);
            sb.Append(" postFxSafetyScopesApplied=").Append(d.PostFxScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" postFxSafetyRollbackFailures=").Append(d.PostFxRollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" renderScaleChecks=").Append(d.RenderScaleChecks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" renderScaleFailures=").Append(d.RenderScaleFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lastRenderScaleStatus=").Append(d.LastRenderScaleStatus);
            sb.Append(" lastRenderScaleFlags=").Append(d.LastRenderScaleFlags);
            sb.Append(" projectionParityChecks=").Append(d.ProjectionParityChecks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" projectionParityFailures=").Append(d.ProjectionParityFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lastProjectionParityStatus=").Append(d.LastProjectionParityStatus);
            sb.Append(" lastProjectionParityFlags=").Append(d.LastProjectionParityFlags);
            sb.Append(" shaderStateScopesApplied=").Append(d.ShaderStateScopesApplied.ToString(CultureInfo.InvariantCulture));
            sb.Append(" shaderStateRollbackFailures=").Append(d.ShaderStateRollbackFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" lastQualityPreset=").Append(d.LastQualityPreset);
            sb.Append(" lastHeadroomState=").Append(d.LastHeadroomState);
            sb.Append(" lastRecRenderScale=").Append(d.LastRecommendedRenderScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" lastRecMaxMsaa=").Append(d.LastRecommendedMaxMsaaSamples.ToString(CultureInfo.InvariantCulture));
            if (d.PerformancePairSamples != 0)
            {
                sb.Append(" performancePairs=").Append(d.PerformancePairSamples.ToString(CultureInfo.InvariantCulture));
                sb.Append(" scaleChanges=").Append(d.RenderScaleChanges.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append(" lastFoveationTier=").Append(d.LastFoveationTier);
            sb.Append(" lastFoveationAggressiveness=").Append(d.LastFoveationAggressiveness);
            sb.Append(" rollbacks=").Append(d.RollbackCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" faults=").Append(d.FaultCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" events=").Append(d.DispatchEventCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" pipelineChanges=").Append(d.PipelineChangeCount.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
