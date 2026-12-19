using System;

namespace UnityEngine;

// This assembly is inspected as bytes only.
public enum RenderTextureFormat { ARGB32 }
public enum RenderTextureReadWrite { Linear }
public enum HideFlags { None }

public abstract class Camera
{
    public abstract RenderTexture targetTexture { get; }
    public void set_targetTexture(object unrelated) { }
}

public class RenderTexture
{
    static RenderTexture() => System.IO.File.WriteAllText("unexpected-execution", "ran");
    public RenderTexture(int width, int height, int depth, RenderTextureFormat format) { }
    public RenderTexture(int width, int height, int depth, RenderTextureFormat format, RenderTextureReadWrite read)
        => throw new NotSupportedException();
    public bool Create() => true;
    public bool IsCreated() => throw new NotImplementedException();
    public static void Release() { } // Wrong calling convention.
    public static RenderTexture active { get; private set; }
    public void set_antiAliasing(bool value) { } // Wrong argument type.
}

public class Object
{
    public HideFlags hideFlags { set { } }
    public static void Destroy(Object value)
    {
        if (value == null) throw new ArgumentNullException();
    }
}
