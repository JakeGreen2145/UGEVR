using UnityEngine;

public sealed class DepthFixtureEffect : MonoBehaviour
{
    internal int Calls;

    void OnRenderImage(RenderTexture source, RenderTexture destination)
    {
        ++Calls;
        Graphics.Blit(source, destination);
    }
}
