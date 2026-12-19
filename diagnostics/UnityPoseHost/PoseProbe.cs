using System;
using System.IO;
using UnityEngine;

public sealed class PoseProbe : MonoBehaviour
{
    void Start()
    {
        int exit = 1;
        try
        {
            Debug.Log("POSE unity " + Application.unityVersion);
            PoseScenario.Run(Path.GetDirectoryName(Application.dataPath), s => Debug.Log("POSE " + s));
            exit = 0;
        }
        catch (Exception error) { Debug.LogException(error); }
        Debug.Log("POSE exit " + exit);
        Application.Quit(exit);
    }
}
