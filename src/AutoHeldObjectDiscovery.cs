using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ugevr
{
    // Only consider intact branches attached directly to this camera. Moving
    // the branch keeps the arms, muzzle and animated descendants together.
    internal sealed class AutoHeldObjectDiscovery
    {
        Camera owner;
        Transform root;
        Renderer visual;
        double nextScan, lastPose;
        RigidPose filtered, offset;
        readonly List<Renderer> draws = new List<Renderer>(16);
#if !UGEVR_NO_ANIMATION
        readonly List<Animator> animators = new List<Animator>(4);
        readonly AnimatorCullingMode[] modes = new AnimatorCullingMode[8];
        int ownedModes;
#endif

        internal static bool Allowed(MotionSettings settings, bool adapterTarget, bool authoring)
        {
            return settings.AutoHeldAttachment && settings.Aim != "off" && settings.AimTarget == "adapter" &&
                !adapterTarget && !authoring;
        }

        internal void Release()
        {
#if !UGEVR_NO_ANIMATION
            for (int i = 0; i < ownedModes; ++i)
                if (animators[i] && animators[i].cullingMode == AnimatorCullingMode.AlwaysAnimate)
                    animators[i].cullingMode = modes[i];
            ownedModes = 0;
            animators.Clear();
#endif
            owner = null;
            root = null;
            visual = null;
            nextScan = lastPose = 0;
        }

        static bool Excluded(string name)
        {
            return !string.IsNullOrEmpty(name) && (name.IndexOf("sky", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("hud", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("fullbody", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("full body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.Equals("UI", StringComparison.OrdinalIgnoreCase));
        }

        static bool Excluded(GameObject item)
        {
            return item.layer == 5 || Excluded(item.name) || Excluded(LayerMask.LayerToName(item.layer));
        }

        float Score(Camera camera, Transform branch, float scale, out Renderer selected)
        {
            selected = null;
            if (!branch.gameObject.activeInHierarchy || branch is RectTransform || Excluded(branch.gameObject) ||
                branch.GetComponentInChildren<Camera>(true) || branch.GetComponentInChildren<Canvas>(true)) return 0;
#if !UGEVR_NO_PHYSICS
            if (branch.GetComponentInChildren<Rigidbody>(true) || branch.GetComponentInChildren<CharacterController>(true)) return 0;
#endif
#if !UGEVR_NO_ANIMATION
            branch.GetComponentsInChildren(true, animators);
            if (animators.Count > modes.Length) return 0;
            foreach (var animator in animators)
                if (animator.isHuman || animator.applyRootMotion) return 0;
#endif
            branch.GetComponentsInChildren(false, draws);
            if (draws.Count > 48) return 0;
            float best = 0;
            foreach (var draw in draws)
            {
                if (!(draw is MeshRenderer || draw is SkinnedMeshRenderer) ||
                    !VisibleSurfaceResolver.Visible(draw, camera.cullingMask)) continue;
                if (Excluded(draw.gameObject)) return 0;
                int depth = 0;
                for (var node = draw.gameObject.transform; node != branch; node = node.parent)
                    if (!node || ++depth > 10) return 0;
                var bounds = draw.bounds;
                var size = bounds.size;
                float extent = Math.Max(size.x, Math.Max(size.y, size.z)) / scale;
                if (extent > 1.3f || size.y > 1.05f * scale) return 0;
                var view = camera.WorldToViewportPoint(bounds.center);
                if (extent < .06f || view.z < .08f * scale || view.z > 1.25f * scale ||
                    view.x < 0 || view.x > 1 || view.y < 0 || view.y > 1) continue;
                float score = Math.Min(.6f, extent) / (1 + .1f * depth + Math.Abs(.45f - view.z / scale));
                if (score > best) { best = score; selected = draw; }
            }
            return best;
        }

        internal Transform Select(Camera camera, bool allowed, float scale, double now)
        {
            if (!allowed || !camera || camera.orthographic || !(scale > 0))
            {
                Release();
                return null;
            }
            if (owner != camera) Release();
            if (!ReferenceEquals(root, null) &&
                (!root || root.parent != camera.transform || !VisibleSurfaceResolver.Visible(visual, camera.cullingMask)
                    || !visual.gameObject.transform.IsChildOf(root)))
            {
                // Give the mount a frame to restore the local baseline before
                // scoring a replacement mesh under this same branch.
                Release();
                return null;
            }
            if (root || now < nextScan) return root;

            owner = camera;
            nextScan = now + .75;
            float best = 0;
            var eye = camera.transform;
            for (int i = 0; i < Math.Min(32, eye.childCount); ++i)
            {
                var branch = eye.GetChild(i);
                Renderer candidate;
                float score = Score(camera, branch, scale, out candidate);
                if (score <= best) continue;
                root = branch;
                visual = candidate;
                best = score;
            }
            draws.Clear();
#if !UGEVR_NO_ANIMATION
            animators.Clear();
#endif
            if (!root) return null;
            // A pivot at the eye is common. Place the centre just beyond the
            // grip, retaining the model's orientation relative to the camera.
            var delta = root.position - visual.bounds.center;
            var local = Quaternion.Inverse(eye.rotation) * delta;
            var q = root.localRotation;
            offset = new RigidPose(new Position(local.x, local.y, local.z + .12 * scale),
                new Orientation(q.x, q.y, q.z, q.w));
#if !UGEVR_NO_ANIMATION
            root.GetComponentsInChildren(true, animators);
            for (int i = 0; i < animators.Count; ++i)
            {
                modes[i] = animators[i].cullingMode;
                ownedModes = i + 1;
                animators[i].cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
#endif
            return root;
        }

        internal RigidPose Follow(RigidPose aim, double now)
        {
            // Filter once per input sample. Both stereo eyes reuse this pose.
            if (lastPose > 0 && now - lastPose < .1)
            {
                double weight = 1 - Math.Exp(-Math.Max(0, now - lastPose) * 90);
                aim.Position = filtered.Position + (aim.Position - filtered.Position) * weight;
                var a = filtered.Rotation;
                var b = aim.Rotation;
                var q = Quaternion.Slerp(new Quaternion((float)a.X, (float)a.Y, (float)a.Z, (float)a.W),
                    new Quaternion((float)b.X, (float)b.Y, (float)b.Z, (float)b.W), (float)weight);
                aim.Rotation = new Orientation(q.x, q.y, q.z, q.w);
            }
            filtered = aim;
            lastPose = now;
            return new RigidPose(aim.Position + aim.Rotation.Rotate(offset.Position), aim.Rotation * offset.Rotation);
        }
    }
}
