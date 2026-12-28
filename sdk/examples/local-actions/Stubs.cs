// Only the engine and route entry are stand-ins. The binding,
// acceptance, cancellation, SDK publisher and both adapters are production sources.
using System;
using Ugevr;

namespace UnityEngine
{
    public class DisallowMultipleComponent : Attribute {}
    public class MonoBehaviour
    {
        public object gameObject = new object();
        public bool isActiveAndEnabled = true;
    }
    public static class Application { public static bool isFocused = true; }
    public static class Time { public static int frameCount = 10; }
}

public class Injector
{
    internal readonly OpenXRLocalDelivery Delivery = new OpenXRLocalDelivery();
    internal OpenXRLocalDelivery RequireLocalActionRoute() { return Delivery; }
    internal bool HasLocalActionOwner() { return true; }
    internal int LocalMenuReleasedFrame { get { return -1; } }
    internal int LocalMenuGeneration { get { return 1; } }
}
