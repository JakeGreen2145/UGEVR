using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.UI;
using static Ugevr.AuthoringStatus;

namespace UnityEngine.Events
{
    public delegate void UnityAction();
}

namespace UnityEngine.UI
{
    public sealed class Button : Component
    {
        public sealed class ButtonClickedEvent
        {
            Events.UnityAction listeners;
            public int ListenerCount => listeners?.GetInvocationList().Length ?? 0;
            public bool FailAdd, FailRemove;

            public void AddListener(Events.UnityAction listener)
            {
                listeners += listener;
                if (FailAdd) throw new InvalidOperationException("partial subscription");
            }

            public void RemoveListener(Events.UnityAction listener)
            {
                if (FailRemove) throw new InvalidOperationException("removal refused");
                listeners -= listener;
            }

            public void Invoke() => listeners?.Invoke();
            public Events.UnityAction CopyListeners() => listeners;
        }

        public readonly ButtonClickedEvent Source = new();
        public int SourceReads;
        public ButtonClickedEvent onClick { get { ++SourceReads; return Source; } }
    }
}

static class ButtonTraceChecks
{
    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var node = new GameObject("Menu");
        var button = new Button { gameObject = node, Id = 31 };
        node.Attached.Add(button);
        var roots = new[] { node };
        var selector = new AuthoringSelector("Map", new[] { "Menu" }, typeof(Button).AssemblyQualifiedName);
        Check(browser.Resolve(roots, selector, out var selected) == Unique, "resolve button");
        Check(browser.StartButtonTrace(roots, selected, 2, false, out var trace) == Disabled && trace == null &&
              button.SourceReads == 0, "opt-in precedes source access");
        Check(browser.StartButtonTrace(roots, selected, AuthoringButtonTrace.MaxCapacity + 1, true, out trace) ==
              LimitExceeded && trace == null && button.SourceReads == 0, "out-of-range capacity refuses");

        int existing = 0;
        button.Source.AddListener(() => ++existing);
        Check(browser.StartButtonTrace(roots, selected, 2, true, out trace) == Complete &&
              trace.Selector == selected.Selector && button.Source.ListenerCount == 2 && button.SourceReads == 1,
              "exact source capture adds one listener without replacing existing ones");
        var otherButton = new Button();
        otherButton.Source.Invoke();
        Check(trace.Read(out var ticks, out var dropped) == Complete && ticks.Length == 0 && dropped == 0,
              "another source is not traced");
        button.Source.Invoke();
        button.Source.Invoke();
        button.Source.Invoke();
        Check(trace.Read(out ticks, out dropped) == Complete && ticks.Length == 2 && dropped == 1 &&
              ticks[0] >= 0 && ticks[1] >= ticks[0] && button.SourceReads == 1 && existing == 3,
              "bounded time samples and drops with no event accessor sampling");
        ticks[0] = -1;
        Check(trace.Read(out ticks, out _) == Complete && ticks[0] >= 0, "read returns a copy");

        var status = Complete;
        var worker = new Thread(() => status = trace.Stop());
        worker.Start();
        worker.Join();
        Check(status == WrongThread && button.Source.ListenerCount == 2, "foreign thread cannot unsubscribe");
        var inFlight = button.Source.CopyListeners();
        Check(trace.Stop() == Complete && trace.Stop() == Complete && button.Source.ListenerCount == 1,
              "teardown removes only the trace and is idempotent");
        inFlight.Invoke();
        Check(trace.Read(out ticks, out dropped) == Disabled && ticks == null && dropped == 0,
              "an in-flight callback cannot reactivate a stopped trace");

        Check(browser.StartButtonTrace(roots, selected, 1, true, out trace) == Complete, "start replacement case");
        var replacement = new Button { gameObject = node, Id = button.Id };
        node.Attached[1] = replacement;
        button.Source.Invoke();
        Check(trace.Read(out ticks, out _) == Stale && ticks == null &&
              button.Source.ListenerCount == 1 && replacement.Source.ListenerCount == 0,
              "old source callback detects stale owner, removes itself and does not follow the replacement");
        node.Attached[1] = button;
        Check(browser.StartButtonTrace(roots, selected, 1, true, out trace) == Complete, "start destruction case");
        button.Dead = true;
        Check(trace.Read(out ticks, out _) == Destroyed && ticks == null && button.Source.ListenerCount == 1,
              "destroyed owner detaches even without another event");
        button.Dead = false;

        button.Source.FailAdd = button.Source.FailRemove = true;
        Check(browser.StartButtonTrace(roots, selected, 1, true, out trace) == Unavailable &&
              trace != null && trace.NeedsCleanup && button.Source.ListenerCount == 2,
              "partial subscription exposes an inactive cleanup handle");
        button.Source.Invoke();
        Check(trace.Read(out ticks, out _) == Unavailable && ticks == null, "failed attachment cannot record");
        button.Source.FailAdd = button.Source.FailRemove = false;
        Check(trace.Stop() == Complete && !trace.NeedsCleanup && button.Source.ListenerCount == 1,
              "explicit cleanup removes a partially installed listener");
        Console.WriteLine("Selected uGUI click tracing checks passed.");
    }
}
