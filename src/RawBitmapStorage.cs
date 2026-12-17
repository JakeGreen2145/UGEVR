using System;
using System.IO;
using System.Text;

namespace Ugevr
{
    internal static class RawBitmapStorage
    {
        // Machine-local opt-in. An unavailable configured destination never
        // redirects a multi-megabyte capture back into the game/session folder.
        internal static string Configure(string evidence, string runId, string config)
        {
            string root;
            try { root=File.ReadAllText(config).Trim(); }
            catch (FileNotFoundException) { return evidence; }
            catch (DirectoryNotFoundException) { return evidence; }
            if (!Path.IsPathRooted(root) || Path.GetPathRoot(root).Length!=3 ||
                root.Length<4 || root[1]!=':' || root[2]!='\\')
                throw new IOException("Expected an absolute local bitmap root.");
            string id=String.IsNullOrEmpty(runId) ? Guid.NewGuid().ToString("D") : new Guid(runId).ToString("D");
            string path=Path.Combine(Path.GetFullPath(root),id);
            // The bridge currently accepts narrow Windows paths.
            foreach(char c in path) if(c>127) throw new IOException("Bitmap path must be ASCII.");
            if(path.Length>195) throw new IOException("Bitmap path too long.");
            File.WriteAllText(Path.Combine(evidence,"raw-bmp-directory.txt"),path,new UTF8Encoding(false));
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
