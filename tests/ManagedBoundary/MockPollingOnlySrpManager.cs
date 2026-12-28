using System;
using UnityEngine;

static class MockPollingOnlySrpManager
{
    public struct Context { }
    public static event Action<Context, Camera> beginCameraRendering;
    public static event Action<Context, Camera> endCameraRendering;
    public static bool HasSubscribers => beginCameraRendering != null || endCameraRendering != null;
    public static void FireCameraBegin(Camera cam) => beginCameraRendering?.Invoke(default(Context), cam);
    public static void FireCameraEnd(Camera cam) => endCameraRendering?.Invoke(default(Context), cam);
}
