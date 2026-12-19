using System;
using System.IO;

namespace Ugevr
{
    internal static class OpenXRStartup
    {
        // A malformed opt-in is fatal for this startup. Never fall through to OpenVR.
        internal static string Loader(string[] args)
        {
            const string option = "-ugevrOpenXR";
            string path = null;
            for (int i = 1; i < args.Length; ++i)
            {
                if (!args[i].StartsWith(option, StringComparison.OrdinalIgnoreCase)) continue;
                if (path != null || !String.Equals(args[i], option, StringComparison.OrdinalIgnoreCase) ||
                    ++i >= args.Length || !ValidPath(args[i]))
                    throw new ArgumentException("Expected one -ugevrOpenXR followed by an absolute local openxr_loader.dll path.");
                path = args[i];
            }
#if UGEVR_OPENXR_DEPTH
            if (DepthCorrespondence.Parse(args) != null && path == null)
                throw new ArgumentException("The metric depth check requires standalone D3D11 -ugevrOpenXR.");
#endif
            return path;
        }

        internal static bool ValidPath(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length > 3 && path[1] == ':' &&
                path[2] == '\\' && Path.GetFullPath(path) == path &&
                String.Equals(Path.GetFileName(path), "openxr_loader.dll", StringComparison.OrdinalIgnoreCase);
        }
    }
}
