using System;
using UnityEngine;

public sealed class PanelValidationGame : MonoBehaviour
{
    public Material shaderReference;
    int mouse, submit, frames;
    void Update()
    {
        ++frames;
        for (int i = 0; i < 3; i++) if (Input.GetMouseButtonDown(i)) ++mouse;
        if (Input.GetButtonDown("Submit")) ++submit;
    }
    void OnApplicationQuit()
    {
        Debug.Log("PANEL_GAME frames=" + frames + " mouse=" + mouse + " submit=" + submit);
    }
}
