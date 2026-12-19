using System;
using System.Collections;
using UGEVR.Tracking;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    // Explicit test entry point. Keep this driver and its private host in
    // the original scene while the two additive scenes come and go.
    public sealed class RigProbe : MonoBehaviour
    {
        bool started;

        static Transform Child(GameObject root, string name)
        {
            var child = new GameObject(name);
            SceneManager.MoveGameObjectToScene(child, root.scene);
            child.transform.SetParent(root.transform, false);
            return child.transform;
        }

        static RigChecks Create(CooperativeRigHost host, Scene scene, Action<string> log,
            out AuthoredRig rig, out Transform right)
        {
            var root = new GameObject("Authored targets");
            SceneManager.MoveGameObjectToScene(root, scene);
            rig = root.AddComponent<AuthoredRig>();
            right = Child(root, "Right");
            return new RigChecks(host, rig, Child(root, "Head"), Child(root, "Left"), right, log);
        }

        public IEnumerator RunOnce(Action<string> log)
        {
            if (started || log == null || !isActiveAndEnabled || GetComponent<CooperativeRigHost>() != null)
                throw new InvalidOperationException("probe unavailable");
            started = true;
            var host = gameObject.AddComponent<CooperativeRigHost>();
            RigChecks current = null;
            Scene owned = default(Scene);
            try {
                string id = Guid.NewGuid().ToString("N");
                owned = SceneManager.CreateScene("First-" + id);
                AuthoredRig rig;
                Transform right;
                current = Create(host, owned, log, out rig, out right);
                current.Begin();
                Destroy(right.gameObject);
                yield return null;
                current.LostRight();
                var retired = current;
                current = null;
                var unloading = SceneManager.UnloadSceneAsync(owned);
                RigChecks.Require(unloading != null, "first unload request");
                owned = default(Scene);
                yield return unloading;

                owned = SceneManager.CreateScene("Second-" + id);
                current = Create(host, owned, log, out rig, out right);
                current.Replace(retired);
                rig.enabled = false;
                current.Disabled();
                current = null;
                unloading = SceneManager.UnloadSceneAsync(owned);
                RigChecks.Require(unloading != null, "second unload request");
                owned = default(Scene);
                yield return unloading;
                RigChecks.Require(right == null && rig == null, "replacement unload");
            } finally {
                if (current != null) current.Stop();
                if (owned.IsValid() && owned.isLoaded) SceneManager.UnloadSceneAsync(owned);
                if (host != null) Destroy(host);
            }
            yield return null;
            RigChecks.Require(host == null, "host retirement");
            log("probe complete");
        }
    }
}
