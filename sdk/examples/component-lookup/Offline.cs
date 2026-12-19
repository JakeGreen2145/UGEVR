using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    public class MonoBehaviour : Component {}
}

namespace UGEVR.Examples
{
    static class Offline
    {
        static ProbeDial Attach(GameObject root)
        {
            var dial = new ProbeDial { gameObject = root, Id = 42 };
            root.Attached.Add(dial);
            return dial;
        }

        static void Admission()
        {
            var owner = Thread.CurrentThread;
            var root = new GameObject("Private dial");
            var supplied = Attach(root);
            DialLookup scope;
            int reads = UnityEngine.Object.Reads;
            foreach (int level in new[] { -1, 101 })
                DialScenario.Require(DialLookup.Open(owner, supplied, out scope, true, level)
                                     == AuthoringStatus.InvalidScope && scope == null &&
                                     UnityEngine.Object.Reads == reads, "reject invalid level before Unity access");

            var duplicate = Attach(root);
            DialScenario.Require(DialLookup.Open(owner, supplied, out scope, true, 37)
                                 == AuthoringStatus.Ambiguous && scope == null, "ambiguous at admission");
            root.Attached.RemoveAll(item => ReferenceEquals(item, supplied));
            DialScenario.Require(supplied == duplicate && !ReferenceEquals(supplied, duplicate), "ID reuse model");
            DialScenario.Require(DialLookup.Open(owner, supplied, out scope, true, 37)
                                 == AuthoringStatus.Stale && scope == null, "same-ID substitution at admission");
            DialScenario.Require(supplied.Calls == 0 && duplicate.Calls == 0 &&
                                 supplied.Level == 0 && duplicate.Level == 0, "refused admission side effects");

            AuthoringHandle handle;
            DialScenario.Require(DialLookup.Open(owner, duplicate, out scope, true, 37)
                                 == AuthoringStatus.Unique, "explicit replacement");
            DialScenario.Require(scope.Lookup(out handle) == AuthoringStatus.Unique, "replacement handle");
            DialScenario.Require(scope.Revoke() == AuthoringStatus.Complete &&
                                 scope.ApplyOnce(handle) == AuthoringStatus.Stale &&
                                 duplicate.Level == 0 && duplicate.Calls == 0, "withdraw unused approval");
        }

        static void Lost(Action<GameObject, ProbeDial> change, AuthoringStatus expected)
        {
            var root = new GameObject("Approved");
            var dial = Attach(root);
            DialLookup lookup;
            AuthoringHandle handle;
            DialScenario.Require(DialLookup.Open(Thread.CurrentThread, dial, out lookup, true, 37)
                                 == AuthoringStatus.Unique, "prepare loss");
            DialScenario.Require(lookup.Lookup(out handle) == AuthoringStatus.Unique, "prepare handle");
            change(root, dial);
            DialScenario.Require(lookup.ApplyOnce(handle) == expected, "loss " + expected);
            DialScenario.Require(lookup.ApplyOnce(handle) == AuthoringStatus.Stale &&
                                 dial.Calls == 0 && dial.Level == 0, "no stale effects");
        }

        static void Main()
        {
            Admission();
            var root = new GameObject("Private dial");
            var supplied = Attach(root);
            AuthoringHandle retained;
            var old = DialScenario.Start(supplied, out retained);
            supplied.Dead = true;
            root.Attached.Remove(supplied);
            DialScenario.Replaced(old, retained, Attach(root));

            Lost((r, d) => d.Dead = true, AuthoringStatus.Destroyed);
            Lost((r, d) => r.Dead = true, AuthoringStatus.Destroyed);
            Lost((r, d) => { r.Attached.Remove(d); Attach(r); }, AuthoringStatus.Stale);
            Lost((r, d) => r.scene = new Scene("Map", 2), AuthoringStatus.Stale);
            Lost((r, d) => r.scene = new Scene("Map", 1, false), AuthoringStatus.Unavailable);
            Lost((r, d) => r.name = "Renamed", AuthoringStatus.Stale);
            Lost((r, d) => r.Fail = true, AuthoringStatus.Unavailable);
            Lost((r, d) => r.Attached.Add(null), AuthoringStatus.Unavailable);
            Lost((r, d) => Attach(r), AuthoringStatus.Ambiguous);
            Lost((r, d) => r.transform.Children.Add(new GameObject("Outside")), AuthoringStatus.InvalidScope);

            var owner = Thread.CurrentThread;
            var target = Attach(new GameObject("Owner"));
            DialLookup scope;
            AuthoringHandle handle;
            int reads = UnityEngine.Object.Reads;
            DialScenario.Require(DialLookup.Open(owner, target, out scope, false, 37) == AuthoringStatus.Disabled &&
                                 UnityEngine.Object.Reads == reads, "opt-in before Unity access");
            DialScenario.Require(DialLookup.Open(owner, target, out scope, true, 37) == AuthoringStatus.Unique,
                                 "owner");
            DialScenario.Require(scope.Lookup(out handle) == AuthoringStatus.Unique, "owner lookup");
            reads = UnityEngine.Object.Reads;
            bool refused = false;
            var worker = new Thread(() => {
                DialLookup foreign;
                refused = DialLookup.Open(owner, target, out foreign, true) == AuthoringStatus.WrongThread &&
                          scope.ApplyOnce(handle) == AuthoringStatus.WrongThread &&
                          scope.Revoke() == AuthoringStatus.WrongThread;
            });
            worker.Start();
            worker.Join();
            DialScenario.Require(refused && UnityEngine.Object.Reads == reads, "owner checks before Unity access");
            target.Level = 8;
            DialScenario.Require(scope.ApplyOnce(handle) == AuthoringStatus.Stale && target.Level == 8 &&
                                 target.Calls == 0, "external change");
            target.Level = 0;
            DialScenario.Require(scope.ApplyOnce(handle) == AuthoringStatus.Stale, "intent already consumed");
            Console.WriteLine("SIMULATED component lookup, one-shot effects, stale and destroyed handles passed");
        }
    }
}
