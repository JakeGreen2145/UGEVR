using System;
using System.Globalization;
using System.IO;

namespace Ugevr
{
    // Shared by controller previews and the player. Route support is a
    // prerequisite, never proof that a device, pipeline or camera is usable.
    internal sealed class SessionRoute
    {
        internal const string OpenVr = "openvr", OpenXr = "standalone-openxr-d3d11",
            V5 = "openxr-v5", Hosted = "hosted-il2cpp";
        internal const string DisableHdr = "-ugevrDisableEyeHDR", DepthOption = "-ugevrDepth";

        internal static void RequireKnown(string route)
        {
            if (route != OpenVr && route != OpenXr && route != V5 && route != Hosted)
                throw new ArgumentException("Unknown route. Expected openvr, standalone-openxr-d3d11, openxr-v5 or hosted-il2cpp.");
        }

        internal const string CameraUnityVersion = "2019.4.31f1", CameraPipelineMajor = "7";

        // The portal uses the same borrowed URP stack on both Mono routes.
        internal static string CameraPassRefusal(string route, bool universal, bool highDefinition,
            bool hasViewport, bool stacked, bool conflictingAdapters, bool portal = false)
        {
            RequireKnown(route);
            if (route != OpenVr && route != OpenXr)
                return "The camera pass requires OpenVR or standalone OpenXR D3D11.";
            if (universal == highDefinition) return "Select exactly one URP or HDRP camera pass.";
            if (!hasViewport || conflictingAdapters)
                return "An SRP camera pass requires CameraViewport without UI, culling, current-camera or jitter adapters.";
            if (stacked && (highDefinition || (route == OpenXr && !portal)))
                return "This camera pass requires one CameraViewport without a stack.";
            return String.Empty;
        }

        internal static bool HistoryGap(bool written, int delta) { return written && delta != 1; }

        internal static string SceneEyeRefusal(string route, string pipeline, string effect, bool clipLimits = false)
        {
            RequireKnown(route);
            if (clipLimits && route == OpenXr)
            {
                if (pipeline == "builtin") return String.Empty;
                if (pipeline == "unknown") return "Confirm the OpenXR camera pipeline with --pipeline builtin, urp or hdrp.";
                return CameraPassRefusal(route, pipeline == "urp", pipeline == "hdrp",
                    hasViewport: true, stacked: false, conflictingAdapters: false);
            }
            if (route != OpenVr) return effect + " requires Built-in OpenVR.";
            if (pipeline == "unknown") return "Confirm the Built-in pipeline with --pipeline builtin before previewing.";
            return pipeline == "builtin" ? String.Empty : effect + " is unavailable on scriptable render pipelines.";
        }

        internal static string DepthRefusal(string route)
        {
            RequireKnown(route);
            switch (route)
            {
                case OpenVr: return "The OpenVR near clip limit does not configure depth submission. The D24 check is unavailable.";
                case V5: return "The D3D12 V5 route does not accept the D24 depth check.";
                case Hosted: return "Hosted IL2CPP does not expose the D24 depth check.";
                default: return String.Empty;
            }
        }

        internal readonly string Name;
#if NET
        [System.Diagnostics.CodeAnalysis.MaybeNull]
#endif
        internal readonly string PathToLoader;
        internal readonly bool DisableEyeHdr, RequestPacing, PairedActions;
        internal readonly DepthSettings Depth;
#if UGEVR_V5_MONO
        internal readonly bool Resolve4x;
        internal readonly int ScaleMilli;
#endif

