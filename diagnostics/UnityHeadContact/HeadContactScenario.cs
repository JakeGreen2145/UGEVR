using System;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using Ugevr;
using Ugevr.Roomscale;

public sealed class HeadContactScenario : MonoBehaviour
{
    [Serializable]
    sealed class Receipt
    {
        public string step, status;
        public float opacity;
        public Vector3 head, local, other;
    }

    string output;
    Transform local, other;
    Vector3 head;

    void Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-ugevr-head-contact-receipt");
        if (index < 0) return;
        try
        {
            output = args[index + 1];
            using (File.Open(output, FileMode.CreateNew)) { }
            Run();
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
    }

    void Run()
    {
        local = new GameObject("Local").transform;
        local.position = new Vector3(0, 1, 0);
        var controller = local.gameObject.AddComponent<CharacterController>();
        other = new GameObject("Other").transform;
        other.position = new Vector3(12, 1, 0);
        other.gameObject.AddComponent<CharacterController>();
        Scene scene = local.gameObject.scene;
        Scene replacement = SceneManager.CreateScene("Replacement", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
        Box("Overhead obstruction", new Vector3(1.5f, 2.8f, 0));
        Box("Owned proxy", new Vector3(0, 2.8f, 0)).transform.SetParent(local, true);
        Box("Trigger", new Vector3(0, 2.8f, 0)).isTrigger = true;
        for (int i = 0; i < 64; i++) Box("Dense query", new Vector3(5, 2.8f, 0));
        Physics.SyncTransforms();

        using (var owner = new CharacterControllerRoomscale(controller))
        {
            var origin = new TrackingOrigin();
            var rotation = Orientation.Identity;
            var identity = new RigidPose(default(Position), rotation);
            Vector3 View(double x, double y)
            {
                Position composed = TrackingMath.ComposeEye(
                    new RigidPose(new Position(local.position.x, local.position.y, 0), rotation),
                    new RigidPose(new Position(x, y, 0), rotation), identity, origin, 1, false).Position;
                return new Vector3((float)composed.X, (float)composed.Y, (float)composed.Z);
            }
            head = View(0, 1.8);
            Record("opt-out", default(HeadContactReading));
            using (var contact = new HeadContact(owner, 1, .1f, .5f))
            {
                try
                {
                    using (new HeadContact(owner, 1, .1f, .5f)) { }
                    throw new Exception("Duplicate head probe acquired");
                }
                catch (InvalidOperationException) { }

                void Sample(string step, ulong frame, double x, double y)
                {
                    head = View(x, y);
                    contact.Sample(frame, scene, head);
                    Record(step, contact.Read(frame, scene));
                }

                Sample("owned-and-trigger-excluded", 0, 0, 1.8);
                Sample("near", 1, .7, 1.8);
                Sample("surface-contact", 2, .95, 1.8);
                Sample("penetration", 3, 1.2, 1.8);
                Record("stale-frame", contact.Read(4, scene));
                Record("wrong-scene", contact.Read(3, replacement));
                contact.Sample(2, scene, View(0, 1.8));
                Record("older-sample-ignored", contact.Read(3, scene));
                Sample("duck-clear", 4, 1.2, .6);
                Sample("vertical-return", 5, 1.2, 1.8);
                contact.Sample(6, scene, null);
                Record("tracking-loss", contact.Read(6, scene));
                Sample("reacquire", 7, 1.2, 1.8);
                contact.Invalidate();
                Record("teleport-invalidated", contact.Read(7, scene));
                Sample("teleport-resample", 7, 0, 1.8);
                Sample("saturation", 8, 5, 1.8);
                Sample("before-scene-transfer", 9, 1.2, 1.8);
                SceneManager.MoveGameObjectToScene(local.gameObject, replacement);
                Record("old-scene-after-transfer", contact.Read(9, scene));
                scene = replacement;
                Sample("new-scene-clear", 10, 1.2, 1.8);
                SceneManager.MoveGameObjectToScene(local.gameObject, other.gameObject.scene);
                Physics.SyncTransforms();
                scene = local.gameObject.scene;
                Sample("before-disable", 11, 1.2, 1.8);
                owner.Dispose();
                Record("owner-disabled", contact.Read(11, scene));
            }
        }
    }

    static BoxCollider Box(string name, Vector3 position)
    {
        var box = new GameObject(name);
        box.transform.position = position;
        return box.AddComponent<BoxCollider>();
    }

    void Record(string step, HeadContactReading reading)
    {
        File.AppendAllText(output, JsonUtility.ToJson(new Receipt
        {
            step = step, status = reading.Status.ToString(), opacity = reading.Opacity,
            head = head, local = local.position, other = other.position
        }) + Environment.NewLine);
    }
}
