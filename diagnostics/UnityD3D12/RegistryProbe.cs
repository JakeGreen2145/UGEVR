using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class RegistryProbe : MonoBehaviour
{
    [DllImport("UgevrRegistry", CallingConvention = CallingConvention.Cdecl)]
    static extern int UgevrRegistryMask();

    void Start()
    {
        try
        {
            if (Application.isEditor || Application.platform != RuntimePlatform.WindowsPlayer ||
                IntPtr.Size != 8 || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                throw new InvalidOperationException("Expected Windows x64 D3D12 player");
            int mask = UgevrRegistryMask();
            if (mask < 0 || mask > 7) throw new InvalidOperationException("Registry refusal " + mask);
            Debug.Log("UGEVR_REGISTRY unity=" + Application.unityVersion + " renderer=D3D12 v5=" +
                (mask & 1) + " v6=" + ((mask >> 1) & 1) + " v7=" + ((mask >> 2) & 1) +
                " queue=unobserved states=unobserved submit=no");
            Application.Quit(0);
        }
        catch (Exception e)
        {
            Debug.LogError("UGEVR_REGISTRY failed=" + e);
            Application.Quit(1);
        }
    }
}
