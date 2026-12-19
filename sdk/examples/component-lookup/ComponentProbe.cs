using System;
using System.Collections;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Ugevr;

namespace UGEVR.Examples
{
    // An explicitly invoked cooperative fixture. Only destroy what this run creates.
    public sealed class ComponentProbe : MonoBehaviour
    {
        bool started;

        public IEnumerator RunOnce(Action<string> log)
        {
            if (started || log == null || !isActiveAndEnabled)
                throw new InvalidOperationException("Component probe unavailable");
            started = true;
            var root = new GameObject("Private dial");
            try {
                SceneManager.MoveGameObjectToScene(root, gameObject.scene);
                var supplied = root.AddComponent<ProbeDial>();
                AuthoringHandle old;
                var prior = DialScenario.Start(supplied, out old);
                log("lookup=unique level=37 captured=37 calls=1 replay=stale");
                Destroy(supplied);
                yield return null;
                DialScenario.Require(supplied == null && root != null, "deferred destruction");

                var replacement = root.AddComponent<ProbeDial>();
                DialScenario.Replaced(prior, old, replacement);
                log("old=destroyed replacement=approved calls=1 revoked=stale");

                var duplicate = root.AddComponent<ProbeDial>();
                DialLookup denied;
                DialScenario.Require(DialLookup.Open(Thread.CurrentThread, replacement, out denied, true, 37)
                    == AuthoringStatus.Ambiguous && denied == null && duplicate.Calls == 0 &&
                    replacement.Calls == 1, "duplicate refusal");
            } finally {
                if (root != null) Destroy(root);
            }
            yield return null;
            DialScenario.Require(root == null, "fixture cleanup");
            log("ambiguous=refused cleanup=complete");
        }
    }
}
