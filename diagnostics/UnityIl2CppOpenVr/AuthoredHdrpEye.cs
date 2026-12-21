using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

public sealed class AuthoredHdrpEye : MonoBehaviour, IAuthoredEyeSettings
{
    public string Pipeline { get { return "HDRP"; } }

    public void Configure(Camera camera, Color clear)
    {
        var data = camera.GetComponent<HDAdditionalCameraData>();
        if (data == null) data = camera.gameObject.AddComponent<HDAdditionalCameraData>();
        data.clearColorMode = HDAdditionalCameraData.ClearColorMode.Color;
        data.backgroundColorHDR = clear;
        data.antialiasing = HDAdditionalCameraData.AntialiasingMode.None;
        data.allowDynamicResolution = false;
        data.hasPersistentHistory = false;
        if (data.hasCustomRender) throw new System.InvalidOperationException("Unexpected HDRP custom renderer");
    }
}
