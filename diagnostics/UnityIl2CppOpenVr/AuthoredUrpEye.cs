using UnityEngine;
using UnityEngine.Rendering.Universal;

public sealed class AuthoredUrpEye : MonoBehaviour, IAuthoredEyeSettings
{
    public string Pipeline { get { return "URP"; } }

    public void Configure(Camera camera, Color clear)
    {
        var data = camera.GetComponent<UniversalAdditionalCameraData>();
        if (data == null) data = camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
        data.renderType = CameraRenderType.Base;
        data.renderPostProcessing = false;
        if (data.cameraStack != null && data.cameraStack.Count != 0)
            throw new System.InvalidOperationException("Unexpected URP overlay camera");
    }
}
