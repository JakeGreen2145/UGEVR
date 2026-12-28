using System;
using System.IO;
using Microsoft.Win32;

namespace Ugevr
{
    // Shared by the net35 player and the controller. Never search PATH, the
    // current directory, or DLL paths taken from an untrusted runtime manifest.
    internal static class RuntimeDiscovery
    {
        internal const string Host = "UGEVR.OpenXR.dll";
        internal const string D3D12 = "UgevrUnityD3D12.dll";
        internal const string OpenVr = "UnityVRRenderBridge.dll";
        internal const string Option = "-ugevrOpenXR";
        const string ActiveKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Khronos\OpenXR\1";

        internal static string Validate(string value)
        {
            if (value == "auto" || value == "openxr" || value == "openvr") return value;
            throw new FormatException("Runtime must be auto, openxr or openvr.");
        }

        internal static string Plugin(bool d3d12, bool openXr)
        {
            return d3d12 ? D3D12 : openXr ? Host : OpenVr;
        }

#if NET
        [return: System.Diagnostics.CodeAnalysis.MaybeNull]
#endif
        static string ReadRegistry(string key, string name)
        {
#if NET
            if (!OperatingSystem.IsWindows()) return null;
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var xr = machine.OpenSubKey(key.Substring(@"HKEY_LOCAL_MACHINE\".Length));
            return xr?.GetValue(name) as string;
#else
            // The injector runs inside the x64 player, hence the 64-bit registry view.
            return Registry.GetValue(key, name, null) as string;
#endif
        }

#if NET
        internal static string? ActiveManifest(string? environment, Func<string, string, string?> registry)
#else
        internal static string ActiveManifest(string environment, Func<string, string, string> registry)
#endif
        {
            try
            {
                // A broken override must not silently select a different installed runtime.
                var path = String.IsNullOrEmpty(environment) ? registry(ActiveKey, "ActiveRuntime") : environment;
                if (!String.IsNullOrEmpty(path) && path.Length > 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/') &&
                    path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                    return Path.GetFullPath(path);
            }
            catch (UnauthorizedAccessException) {}
            catch (System.Security.SecurityException) {}
            catch (IOException) {}
            catch (ArgumentException) {}
            return null;
        }

#if NET
        internal static string? FindLoader(string root, string system, string programs, string? programs86)
#else
        internal static string FindLoader(string root, string system, string programs, string programs86)
#endif
        {
            foreach (var directory in new[] { root, system })
            {
                if (String.IsNullOrEmpty(directory)) continue;
                var path = Path.Combine(directory, "openxr_loader.dll");
                if (OpenXRStartup.ValidPath(path) && File.Exists(path)) return path;
            }
            foreach (var directory in new[] { programs86, programs })
            {
                if (String.IsNullOrEmpty(directory)) continue;
                foreach (string relative in new[] { @"Steam\steamapps\common\SteamVR\bin\win64\openxr_loader.dll",
                    @"Oculus\Support\oculus-runtime\openxr_loader.dll",
                    @"Virtual Desktop Streamer\OpenXR\openxr_loader.dll",
                    @"Virtual Desktop Streamer\openxr_loader.dll" })
                {
                    var path = Path.Combine(directory, relative);
                    if (OpenXRStartup.ValidPath(path) && File.Exists(path)) return path;
                }
            }
            return null;
        }

        // Explicit selection may use a loader with its own runtime discovery.
        // Auto requires both a registered manifest and a locally usable payload.
#if NET
        internal static string? Resolve(string requested, string root, bool d3d12, string? explicitLoader = null, string? dataPath = null)
#else
        internal static string Resolve(string requested, string root, bool d3d12, string explicitLoader = null, string dataPath = null)
#endif
        {
            if (Validate(requested) == "openvr") return null;
            bool required = requested == "openxr";
            if (!File.Exists(Path.Combine(root, Plugin(d3d12, true))) &&
                !(d3d12 && dataPath != null && File.Exists(Path.Combine(dataPath, "Plugins/x86_64/" + D3D12))))
            {
                if (required) throw new FileNotFoundException("Missing OpenXR host " + Plugin(d3d12, true));
                return null;
            }
            if (!required && ActiveManifest(Environment.GetEnvironmentVariable("XR_RUNTIME_JSON"), ReadRegistry) == null)
                return null;
            var loader = explicitLoader ?? FindLoader(root, Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
            if (loader != null && OpenXRStartup.ValidPath(loader) && File.Exists(loader)) return loader;
            if (required) throw new FileNotFoundException("OpenXR requires a trusted local openxr_loader.dll.");
            return null;
        }
    }
}
