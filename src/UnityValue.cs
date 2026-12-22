using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    // Unity 2017 exposes only Equals(object) on these structs, causing
    // EqualityComparer<T>.Default to box both operands on every call.
    // Direct float.Equals field comparisons match exact struct equality
    // (avoiding Unity's approximate ==) with zero boxing on Unity 2017+.
    internal static class UnityValue
    {
        internal static bool Same(Vector3 left, Vector3 right)
        {
            return left.x.Equals(right.x) && left.y.Equals(right.y) && left.z.Equals(right.z);
        }

        internal static bool Same(Quaternion left, Quaternion right)
        {
            return left.x.Equals(right.x) && left.y.Equals(right.y) &&
                   left.z.Equals(right.z) && left.w.Equals(right.w);
        }

        internal static bool Same(Rect left, Rect right)
        {
            return left.x.Equals(right.x) && left.y.Equals(right.y) &&
                   left.width.Equals(right.width) && left.height.Equals(right.height);
        }

        internal static bool Same(Color left, Color right)
        {
            return left.r.Equals(right.r) && left.g.Equals(right.g) &&
                   left.b.Equals(right.b) && left.a.Equals(right.a);
        }

#if NET35
        internal static bool Same(Vector4 left, Vector4 right)
        {
            return left.x.Equals(right.x) && left.y.Equals(right.y) &&
                   left.z.Equals(right.z) && left.w.Equals(right.w);
        }

        internal static bool Same(Matrix4x4 left, Matrix4x4 right)
        {
            return left.m00.Equals(right.m00) && left.m01.Equals(right.m01) &&
                   left.m02.Equals(right.m02) && left.m03.Equals(right.m03) &&
                   left.m10.Equals(right.m10) && left.m11.Equals(right.m11) &&
                   left.m12.Equals(right.m12) && left.m13.Equals(right.m13) &&
                   left.m20.Equals(right.m20) && left.m21.Equals(right.m21) &&
                   left.m22.Equals(right.m22) && left.m23.Equals(right.m23) &&
                   left.m30.Equals(right.m30) && left.m31.Equals(right.m31) &&
                   left.m32.Equals(right.m32) && left.m33.Equals(right.m33);
        }

        internal static bool ExactFiniteMatrixEqual(Matrix4x4 left, Matrix4x4 right)
        {
            return left.m00 == right.m00 && left.m01 == right.m01 &&
                   left.m02 == right.m02 && left.m03 == right.m03 &&
                   left.m10 == right.m10 && left.m11 == right.m11 &&
                   left.m12 == right.m12 && left.m13 == right.m13 &&
                   left.m20 == right.m20 && left.m21 == right.m21 &&
                   left.m22 == right.m22 && left.m23 == right.m23 &&
                   left.m30 == right.m30 && left.m31 == right.m31 &&
                   left.m32 == right.m32 && left.m33 == right.m33;
        }
#else
        internal static bool ExactFiniteMatrixEqual(Matrix4x4 left, Matrix4x4 right)
        {
            for (int i = 0; i < 16; ++i)
                if (left[i] != right[i]) return false;
            return true;
        }
#endif

        internal static bool Same<T>(T left, T right) where T : struct
        {
            return EqualityComparer<T>.Default.Equals(left, right);
        }
    }
}
