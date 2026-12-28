using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    internal static class HdrpCameraAccess
    {
        internal static Func<object, Camera> Bind(Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = hdCamType.GetField("camera", instAny);
            if (field != null && field.FieldType == typeof(Camera))
                return SrpReflection.TryBindFieldGetter<Camera>(field);

            var prop = hdCamType.GetProperty("camera", instAny);
            if (prop != null && prop.PropertyType == typeof(Camera))
            {
                try { return SrpReflection.BindGetter<Camera>(hdCamType, prop); }
                catch { return null; }
            }
            return null;
        }
    }
}
