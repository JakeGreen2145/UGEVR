// Offline only. Exercise the real Start iterator against a controlled probe.
using System;
using System.Collections;
using System.Reflection;
using UGEVR.Examples;

namespace UnityEngine
{
    public class MonoBehaviour
    {
        protected T GetComponent<T>() where T : class
        {
            ++DriverChecks.Lookups;
            return DriverChecks.Probe as T;
        }
    }
    static class Application
    {
        internal static int Exit;
        internal static void Quit(int code)
        {
            if (Exit != -1) throw new Exception("duplicate quit");
            Exit = code;
        }
    }
    static class Debug
    {
        internal static bool Success;
        internal static void Log(string value) { if (value == "UGEVR_MONO_DIAL complete") Success = true; }
        internal static void LogError(string value) { }
        internal static void LogException(Exception error) { }
    }
}

namespace UGEVR.Examples
{
    sealed class MonoDialProbe
    {
        internal bool Disposed;
        internal IEnumerator RunOnce(Action<string> report, bool enabled)
        {
            if (!enabled) throw new Exception("missing explicit consent");
            try {
                yield return this;
                if (DriverChecks.Mode == "fault") throw new Exception("controlled failure");
                if (DriverChecks.Mode == "early") yield break;
                report("unloaded=replacement complete");
            } finally { Disposed = true; }
        }
    }
}

static class DriverChecks
{
    internal static MonoDialProbe Probe;
    internal static int Lookups;
    internal static string Mode;

    static void Main(string[] args)
    {
        Mode = args[0];
        if (Mode != "missing") Probe = new MonoDialProbe();
        UnityEngine.Application.Exit = -1;
        var method = typeof(MonoDialPlayer).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic);
        var run = (IEnumerator)method.Invoke(new MonoDialPlayer(), null);
        bool pending = Mode != "off" && Mode != "missing";
        if (run.MoveNext() != pending || (pending && run.Current != Probe)) throw new Exception("unexpected wait");
        if (pending && Mode != "cancel" && run.MoveNext()) throw new Exception("extra wait");
        ((IDisposable)run).Dispose();
        int expected = Mode == "off" || Mode == "cancel" ? -1 : Mode == "pass" ? 0 : 1;
        if (UnityEngine.Application.Exit != expected || UnityEngine.Debug.Success != (expected == 0) ||
            Lookups != (Mode == "off" ? 0 : 1) || (Probe != null && Probe.Disposed != pending))
            throw new Exception("incorrect driver result for " + Mode);
    }
}
