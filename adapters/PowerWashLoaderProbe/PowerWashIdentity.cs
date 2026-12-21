using System;
using System.IO;
using System.Security.Cryptography;

namespace Ugevr.PowerWash
{
    internal static class PowerWashIdentity
    {
        internal const string Executable = "PowerWashSimulator.exe";
        const string OptIn = "-ugevr-powerwash-loader-probe";

        internal static string ReadProbeNonce(string[] arguments)
        {
            return ReadNonce(arguments, OptIn);
        }

        internal static string ReadNonce(string[] arguments, string option)
        {
            int index = Array.IndexOf(arguments, option);
            if (index < 0) return null;
            if (index != Array.LastIndexOf(arguments, option) || index + 1 >= arguments.Length)
                throw new ArgumentException("PowerWash opt-in requires one nonce.");
            string nonce = arguments[index + 1];
            if (nonce.Length != 32 || Array.Exists(nonce.ToCharArray(), value =>
                !(value >= '0' && value <= '9' || value >= 'a' && value <= 'f')))
                throw new ArgumentException("PowerWash opt-in nonce must be 32 lowercase hex digits.");
            return nonce;
        }

        internal static void RequireStagedImage(string executable)
        {
            string path = Path.GetFullPath(executable);
            if (!string.Equals(Path.GetFileName(path), Executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected PowerWash executable.");
            string root = Path.GetDirectoryName(path);
            string data = Path.Combine(root, "PowerWashSimulator_Data");
            // Steam build 20240979, pinned to the retained read-only staged copy.
            RequirePinnedFile(path, 884240, "3948e8c5fbe550e4d1bf23df570e8d6224e7122f8acc48c6f98bcf0b27b0fd90");
            RequirePinnedFile(Path.Combine(root, "UnityPlayer.dll"), 28526512,
                "03126eaebaa5360031e7cffebfb0e69bb8d0a0efe03444a5e3aad48c32aefba8");
            RequirePinnedFile(Path.Combine(root, "GameAssembly.dll"), 78226944,
                "f66095b503caea3500ad4253f11f5a963610438c28a9229bf999aa2e9e1f09bc");
            RequirePinnedFile(Path.Combine(data, "il2cpp_data", "Metadata", "global-metadata.dat"), 15018816,
                "529024f9cc8f9e383dd747d54703957971b4ed75cccde7da9b5a7d9a4cafc1d1");
            RequirePinnedFile(Path.Combine(data, "boot.config"), 143,
                "b9f1b1a608cbf4c6fa0ba75b54d911d8746b1e1f50b2982815361f25333c7b12");
        }

        internal static void RequirePinnedFile(string path, long length, string expected)
        {
            for (string current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("PowerWash probe inputs must not use reparse points.");
            }
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            {
                if (file.Length != length ||
                    BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant() != expected ||
                    file.Length != length)
                    throw new InvalidDataException("PowerWash probe input changed: " + Path.GetFileName(path));
            }
        }
    }
}
