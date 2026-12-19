using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class LuaProbe : MonoBehaviour
{
    void Start()
    {
        int exit = 1;
        try
        {
            if (Type.GetType("Mono.Runtime") == null || !Application.isBatchMode ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                throw new InvalidOperationException("Expected headless Unity Mono");
            Debug.Log("LUA unity " + Application.unityVersion + " Mono x64 Null");
            LuaScenario.Run(Path.GetDirectoryName(Application.dataPath), s => Debug.Log("LUA " + s));
            exit = 0;
        }
        catch (Exception error) { Debug.LogException(error); }
        Debug.Log("LUA exit " + exit);
        Application.Quit(exit);
    }
}
