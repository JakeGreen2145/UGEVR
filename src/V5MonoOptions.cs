#if UGEVR_V5_MONO
using System;

namespace Ugevr
{
    internal static class V5MonoOptions
    {
        internal static void RequireRuntime(bool builtIn, bool d3d12, bool linear)
        {
            ExistingXr.RequireInactive();
            if (!builtIn || !d3d12 || !linear)
                throw new InvalidOperationException("V5 requires Built-in linear D3D12.");
        }

        internal static string Loader(string[] args, out bool resolve4x)
        {
            resolve4x = false;
            string path = null;
            for (int i = 1; i < args.Length; ++i)
            {
                if (!args[i].StartsWith("-ugevr", StringComparison.OrdinalIgnoreCase)) continue;
                resolve4x = String.Equals(args[i], "-ugevrOpenXRV5MSAA4x", StringComparison.OrdinalIgnoreCase);
                if (path != null || (!resolve4x && !String.Equals(args[i], "-ugevrOpenXRV5", StringComparison.OrdinalIgnoreCase)) ||
                    ++i == args.Length || !OpenXRStartup.ValidPath(args[i]))
                    throw new ArgumentException("Use -ugevrOpenXRV5 or -ugevrOpenXRV5MSAA4x once with an absolute local openxr_loader.dll path.");
                path = args[i];
            }
            return path;
        }
    }
}
#endif
