using UnityEngine;

// Independent desktop regression check. No loader, plugin or XR references.
public sealed class DesktopCheck : MonoBehaviour
{
    public Transform square;
    Camera view;
    Matrix4x4 projection, world, culling;
    int frames;

    void Start()
    {
        view = Camera.main;
        projection = view.projectionMatrix;
        world = view.worldToCameraMatrix;
        culling = view.cullingMatrix;
        Debug.Log("CHART start " + Application.unityVersion + " " + QualitySettings.activeColorSpace +
                  " " + SystemInfo.graphicsDeviceType);
    }

    void Update()
    {
        if (!view || !view.enabled || Camera.main != view || view.targetTexture ||
            !view.transform.position.Equals(Vector3.zero) || !view.transform.rotation.Equals(Quaternion.identity) ||
            !view.projectionMatrix.Equals(projection) || !view.worldToCameraMatrix.Equals(world) ||
            !view.cullingMatrix.Equals(culling) || !square.position.Equals(new Vector3(0, 0, .4f)))
        {
            Debug.LogError("CHART changed " + Time.frameCount);
            Application.Quit(1);
            return;
        }
        if (++frames == 480)
        {
            Debug.Log("CHART unchanged=480");
            Application.Quit(0);
        }
    }
}
