#if UGEVR_UNITY50
global using GraphicsDeviceType = Ugevr.LegacyGraphicsDeviceType;
using System;

namespace Ugevr
{
    internal enum LegacyGraphicsDeviceType { Unknown, Direct3D11, Direct3D12 }
}

namespace UnityEngine
{
    internal static class Unity50
    {
        // This is an early rejection check only. UgevrLegacyBegin must also
        // confirm a live ID3D11Device before we initialize OpenVR.
        extension(SystemInfo)
        {
            public static GraphicsDeviceType graphicsDeviceType => Classify(SystemInfo.graphicsDeviceVersion);
        }

        internal static GraphicsDeviceType Classify(string version)
        {
            const string prefix = "Direct3D 11.";
            if (version == null || !version.StartsWith(prefix, StringComparison.Ordinal))
                return GraphicsDeviceType.Unknown;
            int i = prefix.Length;
            while (i < version.Length && version[i] >= '0' && version[i] <= '9') ++i;
            return i > prefix.Length && (i == version.Length || version[i] == ' ')
                ? GraphicsDeviceType.Direct3D11 : GraphicsDeviceType.Unknown;
        }

        // The diagnostic staging texture is always RGB24 without mipmaps.
        internal static byte[] ReadRgb24(Texture2D image)
        {
            var pixels = image.GetPixels32();
            if (pixels == null || pixels.Length != checked(image.width * image.height))
                throw new InvalidOperationException("Incomplete eye readback.");
            var rgb = new byte[checked(pixels.Length * 3)];
            for (int i = 0; i < pixels.Length; ++i)
            {
                rgb[3 * i] = pixels[i].r;
                rgb[3 * i + 1] = pixels[i].g;
                rgb[3 * i + 2] = pixels[i].b;
            }
            return rgb;
        }
    }
}
#endif
