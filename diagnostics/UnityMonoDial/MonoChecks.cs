using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UGEVR.Examples;
using UnityEngine;
using UnityEngine.SceneManagement;

sealed class MonoChecks : IDialScenes
{
    readonly MonoDialFlow flow = new MonoDialFlow();
    readonly List<string> log = new List<string>();
    public event Action<Scene> Unloaded;
    ProbeDial target;
    int creates, requests;
    bool refuse;

    public ProbeDial Create()
    {
        Check(ReferenceEquals(target, null) || target.Dead, "leaked first target");
        var root = new GameObject("Controlled dial") { scene = new Scene("MonoDial", ++creates) };
        target = new ProbeDial { gameObject = root, Id = 42 };
        root.Attached.Add(target);
        return target;
    }

    public object Unload(Scene value)
    {
        Check(value == target.gameObject.scene && Unloaded != null, "unowned unload");
        ++requests;
        return refuse ? null : this;
    }

    void Complete(string fault = "")
    {
        target.Dead = fault != "live";
        if (fault == "missing") return;
        var scene = target.gameObject.scene;
        Unloaded?.Invoke(fault == "foreign" ? new Scene(scene.name, 999) : scene);
        if (fault == "duplicate") Unloaded?.Invoke(scene);
    }

    static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    IEnumerator Start()
    {
        var run = new OwnerDialSteps(Thread.CurrentThread, flow.Run(this, log.Add, true));
        Check(run.MoveNext() && ReferenceEquals(run.Current, this) &&
              creates == 1 && requests == 1 && target.Calls == 0 && target.Level == 0,
              "first pending approval");
        return run;
    }

    void RejectForeignSteps(IEnumerator run)
    {
        var subscription = Unloaded;
        int before = log.Count, refusals = 0;
        Exception failure = null;
        var worker = new Thread(() => {
            foreach (Action attempt in new Action[] {
                () => run.MoveNext(), () => { _ = run.Current; }, () => ((IDisposable)run).Dispose()
            }) {
                try { attempt(); }
                catch (InvalidOperationException error) when (error.Message == "Dial iterator requires the Unity owner") {
                    ++refusals;
                }
                catch (Exception error) { failure = error; return; }
            }
        });
        worker.Start();
        worker.Join();
        if (failure != null) throw failure;
        Check(refusals == 3 && subscription != null && Unloaded == subscription && before == log.Count,
              "foreign driver changed the pending run");
    }

    void Replace(IEnumerator run)
    {
        var retired = target;
        Complete();
        RejectForeignSteps(run);
        Check(run.MoveNext() && ReferenceEquals(run.Current, this) && creates == 2 && requests == 2 &&
              !ReferenceEquals(retired, target) && retired.Id == target.Id && retired.Calls == 0 &&
              target.Level == 37 && target.Captured == 37 && target.Calls == 1, "replacement effects");
    }

    static void Reject(IEnumerator run, string reason)
    {
        try { run.MoveNext(); }
        catch (InvalidOperationException error) {
            if (error.Message == reason) return;
            throw;
        }
        throw new Exception("Expected refusal " + reason);
    }

    static void Main()
    {
        var test = new MonoChecks();
        Check(!test.flow.Run(test, test.log.Add).MoveNext() && test.creates == 0 &&
              test.log.Count == 0 && test.Unloaded == null, "implicit activation");
        var run = test.Start();
        test.Replace(run);
        test.Complete();
        test.RejectForeignSteps(run);
        Check(!run.MoveNext() && test.Unloaded == null && test.log.Count == 4 &&
              test.log[3] == "unloaded=replacement complete", "completion");
        Reject(test.flow.Run(test, test.log.Add, true), "Invalid dial run");

        foreach (bool second in new[] { false, true }) {
            foreach (string fault in new[] { "missing", "foreign", "duplicate", "live" }) {
                test = new MonoChecks();
                run = test.Start();
                if (second) test.Replace(run);
                test.Complete(fault);
                Reject(run, second ? "replacement unload mismatch" :
                    "expected one exact scene unload and destroyed component");
                Check(test.Unloaded == null && test.creates == (second ? 2 : 1) && test.log.Count < 4,
                      "fault cleanup");
            }
            test = new MonoChecks();
            run = test.Start();
            if (second) test.Replace(run);
            test.RejectForeignSteps(run);
            ((IDisposable)run).Dispose();
            Check(test.Unloaded == null, "cancelled subscription");
            test.Complete();
            Check(!run.MoveNext() && test.log.Count < 4, "late callback after cancellation");
        }
        test = new MonoChecks { refuse = true };
        Reject(test.flow.Run(test, test.log.Add, true), "initial unload refused");
        Check(test.Unloaded == null && test.target.Calls == 0, "refused unload cleanup");
        Console.WriteLine("SIMULATED Mono flow passed: opt-in, fresh approval, stale refusal and unload lifetime");
    }
}
