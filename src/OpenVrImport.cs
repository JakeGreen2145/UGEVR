using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ugevr
{
    // Unity can resolve managed P/Invokes against its own Plugins folder
    // while the native bridge imports the SDK deployed next to the player.
    // Each DLL has separate VR_Init state. Only map this assembly's imports.
    internal static class OpenVrImport
    {
        const string Runtime = "mono-2.0-bdwgc.dll";
        const string Library = "openvr_api.dll";
        // SHA-256 pins from vendor/vr-sdk.json.
        const string X64 = "bab8ac6ef64e68a9ca53315b0014d131088584b2efdfa6db511d67ec03cfcb4a";
        const string X86 = "ab696e4f218a95b3e396bc310f9fe6485df48c99c0969762083212b1e1f025a6";

        [DllImport(Runtime, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr mono_image_loaded(string name);
        [DllImport(Runtime, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr mono_image_get_guid(IntPtr image);
        [DllImport(Runtime, CallingConvention = CallingConvention.Cdecl)]
        static extern void mono_dllmap_insert(IntPtr image, string source, string entry, string target, string replacement);

        internal static string Target(string dataPath, int pointerSize)
        {
            if (pointerSize != 8 && pointerSize != 4) return null;
            string plugins = Path.Combine(dataPath, "Plugins");
            string architecture = pointerSize == 8 ? "x86_64" : "x86";
            if (!File.Exists(Path.Combine(Path.Combine(plugins, architecture), Library)) &&
                !File.Exists(Path.Combine(plugins, Library))) return null;
            string root = Path.GetDirectoryName(Path.GetFullPath(dataPath));
            string target = Path.Combine(root, Library);
            if (!File.Exists(target)) return null;
            using (var file = File.OpenRead(target))
            using (var sha = SHA256.Create())
            {
                string digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                if (!String.Equals(digest, pointerSize == 8 ? X64 : X86, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unexpected OpenVR SDK in the player directory.");
            }
            return target;
        }

        internal static bool Bind(string dataPath)
        {
            string target = Target(dataPath, IntPtr.Size);
            if (target == null) return false;
            var module = typeof(OpenVrImport).Module;
            var image = mono_image_loaded(module.Assembly.GetName().Name);
            // A null image requests a process-wide mapping. Never allow that.
            if (image == IntPtr.Zero || !String.Equals(Marshal.PtrToStringAnsi(mono_image_get_guid(image)),
                    module.ModuleVersionId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Could not identify the injector's Mono image for OpenVR.");
            mono_dllmap_insert(image, "openvr_api", null, target, null);
            return true;
        }
    }
}
