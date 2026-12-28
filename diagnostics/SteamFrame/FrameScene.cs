using UnityEngine;

// Non-XR Mono player. All tracking and stereo must come from the deployed injector.
public sealed class FrameScene : MonoBehaviour
{
    void Start()
    {
        Application.runInBackground = true;
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.transform.SetParent(transform, false);
        cube.transform.localPosition = new Vector3(0, 0, 3);
        Debug.Log("FrameScene started " + SystemInfo.graphicsDeviceType);
    }

    void Update()
    {
        transform.Rotate(0, Time.deltaTime * 30, 0);
        if (Time.realtimeSinceStartup > 25) Application.Quit();
    }
}
