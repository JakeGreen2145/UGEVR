using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr.Roomscale
{
    public enum HeadContactStatus { Unavailable, Clear, Near, Contact }

    public struct HeadContactReading
    {
        public HeadContactStatus Status { get; }
        public float Opacity { get; }

        internal HeadContactReading(HeadContactStatus status, float opacity = 0)
        {
            Status = status;
            Opacity = opacity;
        }
    }

    // Query a fresh composed head center independently of the body's owning phase.
    // This binding owns no view transforms, event input, camera or global render state.
    public sealed class HeadContact : IDisposable
    {
        readonly CharacterControllerRoomscale owner;
        readonly Collider[] hits = new Collider[64];
        readonly float contactRadius, proximityRadius;
        readonly int mask;
        ulong latestFrame;
        Scene latestScene;
        HeadContactReading latest;
        bool hasFrame, disposed;

        public HeadContact(CharacterControllerRoomscale owner, int blockingLayers,
            float contactRadius, float proximityRadius)
        {
            if (owner == null || !owner.LocalController) throw new ArgumentException("A live local lease is required.", nameof(owner));
            if (owner.Contact != null) throw new InvalidOperationException("The local lease already has a head probe.");
            if (!(contactRadius > 0 && proximityRadius > contactRadius && proximityRadius < float.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(proximityRadius));
            if (blockingLayers == 0) throw new ArgumentException("Select blocking layers explicitly.", nameof(blockingLayers));
            this.owner = owner;
            this.contactRadius = contactRadius;
            this.proximityRadius = proximityRadius;
            mask = blockingLayers;
            owner.Contact = this;
        }

        public HeadContactReading Sample(ulong frame, Scene scene, Vector3? worldHead)
        {
            if (disposed || (hasFrame && frame < latestFrame)) return default(HeadContactReading);
            // Invalidate any prior value before querying. A failed query cannot leave
            // the previous location's fade active, even within the same render frame.
            hasFrame = true;
            latestFrame = frame;
            latestScene = scene;
            latest = default(HeadContactReading);
            if (!OwnsScene(scene) || !worldHead.HasValue || !Finite(worldHead.Value)) return latest;

            Vector3 center = worldHead.Value;
            PhysicsScene physics = scene.GetPhysicsScene();
            if (!physics.IsValid()) return latest;
            int count = physics.OverlapSphere(center, proximityRadius, hits, mask, QueryTriggerInteraction.Ignore);
            try
            {
                if (count == hits.Length) return latest;
                float distance = proximityRadius;
                for (int i = 0; i < count; i++)
                {
                    Collider hit = hits[i];
                    if (!hit || hit.gameObject.scene != scene || hit.transform.IsChildOf(owner.LocalController.transform))
                        continue;
                    if (!(hit is BoxCollider || hit is SphereCollider || hit is CapsuleCollider
                        || (hit is MeshCollider mesh && mesh.convex)))
                        return latest;
                    float measured = (hit.ClosestPoint(center) - center).magnitude;
                    if (float.IsNaN(measured) || float.IsInfinity(measured)) return latest;
                    distance = Mathf.Min(distance, measured);
                }

                latest = distance <= contactRadius ? new HeadContactReading(HeadContactStatus.Contact, 1)
                    : distance < proximityRadius ? new HeadContactReading(HeadContactStatus.Near,
                        (proximityRadius - distance) / (proximityRadius - contactRadius))
                    : new HeadContactReading(HeadContactStatus.Clear);
                return latest;
            }
            finally { Array.Clear(hits, 0, count); }
        }

        public HeadContactReading Read(ulong frame, Scene scene)
        {
            if (!hasFrame || disposed) return default(HeadContactReading);
            if (!OwnsScene(latestScene)) Invalidate();
            return frame == latestFrame && scene == latestScene ? latest : default(HeadContactReading);
        }

        // Call before composing a replacement pose after a teleport/recenter. A
        // new sample at the same frame can immediately establish a fresh result.
        public void Invalidate() => latest = default(HeadContactReading);

        bool OwnsScene(Scene scene)
        {
            var local = owner.LocalController;
            return local && local.enabled && local.gameObject.activeInHierarchy
                && scene.IsValid() && scene.isLoaded && local.gameObject.scene == scene;
        }

        static bool Finite(Vector3 p) => Mathf.Abs(p.x) <= float.MaxValue
            && Mathf.Abs(p.y) <= float.MaxValue && Mathf.Abs(p.z) <= float.MaxValue;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Invalidate();
            owner.Contact = null;
        }
    }
}
