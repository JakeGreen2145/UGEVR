#if UGEVR_V5_MONO
using System;
using System.Globalization;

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

        internal static string Loader(string[] args, out bool resolve4x, out int scaleMilli)
        {
            const string option = "-ugevrV5EyeScale=";
            resolve4x = false;
            scaleMilli = 0;
            string path = null;
            for (int i = 1; i < args.Length; ++i)
            {
                if (!args[i].StartsWith("-ugevr", StringComparison.OrdinalIgnoreCase)) continue;
                if (args[i].StartsWith(option, StringComparison.OrdinalIgnoreCase))
                {
                    string value = args[i].Substring(option.Length);
                    decimal scale;
                    if (scaleMilli != 0 || value.Length > 5 || value.Length == 0 ||
                        (value.Length > 1 && (value[1] != '.' || value.Length == 2)) ||
                        !Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out scale) ||
                        scale < .25m || scale > 2m)
                        throw new ArgumentException("Use -ugevrV5EyeScale=0.25 through 2 once, with up to three decimal places.");
                    scaleMilli = (int)(scale * 1000m);
                    continue;
                }
                resolve4x = String.Equals(args[i], "-ugevrOpenXRV5MSAA4x", StringComparison.OrdinalIgnoreCase);
                if (path != null || (!resolve4x && !String.Equals(args[i], "-ugevrOpenXRV5", StringComparison.OrdinalIgnoreCase)) ||
                    ++i == args.Length || !OpenXRStartup.ValidPath(args[i]))
                    throw new ArgumentException("Use -ugevrOpenXRV5 or -ugevrOpenXRV5MSAA4x once with an absolute local openxr_loader.dll path.");
                path = args[i];
            }
            if (scaleMilli != 0 && path == null) throw new ArgumentException("V5 eye scale requires a V5 loader.");
            if (scaleMilli == 0) scaleMilli = 1000;
            return path;
        }
    }
}
#endif
