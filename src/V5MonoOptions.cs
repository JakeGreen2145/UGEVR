#if UGEVR_V5_MONO
using System;

namespace Ugevr
{
    internal static class V5MonoOptions
    {
        internal static string Loader(string[] args)
        {
            string path = null;
            for (int i = 1; i < args.Length; ++i)
            {
                if (!args[i].StartsWith("-ugevr", StringComparison.OrdinalIgnoreCase)) continue;
                if (path != null || !String.Equals(args[i], "-ugevrOpenXRV5", StringComparison.OrdinalIgnoreCase) ||
                    ++i == args.Length || !OpenXRStartup.ValidPath(args[i]))
                    throw new ArgumentException("Use only -ugevrOpenXRV5 followed by one absolute local openxr_loader.dll path.");
                path = args[i];
            }
            return path;
        }
    }
}
#endif
