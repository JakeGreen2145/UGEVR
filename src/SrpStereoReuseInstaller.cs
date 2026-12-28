using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Ugevr
{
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

    internal sealed class SrpHookSet : IDisposable
    {
        readonly ISrpHookBackend backend;
        readonly Stack<MethodInfo> patches = new Stack<MethodInfo>(3);

        internal SrpHookSet(ISrpHookBackend backend, string name)
        {
            this.backend = backend ?? new HarmonySrpHookBackend("dev.ugevr.srp." + name + "." + Guid.NewGuid().ToString("N"));
        }

        internal static T TryInstall<T>(T active, string name, Action<string> warn, Func<T> create, Func<T, bool> ready)
            where T : class, IDisposable
        {
            if (active != null)
            {
                warn?.Invoke(name + " already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                T instance = create();
                if (instance == null || ready(instance)) return instance;
                instance.Dispose();
            }
            catch (Exception ex)
            {
                warn?.Invoke(name + " failed closed during install: " + ex.Message);
            }
            return null;
        }

        internal void Patch(MethodInfo target, MethodInfo prefix = null, MethodInfo postfix = null,
            MethodInfo transpiler = null, MethodInfo finalizer = null)
        {
            // A backend can throw after registering a patch. Roll that target back too.
            patches.Push(target);
            backend.Patch(target, prefix, postfix, transpiler, finalizer);
        }

        public void Dispose()
        {
            while (patches.Count != 0)
            {
                try { backend.Unpatch(patches.Pop()); }
                catch { }
            }
        }
    }

    // Automatic, fail-closed installer that detects the active URP or HDRP render pipeline asset,
    // installs the matching Harmony shadow-pass suppressor and single-context culling bridge into
    // Ugevr.SrpRendererHooks BEFORE SrpCoordinatorRuntimeHost.CreateForInjector(...), and cleanly
    // disposes/unpatches on teardown, disable, or pipeline asset swap.
    internal sealed class SrpStereoReuseInstaller : IDisposable
    {
        readonly RenderPipelineKind pipelineKind;
        readonly SrpRendererHooks hooks;
        readonly Action<string> logInfo;
        bool disposed;

        public bool CullInstalled => !disposed && hooks.Cull != null && hooks.Cull.IsValid;
        public bool ShadowInstalled => !disposed && hooks.Shadows != null && hooks.Shadows.IsReady &&
                                       hooks.Globals != null && hooks.Globals.IsValid;
        public bool SingleContextInstalled => !disposed && hooks.SingleContext != null && hooks.SingleContext.IsValid;
        public ISrpCullResultsBridge CullBridge => hooks.Cull;
        public ISrpSingleContextStereoBridge SingleContextBridge => hooks.SingleContext;

        SrpStereoReuseInstaller(
            RenderPipelineKind pipelineKind,
            SrpRendererHooks hooks,
            Action<string> logInfo)
        {
            this.pipelineKind = pipelineKind;
            this.hooks = hooks;
            this.logInfo = logInfo;
        }

        internal static SrpStereoReuseInstaller TryInstall(
            SrpCoordinatorConfig config,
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
            Type scriptableRenderContextTypeOverride = null,
            Type cullingResultsTypeOverride = null,
            Type cullingParametersTypeOverride = null,
            Type cameraTypeOverride = null,
            Type renderPipelineManagerTypeOverride = null,
            Type hdrpShaderConfigTypeOverride = null)
        {
            if (stacked || (!config.SharedStereoCulling && !config.StereoShadowReuse)) return null;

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

            ISrpCullResultsBridge cull = null;
            ISrpShadowPassSuppressor shadows = null;
            ISrpShadowGlobalBridge globals = null;
            ISrpSingleContextStereoBridge singleContext = null;
            SrpRendererHooks hooks = null;
            try
            {
                bool urp = kind == RenderPipelineKind.Universal;
                if (config.StereoShadowReuse)
                {
                    var bridge = shadowGlobalBridgeOverride ?? UnityShaderShadowGlobalBridge.CreateForUnity();
                    if (bridge != null && bridge.IsValid)
                    {
                        shadows = urp
                            ? (ISrpShadowPassSuppressor)UrpShadowPassSuppressor.TryInstall(
                                asset, bridge, logWarning, hookBackendOverride, urpMainLightPassTypeOverride,
                                urpAdditionalLightsPassTypeOverride, renderPipelineManagerTypeOverride)
                            : HdrpShadowPassSuppressor.TryInstall(
                                asset, logWarning, hookBackendOverride, hdrpPipelineTypeOverride,
                                hdrpShadowManagerTypeOverride, hdrpCameraTypeOverride, hdrpShaderConfigTypeOverride);
                        if (shadows != null) globals = bridge;
                    }
                }

                if (config.SharedStereoCulling)
                {
                    cull = urp
                        ? (ISrpCullResultsBridge)UrpCullResultsBridge.TryInstall(
                            asset, logWarning, hookBackendOverride, urpPipelineTypeOverride,
                            scriptableRenderContextTypeOverride, cullingResultsTypeOverride, cullingParametersTypeOverride,
                            cameraTypeOverride)
                        : HdrpCullResultsBridge.TryInstall(
                            asset, logWarning, hookBackendOverride, hdrpPipelineTypeOverride, hdrpCameraTypeOverride);
                }

                if (config.SingleContextStereo && cull != null)
                {
                    singleContext = SrpSingleContextStereoBridge.TryInstall(
                        asset, logWarning, hookBackendOverride,
                        urp ? urpPipelineTypeOverride : hdrpPipelineTypeOverride,
                        scriptableRenderContextTypeOverride);
                }

                if (cull == null && shadows == null)
                {
                    Release(hooks, cull, shadows, singleContext);
                    if (logInfo != null)
                        logInfo("SRP_STEREO_REUSE_UNAVAILABLE pipeline=" + kind + " cull=false shadow=false singleContext=false");
                    return null;
                }

                hooks = new SrpRendererHooks(asset, cull, globals, shadows, singleContext);
                var installer = new SrpStereoReuseInstaller(kind, hooks, logInfo);
                if (logInfo != null)
                    logInfo("SRP_STEREO_REUSE_INSTALLED pipeline=" + kind +
                            " cull=" + installer.CullInstalled +
                            " shadow=" + installer.ShadowInstalled +
                            " singleContext=" + installer.SingleContextInstalled);
                return installer;
            }
            catch (Exception ex)
            {
                Release(hooks, cull, shadows, singleContext);
                if (logWarning != null)
                    logWarning("SRP_STEREO_REUSE install failed closed: " + ex.Message);
                return null;
            }
        }

        static void Release(SrpRendererHooks hooks, ISrpCullResultsBridge cull, ISrpShadowPassSuppressor shadows,
            ISrpSingleContextStereoBridge singleContext)
        {
            hooks?.Dispose();
            try { (singleContext as IDisposable)?.Dispose(); } catch { }
            try { (cull as IDisposable)?.Dispose(); } catch { }
            try { (shadows as IDisposable)?.Dispose(); } catch { }
        }

        // Checks whether the installed hooks still match the active pipeline asset.
        // If the game swapped pipeline assets, immediately disposes and unpatches cleanly.
        public bool ValidateOrDisposeOnPipelineSwap()
        {
            if (disposed) return false;
            if (hooks.Current) return true;
            Dispose();
            return false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Release(hooks, hooks.Cull, hooks.Shadows, hooks.SingleContext);
            if (logInfo != null)
            {
                try { logInfo("SRP_STEREO_REUSE_DISPOSED pipeline=" + pipelineKind); }
                catch { }
            }
        }
    }
}
