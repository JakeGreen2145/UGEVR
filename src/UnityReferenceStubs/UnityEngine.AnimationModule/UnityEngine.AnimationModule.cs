// SPDX-License-Identifier: MIT
// Compile-time Unity API declarations used by UnityVRInjector.
namespace UnityEngine
{
    public enum AnimatorCullingMode
    {
        AlwaysAnimate = 0,
        CullUpdateTransforms = 1,
        CullCompletely = 2,
    }

    public class Animator : Behaviour
    {
        public bool applyRootMotion { get => throw null; set => throw null; }
        public AnimatorCullingMode cullingMode { get => throw null; set => throw null; }
        public bool isHuman { get => throw null; }
    }
}
