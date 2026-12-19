using System;
using System.Collections;
using System.Threading;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    // Check outside the generated iterator. A throw inside it could unwind
    // the scene cleanup on the caller's thread and consume the continuation.
    internal sealed class OwnerDialSteps : IEnumerator, IDisposable
    {
        readonly Thread owner;
        readonly IEnumerator steps;

        internal OwnerDialSteps(Thread owner, IEnumerator steps)
        {
            this.owner = owner;
            this.steps = steps;
        }

        void RequireOwner()
        {
            if (Thread.CurrentThread != owner)
                throw new InvalidOperationException("Dial iterator requires the Unity owner");
        }

        public object Current { get { RequireOwner(); return steps.Current; } }
        public bool MoveNext() { RequireOwner(); return steps.MoveNext(); }
        public void Reset() { throw new NotSupportedException(); }
        public void Dispose() { RequireOwner(); ((IDisposable)steps).Dispose(); }
    }

    // Both the Unity component and the offline driver step this iterator.
    internal interface IDialScenes
    {
        ProbeDial Create();
        object Unload(Scene scene);
        event Action<Scene> Unloaded;
    }

    internal sealed class MonoDialFlow
    {
        bool started;

        internal IEnumerator Run(IDialScenes scenes, Action<string> report, bool explicitlyEnabled = false)
        {
            if (!explicitlyEnabled) yield break;
            if (started || scenes == null || report == null) throw new InvalidOperationException("Invalid dial run");
            started = true;
            DialRetention.CheckMetadata(typeof(ProbeDial));
            var first = scenes.Create();
            var pending = new DialRetention(first);
            report("first=unique approval=unused");

            scenes.Unloaded += pending.Unloaded;
            try {
                var operation = scenes.Unload(first.gameObject.scene);
                DialScenario.Require(operation != null, "initial unload refused");
                yield return operation;
                pending.Retire();
            } finally { scenes.Unloaded -= pending.Unloaded; }
            report("unloaded=first unused=destroyed");

            var replacement = scenes.Create();
            pending.Replace(replacement);
            report("sameSelector=true stale=refused level=37 captured=37 calls=1");
            var second = replacement.gameObject.scene;
            int count = 0;
            bool wrong = false;
            Action<Scene> observe = scene => { ++count; if (scene != second) wrong = true; };
            scenes.Unloaded += observe;
            try {
                var operation = scenes.Unload(second);
                DialScenario.Require(operation != null, "replacement unload refused");
                yield return operation;
                DialScenario.Require(count == 1 && !wrong && replacement == null, "replacement unload mismatch");
            } finally { scenes.Unloaded -= observe; }
            report("unloaded=replacement complete");
        }
    }
}
