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
            Scene expected = default(Scene);
            int unloads = 0;
            bool unexpected = false;
            UnityEngine.Events.UnityAction<Scene> unloaded = scene => {
                if (scene != expected) unexpected = true;
                expected = default(Scene);
                ++unloads;
            };
            SceneManager.sceneUnloaded += unloaded;
            try {
                string id = Guid.NewGuid().ToString("N");
                owned = SceneManager.CreateScene("First-" + id);
                AuthoredRig rig;
                Transform right;
                current = Create(host, owned, log, out rig, out right);
                current.Begin();
                int requested = Time.frameCount;
                Destroy(right.gameObject);
                RigChecks.Require(right != null, "right destruction was immediate");
                yield return null;
                RigChecks.Require(Time.frameCount > requested, "right destruction did not cross a frame");
                current.LostRight();
                log("deferred=right nextFrame=destroyed");
                var retired = current;
                current = null;
                expected = owned;
                var unloading = SceneManager.UnloadSceneAsync(owned);
                RigChecks.Require(unloading != null, "first unload request");
                owned = default(Scene);
                yield return unloading;
                RigChecks.Require(!unexpected && unloads == 1 && expected == default(Scene) && rig == null,
                                  "first unload callback");
                retired.Retired();
                log("unloaded=first targets=destroyed");

                owned = SceneManager.CreateScene("Second-" + id);
                current = Create(host, owned, log, out rig, out right);
                current.Replace(retired);
                rig.enabled = false;
                current.Disabled();
                var replacement = current;
                current = null;
                expected = owned;
                unloading = SceneManager.UnloadSceneAsync(owned);
                RigChecks.Require(unloading != null, "second unload request");
                owned = default(Scene);
                yield return unloading;
                RigChecks.Require(!unexpected && unloads == 2 && expected == default(Scene) && rig == null,
                                  "replacement unload callback");
                replacement.Retired();
                log("unloaded=second targets=destroyed");
            } finally {
                SceneManager.sceneUnloaded -= unloaded;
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