        static bool Flag(string arg, string option, ref bool requested, bool exact = false)
        {
            if (!arg.StartsWith(option, StringComparison.OrdinalIgnoreCase)) return false;
            if (requested || !arg.Equals(option, exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use " + option + " once without a value.");
            requested = true;
            return true;
        }

        // Resolve the complete request before reserving a runtime. A malformed
        // or incompatible opt-in must never silently start another route.
        internal SessionRoute(string[] args)
        {
#if UGEVR_V5_MONO
            DisableEyeHdr = RequestPacing = PairedActions = false;
            Depth = default(DepthSettings);
            Name = V5;
            PathToLoader = V5MonoOptions.Loader(args, out Resolve4x, out ScaleMilli);
#else
            bool singleView = false;
            const string option = "-ugevrOpenXR";
            const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
            for (int i = 1; i < args.Length; ++i)
            {
                string arg = args[i];
                if (Flag(arg, DisableHdr, ref DisableEyeHdr) ||
                    Flag(arg, "-ugevrRuntimePacing", ref RequestPacing) ||
                    Flag(arg, "-ugevrPairedActions", ref PairedActions, true)) continue;
                if (arg.StartsWith("-ugevrSingleViewScript", ignoreCase)) singleView = true;
                if (arg.StartsWith("-ugevrV5EyeScale", ignoreCase))
                    throw new ArgumentException("V5 eye scale requires a V5 loader.");
                if (!arg.StartsWith(option, ignoreCase)) continue;
                if (PathToLoader != null || !arg.Equals(option, ignoreCase) ||
                    ++i >= args.Length || !OpenXRStartup.ValidPath(args[i]))
                    throw new ArgumentException("Expected one -ugevrOpenXR followed by an absolute local openxr_loader.dll path.");
                PathToLoader = args[i];
            }
            Name = PathToLoader == null ? OpenVr : OpenXr;
            if (Name != OpenVr && (DisableEyeHdr || singleView))
                throw new NotSupportedException(SceneEyeRefusal(Name, "unknown", DisableEyeHdr ? DisableHdr : "-ugevrSingleViewScript"));
            if (PairedActions && Name != OpenXr)
                throw new ArgumentException("Scripted paired actions require the explicit OpenXR loader.");
            Depth = new DepthSettings(args);
            if (Depth.Requested && Name != OpenXr) throw new ArgumentException(DepthRefusal(Name));
#endif
        }
    }

    // A preview and a real host use the same single-precision rules. Only
    // the per-host correspondence check holds generation and texture identity.
    internal struct DepthSettings
    {
        internal readonly bool Requested, Reversed;
        internal readonly float Near, Far, SubmittedNear, SubmittedFar;
        const string Check = "-ugevrDepthCheck=", Scale = "-ugevrDepthScale=";

        static float DecimalValue(string text)
        {
            float value;
            if (!Single.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                || !(value > 0 && value < Single.PositiveInfinity))
                throw new ArgumentException("Expected a finite positive decimal depth value.");
            return value;
        }

        internal DepthSettings(string[] args)
        {
            this = default(DepthSettings);
            var check = default(string);
            var scale = default(string);
            const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
            foreach (string arg in args)
            {
                if (!arg.StartsWith(SessionRoute.DepthOption, ignoreCase)) continue;
                if (!Requested && arg.Equals(SessionRoute.DepthOption, ignoreCase)) Requested = true;
                else if (check == null && arg.StartsWith(Check, ignoreCase)) check = arg.Substring(Check.Length);
                else if (scale == null && arg.StartsWith(Scale, ignoreCase)) scale = arg.Substring(Scale.Length);
                else throw new ArgumentException("Duplicate or malformed OpenXR depth option.");
            }
            if (check == null)
            {
                if (scale != null) throw new ArgumentException("Depth scale requires -ugevrDepthCheck for the source camera.");
                return;
            }
            if (!Requested) throw new ArgumentException("The metric depth check requires exactly one -ugevrDepth.");
            string[] parts = check.Split(',');
            if (parts.Length != 3 || (parts[2] != "forward" && parts[2] != "reversed"))
                throw new ArgumentException("Expected one -ugevrDepthCheck=nearMeters,farMeters,forward|reversed.");
            Reversed = parts[2] == "reversed";
            Near = DecimalValue(parts[0]);
            Far = DecimalValue(parts[1]);
            float factor = scale == null ? 1 : DecimalValue(scale);
            if (factor < .5f || factor > 2) throw new ArgumentException("Expected one -ugevrDepthScale=0.5 through 2.");
            SubmittedNear = Near * factor;
            SubmittedFar = Far * factor;
            if (!(Near < Far && SubmittedNear > 0 && SubmittedNear < SubmittedFar && SubmittedFar < Single.PositiveInfinity))
                throw new ArgumentException("Invalid source or scaled OpenXR depth range.");
        }
    }

    internal static class OpenXRStartup
    {
#if !NET
        internal static string Loader(string[] args) { return new SessionRoute(args).PathToLoader; }
#endif

        internal static bool ValidPath(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length > 3 && path[1] == ':' &&
                path[2] == '\\' && Path.GetFullPath(path) == path &&
                String.Equals(Path.GetFileName(path), "openxr_loader.dll", StringComparison.OrdinalIgnoreCase);
        }
    }
}
