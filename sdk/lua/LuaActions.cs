using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using UGEVR.Actions;
using Ugevr;
using UnityEngine;

namespace UGEVR.Examples
{
    // Explicit trusted adapter. No script discovery, pose registration or feedback.
    public sealed class LuaActions
    {
        const string Library = "UGEVRLuaActions";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr CreateActionsLua();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern ActionStatus LoadActionsLua(IntPtr script, byte[] source, uint length, string name);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern ActionStatus InvokeActionsLua(IntPtr script, ref ActionSnapshot snapshot, out double result);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr ActionsLuaError(IntPtr script);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void ReleaseActionsLua(IntPtr script);

        readonly Thread owner = Thread.CurrentThread;
        readonly Action<Action> runIfCurrent;
        readonly Action<ActionEvent, double> report;
        IntPtr script;
        LocalActionBridge bridge;
        bool busy;

        public readonly string Name, Sha256;
        public string Error { get; private set; }
        public long LastCallbackTicks { get; private set; }
        public bool Closed { get { return bridge == null || bridge.Closed; } }

        LuaActions(string name, string digest, Action<Action> guard, Action<ActionEvent, double> report)
        {
            Name = name;
            Sha256 = digest;
            runIfCurrent = guard;
            this.report = report;
        }

        static bool Label(string value)
        {
            const string allowed = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-";
            if (String.IsNullOrEmpty(value) || value.Length > 64 || value == "." || value == "..") return false;
            foreach (char c in value) if (allowed.IndexOf(c) < 0) return false;
            return true;
        }

        // The guard must hold the action-specific approval throughout this synchronous call.
        bool Authorized(Action operation)
        {
            bool open = true, entered = false, completed = false;
            try {
                runIfCurrent(() => {
                    if (!open || entered || Thread.CurrentThread != owner)
                        throw new InvalidOperationException("Expected one synchronous owner operation");
                    entered = true;
                    operation();
                    completed = true;
                });
                return completed;
            } finally { open = false; }
        }

        public static ActionStatus TriggerTrusted(OpenXRLocalInput input, MonoBehaviour player, ActionOrigin origin,
            ActionClient.StartHost start, ActionClient.StopHost stop, LocalActionBridge.PublishHost publish,
            string profile, string file, byte[] source, string approvedActionSha256,
            Action<Action> runIfCurrent, Action<ActionEvent, double> report,
            out LuaActions registration, out string error)
        {
            registration = null;
            error = null;
            if (!Label(profile) || !Label(file) || source == null || source.Length == 0 || source.Length > 16384 ||
                runIfCurrent == null || report == null) return ActionStatus.Invalid;

            var bytes = (byte[])source.Clone();
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            string name = profile + "/" + file;
            if (!String.Equals(digest, approvedActionSha256, StringComparison.OrdinalIgnoreCase)) {
                error = name + " unapproved action source SHA-256 " + digest;
                return ActionStatus.Invalid;
            }

            var next = new LuaActions(name, digest, runIfCurrent, report);
            ActionStatus status = ActionStatus.Expired;
            try {
                if (!next.Authorized(() => {
                    // Reserve the exact source and player before executing even the text chunk.
                    status = LocalActionBridge.Start(input, player, origin, start, stop, publish,
                                                     next.Consume, out next.bridge);
                    if (status != ActionStatus.Ok) return;
                    next.script = CreateActionsLua();
                    if (next.script == IntPtr.Zero) { status = ActionStatus.Exhausted; return; }
                    status = LoadActionsLua(next.script, bytes, (uint)bytes.Length, "@" + name);
                    if (status != ActionStatus.Ok) next.ScriptError();
                })) status = ActionStatus.Expired;
                if (status == ActionStatus.Ok) registration = next;
                else error = next.Error ?? name + " activation refused: " + status;
                return status;
            } catch (InvalidOperationException) {
                error = name + " inactive selection or unavailable binding";
                return ActionStatus.Expired;
            } finally {
                if (registration == null && next.Disable() != ActionStatus.Ok) {
                    registration = next; // retain the owner for a failed stop
                    error = name + " cleanup unconfirmed";
                }
            }
        }

        void ScriptError()
        {
            Error = Name + " " + Marshal.PtrToStringAnsi(ActionsLuaError(script));
        }

        void Consume(ActionBorrow borrow)
        {
            if (busy || script == IntPtr.Zero || Thread.CurrentThread != owner)
                throw new InvalidOperationException("Inactive Lua actions");
            busy = true;
            bool keep = false;
            try {
                bool cancelled = false;
                if (!Authorized(() => {
                    ActionSnapshot snapshot;
                    if (borrow.TryRead(out snapshot) != ActionStatus.Ok)
                        throw new InvalidOperationException("Action lease expired");
                    cancelled = snapshot.Event == ActionEvent.Cancelled;
                    double result;
                    long begin = Stopwatch.GetTimestamp();
                    var status = InvokeActionsLua(script, ref snapshot, out result);
                    LastCallbackTicks = Stopwatch.GetTimestamp() - begin;
                    if (status != ActionStatus.Ok) {
                        ScriptError();
                        throw new InvalidOperationException(Error);
                    }
                    report(snapshot.Event, result);
                })) throw new InvalidOperationException("Action selection revoked");
                keep = !cancelled;
            } catch {
                Error = Error ?? Name + " action selection or callback refused";
                throw; // ActionClient contains the failure and unregisters synchronously.
            } finally {
                if (!keep) Release();
                busy = false;
            }
        }

        void Release()
        {
            if (script == IntPtr.Zero) return;
            ReleaseActionsLua(script);
            script = IntPtr.Zero;
        }

        public ActionStatus Disable()
        {
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (busy) return ActionStatus.Busy;
            var status = bridge == null ? ActionStatus.Ok : bridge.Stop();
            if (status == ActionStatus.Ok) Release();
            return status;
        }
    }
}
