using System;

#if !CONTROLLED_PANEL
namespace Ugevr
{
    internal sealed class PoseCommands
    {
        public bool HasShortcut { get; private set; }
        public void RequestShortcut(double now, bool keyboard, bool eligible) { HasShortcut = eligible; }
    }
}

#endif

namespace UnityEngine
{
    public enum TextureFormat { RGBA32 }
    public enum TextureWrapMode { Repeat, Clamp }
    public enum FilterMode { Point, Bilinear }
    public readonly record struct Color32(byte r, byte g, byte b, byte a);
    public class Object
    {
        public string name;
        public bool destroyed;
        public static implicit operator bool(Object value) { return value != null && !value.destroyed; }
        public static void Destroy(Object value)
        {
            if (!value) throw new Exception("double destruction");
            value.destroyed = true;
        }
    }

    public class Texture2D : Object
    {
        public TextureWrapMode wrapMode;
        public FilterMode filterMode;
        public int uploads;
        public bool fail;
        public Color32[] buffer;
        public readonly Color32[] visible;
        public Texture2D(int w, int h, TextureFormat format, bool mip)
        {
            if ((w, h) is not ((600, 200) or (1200, 900)) || mip) throw new Exception("texture dimensions");
            visible = new Color32[w * h];
        }
        public void SetPixels32(Color32[] data)
        {
            if (buffer != null && buffer != data) throw new Exception("allocated new buffer");
            buffer = data;
        }
        public void Apply(bool mip, bool discard)
        {
            ++uploads;
            if (mip || discard || destroyed) throw new Exception("invalid upload");
            if (fail) throw new InvalidOperationException("synthetic upload failure");
            buffer.CopyTo(visible, 0);
        }
    }
}
