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
    public class BoxCollider : Collider { }

    public class CapsuleCollider : Collider { }

    public class CharacterController : Collider
    {
        public CollisionFlags Move(Vector3 motion) => throw null;
    }

    public class Collider : Component
    {
        public Bounds bounds { get => throw null; }
        public Vector3 ClosestPoint(Vector3 position) => throw null;
        public bool enabled { get => throw null; set => throw null; }
        public bool isTrigger { get => throw null; set => throw null; }
    }

    public enum CollisionFlags { }

    public class MeshCollider : Collider
    {
        public bool convex { get => throw null; set => throw null; }
    }

    public static class Physics
    {
        public const int DefaultRaycastLayers = -5;
    }

    public struct PhysicsScene
    {
        public bool IsValid() => throw null;
        public int OverlapSphere(Vector3 position, float radius, Collider[] results, int layerMask, QueryTriggerInteraction queryTriggerInteraction) => throw null;
        public int Raycast(Vector3 origin, Vector3 direction, RaycastHit[] raycastHits, float maxDistance, int layerMask, QueryTriggerInteraction queryTriggerInteraction) => throw null;
    }

    public static class PhysicsSceneExtensions
    {
        public static PhysicsScene GetPhysicsScene(this Scene scene) => throw null;
    }

    public enum QueryTriggerInteraction
    {
        UseGlobal = 0,
        Ignore = 1,
        Collide = 2,
    }

    public struct RaycastHit
    {
        public Collider collider { get => throw null; }
        public float distance { get => throw null; set => throw null; }
    }

    public class Rigidbody : Component { }

    public class SphereCollider : Collider { }

}
