#if !UGEVR_NO_PHYSICS
using System;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

public partial class Injector
{
    // Unity 2017 has colliders but no PhysicsScene. Do not JIT the scene
    // query path there, so tracked aim and held models remain available.
    static readonly bool worldPhysicsAvailable =
        typeof(Collider).Assembly.GetType("UnityEngine.PhysicsScene") != null;
    UniversalWorldInteraction interactions;
    int interactionFrame = -1;
    readonly LineRenderer[] motionMarkers = new LineRenderer[4];
    Material motionMarkerMaterial;
    bool worldInteractionFault;

    void ClearWorldInteraction()
    {
        if (interactionFrame < 0) return;
        interactionFrame = -1;
        interactions.Clear();
        foreach (var line in motionMarkers)
            if (line) line.enabled = false;
    }

    void ReleaseMotionMarkers()
    {
        foreach (var line in motionMarkers)
            if (line) Destroy(line.gameObject);
        if (motionMarkerMaterial) Destroy(motionMarkerMaterial);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void UpdateWorldInteraction(Camera camera, NativeInputRuntimeHost host, RigidPose anchor,
        TrackingOrigin calibration, float scale, bool tilt)
    {
        if (worldInteractionFault || interactionFrame == motionFrame) return;
        try
        {
            UpdateSceneContact(camera, host, anchor, calibration, scale, tilt);
        }
        catch (Exception error)
        {
            worldInteractionFault = true;
            ClearWorldInteraction();
            Logger.LogWarning("World contact disabled for this session. " + error.Message);
        }
    }

    // Unity 2017 lacks PhysicsScene. Keep it out of the component's method
    // signatures and JIT this optional code inside the fault boundary above.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void UpdateSceneContact(Camera camera, NativeInputRuntimeHost host, RigidPose anchor,
        TrackingOrigin calibration, float scale, bool tilt)
    {
        var scene = camera.gameObject.scene.GetPhysicsScene();
        if (!scene.IsValid()) { ClearWorldInteraction(); return; }
        if (interactions == null) interactions = new UniversalWorldInteraction();
        interactionFrame = motionFrame;
        foreach (var line in motionMarkers)
            if (line) line.enabled = false;
        var controller = camera.GetComponentInParent<CharacterController>();
        var body = controller ? controller.transform : null;
        if (motion.VisibleSurfaceSnapping)
        {
            var ray = new Ray(Vector(motionAim.Position), Vector(motionAim.Rotation.Rotate(new Position(0, 0, 1))));
            var hit = interactions.Aim(scene, camera, body, ray, Math.Min(camera.farClipPlane, 30 * scale), motionTime);
            if (hit.Target)
            {
                var end = hit.Point - ray.direction * (.002f * scale);
                Marker(camera, 0, ray.origin, end, .001f * scale);
                Dot(camera, 1, end, .009f * scale);
            }
        }
        if (!motion.HandBumpInteraction) return;
        for (int index = 0; index < 2; index++)
        {
            // The first click may have opened a menu or destroyed the camera.
            if (index != 0 && (!hasMotionAim || !camera || !MotionFocused || host != nativeInputHost || !host.Motion.Admitted))
                break;
            bool left = index == 0 ? motion.Left : !motion.Left;
            var hand = left ? interactions.Left : interactions.Right;
            var state = left ? host.Motion.Hands.Left : host.Motion.Hands.Right;
            var pose = left ? host.LastSixDofSnapshot.LeftHand : host.LastSixDofSnapshot.RightHand;
            if (state.Connected == 0 || !pose.IsTracked || !pose.PoseValid)
            {
                hand.Reset();
                continue;
            }
            var world = TrackingMath.ComposeEye(anchor, MotionInput.Pose(pose), MotionView.Center, calibration, scale, tilt);
            var hit = interactions.Touch(scene, camera, body, Vector(world.Position), .045f * scale, motionTime, hand.Hover);
            if (hit.Target) Dot(camera, left ? 2 : 3, hit.Point, .016f * scale);
            hand.Process(hit, host, left, motionTime);
        }
    }

    void Dot(Camera camera, int index, Vector3 point, float size)
    {
        var half = camera.transform.right * (.5f * size);
        Marker(camera, index, point - half, point + half, size);
    }

    void Marker(Camera camera, int index, Vector3 start, Vector3 end, float width)
    {
        var line = motionMarkers[index];
        if (!line)
        {
            if (!motionMarkerMaterial)
            {
                var shader = Shader.Find("Hidden/Internal-Colored");
                if (!shader || !shader.isSupported) return;
                motionMarkerMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            var obj = new GameObject("UGEVR motion pointer") { hideFlags = HideFlags.HideAndDontSave };
            obj.transform.SetParent(transform, false);
            line = motionMarkers[index] = obj.AddComponent<LineRenderer>();
            line.sharedMaterial = motionMarkerMaterial;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            var color = index < 2 ? new Color(.3f, .88f, 1f, index == 0 ? .35f : 1f)
                : new Color(1f, .65f, .2f);
            LineStyle.Color(line, color);
        }
        for (int layer = 0; layer < 32; ++layer)
            if ((camera.cullingMask & (1 << layer)) != 0) { line.gameObject.layer = layer; break; }
        LineStyle.Width(line, width);
        line.SetPosition(0, start);
        line.SetPosition(1, end);
        line.enabled = true;
    }
}
#endif
