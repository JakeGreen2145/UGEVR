using System;
using System.Reflection;
using HarmonyLib;

namespace Ugevr
{
    // Internal seam around HarmonyLib.Harmony so production Unity Mono players always patch via
    // 0Harmony.dll while offline ManagedBoundary tests on .NET 10 can exercise the exact Prefix,
    // Postfix, Finalizer, and IL Transpiler logic without MonoMod 21.x CoreCLR 10 JIT crashes.
    internal interface ISrpHookBackend
    {
        void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer);
        void Unpatch(MethodInfo target);
    }

    internal sealed class HarmonySrpHookBackend : ISrpHookBackend
    {
        readonly string ownerId;
        readonly Harmony harmony;

        public HarmonySrpHookBackend(string ownerId)
        {
            this.ownerId = ownerId;
            harmony = new Harmony(ownerId);
        }

        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            harmony.Patch(
                target,
                prefix: prefix != null ? new HarmonyMethod(prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(postfix) : null,
                transpiler: transpiler != null ? new HarmonyMethod(transpiler) : null,
                finalizer: finalizer != null ? new HarmonyMethod(finalizer) : null,
                ilmanipulator: null);
        }

        public void Unpatch(MethodInfo target)
        {
            if (target != null)
                harmony.Unpatch(target, HarmonyPatchType.All, ownerId);
        }
    }

    // Automatic, fail-closed installer that detects the active URP or HDRP render pipeline asset,
    // installs the matching Harmony shadow-pass suppressor and single-context culling bridge into
    // Ugevr.SrpRendererHooks BEFORE SrpCoordinatorRuntimeHost.CreateForInjector(...), and cleanly
    // disposes/unpatches on teardown, disable, or pipeline asset swap.
    public sealed class SrpStereoReuseInstaller : IDisposable
    {
        readonly RenderPipelineKind pipelineKind;
        readonly object pipelineAsset;
        readonly SrpRendererHooks hooks;
        readonly IDisposable cullDisposable;
        readonly IDisposable shadowDisposable;
        readonly ISrpCullResultsBridge cullBridge;
        readonly ISrpShadowPassSuppressor shadowSuppressor;
        readonly ISrpShadowGlobalBridge shadowGlobalBridge;
        readonly Action<string> logInfo;
        bool disposed;

        public RenderPipelineKind PipelineKind => pipelineKind;
        public object PipelineAsset => pipelineAsset;
        public bool IsActive => !disposed && hooks != null && hooks.Current;
        public bool CullInstalled => !disposed && cullBridge != null && cullBridge.IsValid;
        public bool ShadowInstalled => !disposed && shadowSuppressor != null && shadowSuppressor.IsReady &&
                                       shadowGlobalBridge != null && shadowGlobalBridge.IsValid;
        public ISrpCullResultsBridge CullBridge => cullBridge;
        public ISrpShadowPassSuppressor ShadowSuppressor => shadowSuppressor;
        public ISrpShadowGlobalBridge ShadowGlobalBridge => shadowGlobalBridge;

        SrpStereoReuseInstaller(
            RenderPipelineKind pipelineKind,
            object pipelineAsset,
            SrpRendererHooks hooks,
            ISrpCullResultsBridge cullBridge,
            IDisposable cullDisposable,
            ISrpShadowGlobalBridge shadowGlobalBridge,
            ISrpShadowPassSuppressor shadowSuppressor,
            IDisposable shadowDisposable,
            Action<string> logInfo)
        {
            this.pipelineKind = pipelineKind;
            this.pipelineAsset = pipelineAsset;
            this.hooks = hooks;
            this.cullBridge = cullBridge;
            this.cullDisposable = cullDisposable;
            this.shadowGlobalBridge = shadowGlobalBridge;
            this.shadowSuppressor = shadowSuppressor;
            this.shadowDisposable = shadowDisposable;
            this.logInfo = logInfo;
        }

        // Resolves UGEVR_SRP_STEREO_REUSE precedence once: explicit env override wins over config.
        public static bool ResolveReuseEnabled(bool configEnableStereoReuse, Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            string raw = env(SrpCoordinatorConfig.EnvStereoReuse);
            if (!string.IsNullOrEmpty(raw))
            {
                string trimmed = raw.Trim();
                if (trimmed == "1" ||
                    string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (trimmed == "0" ||
                    string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return configEnableStereoReuse;
        }

        // Resolves whether automatic SRP stereo reuse hooks are requested via config or environment.
        // UGEVR_SRP_STEREO_REUSE=0 overrides configEnableStereoReuse unless individual flags remain active.
        public static bool IsReuseRequested(
            SrpCoordinatorConfig config,
            bool configEnableStereoReuse,
            Func<string, string> getEnv = null)
        {
            if (!config.Enabled) return false;
            if (config.SharedStereoCulling || config.StereoShadowReuse) return true;
            return ResolveReuseEnabled(configEnableStereoReuse, getEnv);
        }

        public static SrpStereoReuseInstaller TryInstall(
            SrpCoordinatorConfig config,
            bool configEnableStereoReuse,
            bool stacked,
            Action<string> logInfo = null,
            Action<string> logWarning = null,
            Func<object> getPipelineOverride = null,
            ISrpShadowGlobalBridge shadowGlobalBridgeOverride = null,
            Type urpMainLightPassTypeOverride = null,
            Type urpAdditionalLightsPassTypeOverride = null,
            Type urpPipelineTypeOverride = null,
            Type hdrpPipelineTypeOverride = null,
            Type hdrpShadowManagerTypeOverride = null,
            Type hdrpCameraTypeOverride = null,
            Type hdrpXrSystemTypeOverride = null,
            Type hdrpXrPassTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null,
            Type cullingResultsTypeOverride = null,
            Type cullingParametersTypeOverride = null,
            Type cameraTypeOverride = null,
            Type modernXrSystemTypeOverride = null,
            Type modernXrPassTypeOverride = null,
            Type renderPipelineManagerTypeOverride = null,
            Type hdrpShaderConfigTypeOverride = null)
        {
            return TryInstallInternal(
                config,
                configEnableStereoReuse,
                stacked,
                logInfo,
                logWarning,
                getPipelineOverride,
                shadowGlobalBridgeOverride,
                null,
                urpMainLightPassTypeOverride,
                urpAdditionalLightsPassTypeOverride,
                urpPipelineTypeOverride,
                hdrpPipelineTypeOverride,
                hdrpShadowManagerTypeOverride,
                hdrpCameraTypeOverride,
                hdrpXrSystemTypeOverride,
                hdrpXrPassTypeOverride,
                scriptableRenderContextTypeOverride,
                cullingResultsTypeOverride,
                cullingParametersTypeOverride,
                cameraTypeOverride,
                modernXrSystemTypeOverride,
                modernXrPassTypeOverride,
                renderPipelineManagerTypeOverride,
                hdrpShaderConfigTypeOverride);
        }

        internal static SrpStereoReuseInstaller TryInstallInternal(
            SrpCoordinatorConfig config,
            bool configEnableStereoReuse,
            bool stacked,
            Action<string> logInfo = null,
            Action<string> logWarning = null,
            Func<object> getPipelineOverride = null,
            ISrpShadowGlobalBridge shadowGlobalBridgeOverride = null,
            ISrpHookBackend hookBackendOverride = null,
            Type urpMainLightPassTypeOverride = null,
            Type urpAdditionalLightsPassTypeOverride = null,
            Type urpPipelineTypeOverride = null,
            Type hdrpPipelineTypeOverride = null,
            Type hdrpShadowManagerTypeOverride = null,
            Type hdrpCameraTypeOverride = null,
            Type hdrpXrSystemTypeOverride = null,
            Type hdrpXrPassTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null,
            Type cullingResultsTypeOverride = null,
            Type cullingParametersTypeOverride = null,
            Type cameraTypeOverride = null,
            Type modernXrSystemTypeOverride = null,
            Type modernXrPassTypeOverride = null,
            Type renderPipelineManagerTypeOverride = null,
            Type hdrpShaderConfigTypeOverride = null)
        {
            if (!config.Enabled || stacked)
                return null;

            bool wantCull = config.SharedStereoCulling;
            bool wantShadow = config.StereoShadowReuse;
            if (!wantCull && !wantShadow)
            {
                if (!IsReuseRequested(config, configEnableStereoReuse))
                    return null;
                wantCull = true;
                wantShadow = true;
            }

            // Do not overwrite externally installed SrpRendererHooks (e.g. game-specific integration).
            if (SrpRendererHooks.CurrentHooks != null)
            {
                if (logInfo != null)
                    logInfo("SRP_STEREO_REUSE_SKIPPED reason=external_hooks_present");
                return null;
            }

            object asset = null;
            try
            {
                var getter = getPipelineOverride ?? UnityPipelineAccess.GetPipeline;
                if (getter != null) asset = getter();
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("SRP_STEREO_REUSE pipeline lookup failed: " + ex.Message);
                return null;
            }

            if (asset == null)
                return null;

            var kind = SrpPipelineClassifier.ClassifyAsset(asset);
            if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
                return null;

            ISrpCullResultsBridge cullBridge = null;
            IDisposable cullDisposable = null;
            ISrpShadowGlobalBridge shadowGlobals = null;
            ISrpShadowPassSuppressor shadowSuppressor = null;
            IDisposable shadowDisposable = null;

            SrpRendererHooks hooks = null;
            try
            {
                if (kind == RenderPipelineKind.Universal)
                {
                    if (wantShadow)
                    {
                        var globals = shadowGlobalBridgeOverride ?? UnityShaderShadowGlobalBridge.CreateForUnity();
                        if (globals != null && globals.IsValid)
                        {
                            var suppressor = UrpShadowPassSuppressor.TryInstallInternal(
                                asset,
                                globals,
                                logWarning,
                                hookBackendOverride,
                                urpMainLightPassTypeOverride,
                                urpAdditionalLightsPassTypeOverride,
                                renderPipelineManagerTypeOverride);
                            shadowDisposable = suppressor;
                            if (suppressor != null && suppressor.IsReady)
                            {
                                shadowGlobals = globals;
                                shadowSuppressor = suppressor;
                            }
                            else if (suppressor != null)
                            {
                                suppressor.Dispose();
                                shadowDisposable = null;
                            }
                        }
                    }

                    if (wantCull)
                    {
                        var cull = UrpCullResultsBridge.TryInstallInternal(
                            asset,
                            logWarning,
                            hookBackendOverride,
                            urpPipelineTypeOverride,
                            scriptableRenderContextTypeOverride,
                            cullingResultsTypeOverride,
                            cullingParametersTypeOverride,
                            cameraTypeOverride,
                            modernXrSystemTypeOverride,
                            modernXrPassTypeOverride);
                        cullDisposable = cull;
                        if (cull != null && cull.IsValid) cullBridge = cull;
                        else if (cull != null)
                        {
                            cull.Dispose();
                            cullDisposable = null;
                        }
                    }
                }
                else if (kind == RenderPipelineKind.HighDefinition)
                {
                    if (wantShadow)
                    {
                        var globals = shadowGlobalBridgeOverride ?? UnityShaderShadowGlobalBridge.CreateForUnity();
                        if (globals != null && globals.IsValid)
                        {
                            var suppressor = HdrpShadowPassSuppressor.TryInstallInternal(
                                asset,
                                logWarning,
                                hookBackendOverride,
                                hdrpPipelineTypeOverride,
                                hdrpShadowManagerTypeOverride,
                                hdrpCameraTypeOverride,
                                hdrpShaderConfigTypeOverride);
                            shadowDisposable = suppressor;
                            if (suppressor != null && suppressor.IsReady)
                            {
                                shadowGlobals = globals;
                                shadowSuppressor = suppressor;
                            }
                            else if (suppressor != null)
                            {
                                suppressor.Dispose();
                                shadowDisposable = null;
                            }
                        }
                    }

                    if (wantCull)
                    {
                        var cull = HdrpCullResultsBridge.TryInstallInternal(
                            asset,
                            logWarning,
                            hookBackendOverride,
                            hdrpPipelineTypeOverride,
                            hdrpCameraTypeOverride,
                            hdrpXrSystemTypeOverride,
                            hdrpXrPassTypeOverride);
                        cullDisposable = cull;
                        if (cull != null && cull.IsValid) cullBridge = cull;
                        else if (cull != null)
                        {
                            cull.Dispose();
                            cullDisposable = null;
                        }
                    }
                }

                if (cullBridge == null && shadowSuppressor == null)
                {
                    if (logInfo != null)
                        logInfo("SRP_STEREO_REUSE_UNAVAILABLE pipeline=" + kind + " cull=false shadow=false");
                    return null;
                }

                hooks = new SrpRendererHooks(asset, cullBridge, shadowGlobals, shadowSuppressor);
                var installer = new SrpStereoReuseInstaller(
                    kind,
                    asset,
                    hooks,
                    cullBridge,
                    cullDisposable,
                    shadowGlobals,
                    shadowSuppressor,
                    shadowDisposable,
                    logInfo);

                if (logInfo != null)
                    logInfo("SRP_STEREO_REUSE_INSTALLED pipeline=" + kind +
                            " cull=" + installer.CullInstalled +
                            " shadow=" + installer.ShadowInstalled);
                return installer;
            }
            catch (Exception ex)
            {
                try { if (hooks != null) hooks.Dispose(); } catch { }
                try { if (cullDisposable != null) cullDisposable.Dispose(); } catch { }
                try { if (shadowDisposable != null) shadowDisposable.Dispose(); } catch { }
                if (logWarning != null)
                    logWarning("SRP_STEREO_REUSE install failed closed: " + ex.Message);
                return null;
            }
        }

        // Checks whether the installed hooks still match the active pipeline asset.
        // If the game swapped pipeline assets, immediately disposes and unpatches cleanly.
        public bool ValidateOrDisposeOnPipelineSwap()
        {
            if (disposed) return false;
            if (hooks != null && hooks.Current)
                return true;
            Dispose();
            return false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { if (hooks != null) hooks.Dispose(); } catch { }
            try { if (cullDisposable != null) cullDisposable.Dispose(); } catch { }
            try { if (shadowDisposable != null) shadowDisposable.Dispose(); } catch { }
            if (logInfo != null)
            {
                try { logInfo("SRP_STEREO_REUSE_DISPOSED pipeline=" + pipelineKind); }
                catch { }
            }
        }
    }
}
