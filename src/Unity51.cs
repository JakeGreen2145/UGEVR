#if UGEVR_UNITY51
using System;
using UnityEngine.Rendering;

namespace UnityEngine
{
    // These interfaces belong to optional passes. Do not route arbitrary
    // callback pointers, timing events or command buffers through integer GL.
    internal static class Unity51
    {
        static NotSupportedException MissingCallback() =>
            new NotSupportedException("This pass requires targeted render callbacks in Unity 5.2.");

        extension(GL)
        {
            public static void IssuePluginEvent(IntPtr callback, int id) => throw MissingCallback();
        }

        public static void IssuePluginEvent(this CommandBuffer buffer, IntPtr callback, int id) =>
            throw MissingCallback();

        // 5.2 already refuses canvas ownership before any renderer edits.
        extension(CanvasRenderer renderer)
        {
            public int materialCount => throw SceneManagement.LegacyLevels.NoInventory();
            public int popMaterialCount => throw SceneManagement.LegacyLevels.NoInventory();
            public bool cull => throw SceneManagement.LegacyLevels.NoInventory();
            public bool hasRectClipping => throw SceneManagement.LegacyLevels.NoInventory();
            public bool hasPopInstruction => throw SceneManagement.LegacyLevels.NoInventory();
            public Material GetMaterial(int index) => throw SceneManagement.LegacyLevels.NoInventory();
            public Material GetPopMaterial(int index) => throw SceneManagement.LegacyLevels.NoInventory();
            public void EnableRectClipping(Rect rect) => throw SceneManagement.LegacyLevels.NoInventory();
            public void DisableRectClipping() => throw SceneManagement.LegacyLevels.NoInventory();
        }
    }
}
#endif
