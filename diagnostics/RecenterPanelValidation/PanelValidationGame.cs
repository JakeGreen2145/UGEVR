using System;
using UnityEngine;

public sealed class PanelValidationGame : MonoBehaviour
{
    public Material shaderReference;
    int mouse, submit, frames;
    static void CountEdge(bool edge, ref int counter)
    {
        if (edge) ++counter;
    }
    void Start()
    {
        int control = 0;
        CountEdge(false, ref control);
        CountEdge(true, ref control);
        CountEdge(false, ref control);
        Debug.Log("PANEL_COUNTER_CONTROL edges=" + control);
    }
    void Update()
    {
        ++frames;
        for (int i = 0; i < 3; i++) CountEdge(Input.GetMouseButtonDown(i), ref mouse);
        CountEdge(Input.GetButtonDown("Submit"), ref submit);
    }
    void OnApplicationQuit()
    {
        Debug.Log("PANEL_GAME frames=" + frames + " mouse=" + mouse + " submit=" + submit);
    }
}
