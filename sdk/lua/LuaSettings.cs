using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UGEVR.Examples
{
    public sealed class LuaSettings
    {
        public readonly bool Invert;
        public readonly int GainPercent, OffsetMm;

        public LuaSettings(bool invert, int gainPercent, int offsetMm)
        {
            if (gainPercent < 0 || gainPercent > 400) throw new ArgumentOutOfRangeException("gainPercent");
            if (offsetMm < -2000 || offsetMm > 2000) throw new ArgumentOutOfRangeException("offsetMm");
            Invert = invert;
            GainPercent = gainPercent;
            OffsetMm = offsetMm;
        }
    }

    // Trusted, existing local Windows directory. No part of a Lua label is a path.
    internal sealed class LuaSettingsStore
    {
        internal static bool ValidSelection(string root, string profile, string file)
        {
            return !String.IsNullOrEmpty(root) && profile != null && file != null &&
                   !profile.EndsWith(".", StringComparison.Ordinal) && !file.EndsWith(".", StringComparison.Ordinal);
        }

        internal static bool StorageError(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is ArgumentException ||
                   e is NotSupportedException || e is System.Security.SecurityException;
        }

        [StructLayout(LayoutKind.Explicit, Size = 52)]
        struct FileInfoWin32
        {
            [FieldOffset(0)] public FileAttributes Attributes;
            [FieldOffset(40)] public uint Links;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoWin32 info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string source, string target, uint flags);

        internal readonly string Root;
        readonly string path, header;
        string prior;
        internal LuaSettings Current { get; private set; }

        internal LuaSettingsStore(string root, string name, string digest)
        {
            Root = root;
            CheckRoot();
            using (var sha = SHA256.Create())
            {
                string key = BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(name))).Replace("-", "");
                path = Path.Combine(root, key + ".yaml");
            }
            header = "schema_version: 1\nadaptation: \"" + name + "\"\nsource_sha256: \"" + digest + "\"\n";
            prior = Read();
            Current = prior == null ? new LuaSettings(false, 100, 0) : Parse(prior);
        }

        void CheckRoot()
        {
            if (String.IsNullOrEmpty(Root) || Root.Length < 4 || Root.Substring(1, 2) != @":\" ||
                Root.IndexOf(':', 2) >= 0 || Root.IndexOf('~') >= 0 || Root.EndsWith("\\", StringComparison.Ordinal) ||
                Path.GetFullPath(Root) != Root || new DriveInfo(Root.Substring(0, 3)).DriveType != DriveType.Fixed)
                throw new IOException("Expected a canonical local settings directory.");
            for (string dir = Root; dir != null; dir = Path.GetDirectoryName(dir))
            {
                var attr = File.GetAttributes(dir);
                if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Linked or invalid settings directory.");
            }
        }

        string Read()
        {
            FileAttributes attr;
            try { attr = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Linked or invalid settings file.");
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                FileInfoWin32 info;
                if (!GetFileInformationByHandle(file.SafeFileHandle, out info) || info.Links != 1 ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 512)
                    throw new IOException("Aliased or oversized settings file.");
                var bytes = new byte[(int)file.Length];
                int used = 0;
                while (used < bytes.Length)
                {
                    int count = file.Read(bytes, used, bytes.Length - used);
                    if (count == 0) throw new EndOfStreamException();
                    used += count;
                }
                return Encoding.ASCII.GetString(bytes);
            }
        }

        string Serialize(LuaSettings settings)
        {
            return header + "invert: " + (settings.Invert ? "true" : "false") +
                "\ngain_percent: " + settings.GainPercent.ToString(CultureInfo.InvariantCulture) +
                "\noffset_mm: " + settings.OffsetMm.ToString(CultureInfo.InvariantCulture) + "\n";
        }

        static int Integer(string line, string prefix)
        {
            int value;
            if (!line.StartsWith(prefix, StringComparison.Ordinal) ||
                !Int32.TryParse(line.Substring(prefix.Length), NumberStyles.AllowLeadingSign,
                                CultureInfo.InvariantCulture, out value))
                throw new IOException("Invalid integer setting.");
            return value;
        }

        LuaSettings Parse(string yaml)
        {
            if (!yaml.StartsWith(header, StringComparison.Ordinal))
                throw new IOException("Settings version, adaptation or source mismatch.");
            string[] lines = yaml.Substring(header.Length).Split('\n');
            if (lines.Length != 4) throw new IOException("Invalid settings fields.");
            var result = new LuaSettings(lines[0] == "invert: true", Integer(lines[1], "gain_percent: "),
                                         Integer(lines[2], "offset_mm: "));
            // Accept only this canonical YAML subset, including exact scalar types.
            if (Serialize(result) != yaml) throw new IOException("Noncanonical settings.");
            return result;
        }

        internal void Save(LuaSettings next)
        {
            CheckRoot();
            string text = Serialize(next);
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            using (new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
                                  FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                if (Read() != prior) throw new IOException("Settings changed since activation.");
                string temp = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
                bool owned = false;
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                                                     FileShare.None, 512, FileOptions.WriteThrough))
                    {
                        owned = true;
                        file.Write(bytes, 0, bytes.Length);
                    }
                    // Same directory, write through, replace only an observed predecessor.
                    if (!MoveFileEx(temp, path, prior == null ? 8u : 9u))
                        throw new IOException("Settings commit failed, Win32 " + Marshal.GetLastWin32Error());
                    owned = false;
                    prior = text;
                    Current = next;
                }
                finally { if (owned) File.Delete(temp); }
            }
        }
    }
}
