using System;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ugevr.PowerWash
{
    internal static class PowerWashIdentity
    {
        internal const string Executable = "PowerWashSimulator.exe";
        const string OptIn = "-ugevr-powerwash-loader-probe";

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr GetCommandLineW();

        [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(IntPtr commandLine, out int count);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr LocalFree(IntPtr memory);

        internal static string[] ReadProcessArguments()
        {
            // BepInEx embeds Mono without launching a managed Main. Use the
            // original Windows process command line for the opt-in.
            IntPtr commandLine = GetCommandLineW();
            if (commandLine == IntPtr.Zero) throw new InvalidOperationException("missing process command line");
            IntPtr argv = CommandLineToArgvW(commandLine, out int count);
            if (argv == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (count < 1 || count > 512) throw new ArgumentException("unexpected process argument count");
                var result = new string[count];
                for (int i = 0; i < count; ++i)
                    result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return result;
            }
            finally { LocalFree(argv); }
        }

        internal static string ReadProbeNonce(string[] arguments)
        {
            return ReadNonce(arguments, OptIn);
        }

        internal static string ReadNonce(string[] arguments, string option)
        {
            int index = arguments.Length > 1 ? Array.IndexOf(arguments, option, 1) : -1;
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
