using System;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UGEVR.Examples;

// The authored method is the only hook point. Direct ProbeDial calls do not
// raise an event. The host explicitly approves each edit independently.
sealed class DialMethod
{
    readonly Thread owner = Thread.CurrentThread;
    readonly ProbeDial target;
    Action<int, int> after;
    bool invoking;

    internal DialMethod(ProbeDial supplied) { target = supplied; }
    internal Action<int, int> CopyForTest() => after;
    internal bool InCapture(int call, int level) =>
        invoking && target != null && target.Calls == call && target.Captured == level;

    internal bool Install(Action<int, int> hook)
    {
        if (Thread.CurrentThread != owner || invoking || after != null || target == null || hook == null)
            return false;
        after = hook;
        return true;
    }

    internal void Remove(Action<int, int> hook)
    {
        if (Thread.CurrentThread == owner && after == hook) after = null;
    }

    internal bool CaptureApproved(int level)
    {
        if (Thread.CurrentThread != owner || invoking) return false;
        if (DialLookup.Open(owner, target, out var scope, true, level) != AuthoringStatus.Unique) return false;
        invoking = true;
        try {
            if (scope.Lookup(out var selected) != AuthoringStatus.Unique ||
                scope.ApplyOnce(selected) != AuthoringStatus.Complete) return false;
            after?.Invoke(target.Calls, target.Captured);
            return true;
        } finally {
            scope.Revoke();
            invoking = false;
        }
    }
}

sealed class DialEvents
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Capture
    {
        internal uint Size, Version;
        internal ulong Subscription;
        internal int Call, Level;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Reply(ulong subscription, int call, int percent);
    const string Library = "DialExtension";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    static extern int BeginDial(out ulong ticket);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int EndDial(ulong ticket);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Captured(in Capture value, Reply reply);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int DeliveryCount();

    readonly Thread owner = Thread.CurrentThread;
    readonly DialMethod method;
    Action<int, int> recipient;
    ulong ticket;
    bool sending, answered, retired;
    internal Capture Last { get; private set; }
    internal int Result { get; private set; }

    internal DialEvents(DialMethod source) { method = source; }

    internal bool Subscribe(Action<int, int> receive, bool approved = false)
    {
        if (Thread.CurrentThread != owner || retired || !approved || receive == null || ticket != 0 ||
            !method.Install(Send)) return false;
        try {
            if (BeginDial(out var id) != 0) return false;
            ticket = id;
            recipient = receive;
            return true;
        } finally {
            if (ticket == 0) method.Remove(Send);
        }
    }

    void Send(int call, int level)
    {
        if (Thread.CurrentThread != owner || sending || ticket == 0 || !method.InCapture(call, level)) return;
        Last = new Capture { Size = (uint)Marshal.SizeOf<Capture>(), Version = 1,
                             Subscription = ticket, Call = call, Level = level };
        sending = true;
        answered = false;
        try { Result = Captured(Last, Receive); }
        finally { sending = false; }
        if (Result != 0 || !answered) Unload();
    }

    int Receive(ulong id, int call, int percent)
    {
        if (Thread.CurrentThread != owner || !sending || answered || id != ticket ||
            call != Last.Call || percent != Last.Level) return 1;
        answered = true;
        try { recipient(call, percent); return 0; }
        catch (Exception) { return 1; }
    }

    internal bool Unload()
    {
        if (Thread.CurrentThread != owner || sending) return false;
        if (ticket == 0) return true;
        if (EndDial(ticket) != 0) return false;
        ticket = 0;
        retired = true;
        method.Remove(Send);
        recipient = null;
        return true;
    }
}
