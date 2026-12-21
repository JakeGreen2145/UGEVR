using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ugevr.Ori
{
    internal static class OriIdentity
    {
        internal const string Executable = "oriwotw.exe";
        internal const string OptIn = "-ugevr-ori-stereo";

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr GetCommandLineW();

        [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(IntPtr commandLine, out int count);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr LocalFree(IntPtr memory);

        internal static string[] ProcessArguments()
        {
            var line = GetCommandLineW();
            if (line == IntPtr.Zero) throw new InvalidOperationException("Missing original process command line.");
            var argv = CommandLineToArgvW(line, out int count);
            if (argv == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (count < 1 || count > 512) throw new ArgumentException("Unexpected process argument count.");
                var args = new string[count];
                for (int i = 0; i < count; ++i)
                    args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return args;
            }
            finally { LocalFree(argv); }
        }

        internal static string Nonce(string[] args)
        {
            int index = args.Length > 1 ? Array.IndexOf(args, OptIn, 1) : -1;
            if (index < 0) return null;
            if (index != Array.LastIndexOf(args, OptIn) || index + 1 >= args.Length)
                throw new ArgumentException("Expected one Ori startup opt-in with a nonce.");
            string nonce = args[index + 1];
            if (nonce.Length != 32 || Array.Exists(nonce.ToCharArray(), c =>
                !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
                throw new ArgumentException("Expected a 32-digit lowercase hexadecimal nonce.");
            return nonce;
        }

        internal static void RequireImage(string image)
        {
            string path = Path.GetFullPath(image);
            if (!String.Equals(Path.GetPathRoot(path), @"X:\", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(path), Executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected Ori player image.");
            string root = Path.GetDirectoryName(path);
            string data = Path.Combine(root, "oriwotw_Data");
            RequireFile(path, 650752, "7f6bf137f31c6e0fb644103a87a0cc66b9354cfd29c97d0ea2751407ff601d22");
            RequireFile(Path.Combine(root, "GameAssembly.dll"), 77572608,
                "475827a37396bdfbc6678b8c430f02bcfb6fcae47162d570266911647a341a89");
            RequireFile(Path.Combine(root, "UnityPlayer.dll"), 23571968,
                "2b3fb84a9af767dd126ec484e61c1178f3ab5ba8952474c49467d5b0be7b2c0c");
            RequireFile(Path.Combine(root, "steam_appid.txt"), 7,
                "3df62f8697faca7e6cd93c8903c869f2cb2f20bd54e5b56cbee46f56fa06af7b");
            RequireFile(Path.Combine(data, "boot.config"), 163,
                "067598df4ffc907c36c402637f23de7355327550e67ae2a05b2fa85c701a8a3c");
            RequireFile(Path.Combine(data, "globalgamemanagers"), 2508600,
                "86e39b4f7b7ef28e2ec1a1c006428e9ad614fd928633adfa043d8a46b3db4984");
            RequireFile(Path.Combine(data, "il2cpp_data", "Metadata", "global-metadata.dat"), 20949544,
                "c3704eeaab71f0199cfda92dd209799a168bf0f9229e8eb8becd0446d52b35be");
        }

        static void RequireFile(string path, long bytes, string sha)
        {
            if (!String.Equals(HashFile(path, bytes), sha, StringComparison.Ordinal))
                throw new InvalidDataException("Ori input changed: " + Path.GetFileName(path));
        }

        internal static string HashFile(string path, long bytes)
        {
            for (string name = path; !String.IsNullOrEmpty(name); name = Path.GetDirectoryName(name))
                if ((File.GetAttributes(name) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Redirected Ori probe input.");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
            {
                if (stream.Length != bytes || bytes <= 0 || bytes > 128L * 1024 * 1024)
                    throw new InvalidDataException("Unexpected Ori input size: " + Path.GetFileName(path));
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }
    }

}
