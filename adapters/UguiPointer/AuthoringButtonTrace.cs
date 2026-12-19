using System;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Ugevr
{
    public sealed partial class AuthoringBrowser
    {
        public AuthoringStatus StartButtonTrace(GameObject[] approvedRoots, AuthoringHandle selected,
                                                int capacity, bool explicitlyEnabled,
                                                out AuthoringButtonTrace trace)
        {
            trace = null;
            if (!explicitlyEnabled) return AuthoringStatus.Disabled;
            if (capacity < 1 || capacity > AuthoringButtonTrace.MaxCapacity)
                return AuthoringStatus.LimitExceeded;
            Button button;
            var status = ValidateButtonTrace(approvedRoots, selected, out button);
            if (status != AuthoringStatus.Unique) return status;

            Button.ButtonClickedEvent source;
            try { source = button.onClick; }
            catch (Exception) { return AuthoringStatus.Unavailable; }
            if (source == null) return AuthoringStatus.Unavailable;
            var candidate = new AuthoringButtonTrace(this, mainThread, approvedRoots, selected, source, capacity);
            status = candidate.Attach();
            if (status == AuthoringStatus.Complete || candidate.NeedsCleanup) trace = candidate;
            return status;
        }

        internal AuthoringStatus ValidateButtonTrace(GameObject[] roots, AuthoringHandle selected, out Button button)
        {
            button = null;
            var status = Validate(roots, selected);
            if (status != AuthoringStatus.Unique) return status;
            button = selected.Target as Button;
            if (ReferenceEquals(button, null)) return AuthoringStatus.UnsupportedComponent;
            GameObject owner;
            return ValidateComponentOwner(roots, selected, button, out owner);
        }
    }

    // Owns one listener on one captured Button.onClick instance. Stop on the browser thread.
    public sealed class AuthoringButtonTrace
    {
        public const int MaxCapacity = 128;
        public readonly AuthoringSelector Selector;
        public const string EventName = "UnityEngine.UI.Button.onClick";
        public static readonly long TicksPerSecond = Stopwatch.Frequency;

        readonly AuthoringBrowser browser;
        readonly Thread thread;
        readonly UnityAction listener;
        readonly long[] ticks;
        readonly long started = Stopwatch.GetTimestamp();
        GameObject[] roots;
        AuthoringHandle selected;
        Button.ButtonClickedEvent source;
        AuthoringStatus state = AuthoringStatus.Complete;
        int count, dropped;

        internal AuthoringButtonTrace(AuthoringBrowser browser, Thread thread, GameObject[] roots,
                                      AuthoringHandle selected, Button.ButtonClickedEvent source, int capacity)
        {
            this.browser = browser;
            this.thread = thread;
            this.roots = (GameObject[])roots.Clone();
            this.selected = selected;
            this.source = source;
            Selector = selected.Selector;
            ticks = new long[capacity];
            listener = Observe;
        }

        public bool NeedsCleanup { get { return state != AuthoringStatus.Complete && source != null; } }

        internal AuthoringStatus Attach()
        {
            try { source.AddListener(listener); }
            catch (Exception)
            {
                End(AuthoringStatus.Unavailable);
                return AuthoringStatus.Unavailable;
            }
            return AuthoringStatus.Complete;
        }

        void Observe()
        {
            if (Thread.CurrentThread != thread || CheckCurrent() != AuthoringStatus.Complete) return;
            if (count < ticks.Length) ticks[count++] = Stopwatch.GetTimestamp() - started;
            else if (dropped < int.MaxValue) ++dropped;
        }

        public AuthoringStatus Read(out long[] elapsedTicks, out int droppedEvents)
        {
            elapsedTicks = null;
            droppedEvents = 0;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            var status = CheckCurrent();
            if (status != AuthoringStatus.Complete) return status;
            elapsedTicks = new long[count];
            Array.Copy(ticks, elapsedTicks, count);
            droppedEvents = dropped;
            return AuthoringStatus.Complete;
        }

        AuthoringStatus CheckCurrent()
        {
            if (state != AuthoringStatus.Complete) return state;
            Button current;
            var status = browser.ValidateButtonTrace(roots, selected, out current);
            if (status == AuthoringStatus.Unique) return AuthoringStatus.Complete;
            End(status);
            return status;
        }

        public AuthoringStatus Stop()
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            return End(AuthoringStatus.Disabled);
        }

        AuthoringStatus End(AuthoringStatus reason)
        {
            if (state == AuthoringStatus.Complete)
            {
                state = reason;
                selected = null;
                roots = null;
                count = dropped = 0;
            }
            if (source == null) return AuthoringStatus.Complete;
            try { source.RemoveListener(listener); }
            catch (Exception) { return AuthoringStatus.Unavailable; }
            source = null;
            return AuthoringStatus.Complete;
        }
    }
}
