// SPDX-License-Identifier: MIT
// Compile-time Unity API declarations used by UnityVRInjector.
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public enum AdditionalCanvasShaderChannels { }

    public sealed class Canvas : Behaviour
    {
        public static void ForceUpdateCanvases() => throw null;
        public AdditionalCanvasShaderChannels additionalShaderChannels { get => throw null; set => throw null; }
        public bool isRootCanvas { get => throw null; }
        public bool overridePixelPerfect { get => throw null; set => throw null; }
        public bool overrideSorting { get => throw null; set => throw null; }
        public bool pixelPerfect { get => throw null; set => throw null; }
        public Rect pixelRect { get => throw null; }
        public float planeDistance { get => throw null; set => throw null; }
        public float referencePixelsPerUnit { get => throw null; set => throw null; }
        public RenderMode renderMode { get => throw null; set => throw null; }
        public Canvas rootCanvas { get => throw null; }
        public float scaleFactor { get => throw null; set => throw null; }
        public int sortingLayerID { get => throw null; set => throw null; }
        public int sortingOrder { get => throw null; set => throw null; }
        public int targetDisplay { get => throw null; set => throw null; }
        public Camera worldCamera { get => throw null; set => throw null; }
    }

    public sealed class CanvasGroup : Behaviour
    {
        public float alpha { get => throw null; set => throw null; }
        public bool ignoreParentGroups { get => throw null; set => throw null; }
    }

    public sealed class CanvasRenderer : Component
    {
        public void DisableRectClipping() => throw null;
        public void EnableRectClipping(Rect rect) => throw null;
        public float GetAlpha() => throw null;
        public Color GetColor() => throw null;
        public Material GetMaterial(int index) => throw null;
        public Material GetPopMaterial(int index) => throw null;
        public bool cull { get => throw null; set => throw null; }
        public bool hasPopInstruction { get => throw null; set => throw null; }
        public bool hasRectClipping { get => throw null; }
        public int materialCount { get => throw null; set => throw null; }
        public int popMaterialCount { get => throw null; set => throw null; }
    }

    public enum RenderMode
    {
        ScreenSpaceCamera = 1,
        ScreenSpaceOverlay = 0,
        WorldSpace = 2,
    }

}
