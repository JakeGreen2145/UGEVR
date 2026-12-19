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
        static extern void ConfigureActionsLua(IntPtr script, int invert, int gain, int offset);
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
        LuaSettingsStore settingsStore;
        bool busy, stopping;

        // Keep replacement on the same component, player and publisher. Each
        // registration gets a distinct origin, approval guard and Lua state.
        struct Target
        {
            internal OpenXRLocalInput Input;
            internal MonoBehaviour Player;
            internal ActionOrigin Origin;
            internal ActionClient.StartHost Start;
            internal ActionClient.StopHost Stop;
            internal LocalActionBridge.PublishHost Publish;
            internal string SettingsRoot;
        }
        Target target;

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
            var target = new Target {
                Input = input, Player = player, Origin = origin, Start = start, Stop = stop, Publish = publish
            };
            return Activate(target, null, profile, file, source, approvedActionSha256, runIfCurrent, report,
                            out registration, out error);
        }

        public static ActionStatus TriggerWithSettings(OpenXRLocalInput input, MonoBehaviour player, ActionOrigin origin,
            ActionClient.StartHost start, ActionClient.StopHost stop, LocalActionBridge.PublishHost publish,
            string profile, string file, byte[] source, string approvedActionSha256, string root,
            Action<Action> runIfCurrent, Action<ActionEvent, double> report,
            out LuaActions registration, out string error)
        {
            if (!LuaSettingsStore.ValidSelection(root, profile, file)) {
                registration = null;
                error = "Invalid settings selection.";
                return ActionStatus.Invalid;
            }
            var target = new Target {
                Input = input, Player = player, Origin = origin, Start = start, Stop = stop,
                Publish = publish, SettingsRoot = root
            };
            return Activate(target, null, profile, file, source, approvedActionSha256, runIfCurrent, report,
                            out registration, out error);
        }

        static ActionStatus Activate(Target target, Action prepareBinding, string profile, string file,
            byte[] source, string approvedActionSha256, Action<Action> runIfCurrent,
            Action<ActionEvent, double> report, out LuaActions registration, out string error)
        {
            registration = null;
            error = null;
            if (!Label(profile) || !Label(file) || source == null || source.Length == 0 || source.Length > 16384 ||
                target.Stop == null || runIfCurrent == null || report == null) return ActionStatus.Invalid;

            var bytes = (byte[])source.Clone();
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            string name = profile + "/" + file;
            if (!String.Equals(digest, approvedActionSha256, StringComparison.OrdinalIgnoreCase)) {
                error = name + " unapproved action source SHA-256 " + digest;
                return ActionStatus.Invalid;
            }

            var next = new LuaActions(name, digest, runIfCurrent, report) { target = target };
            ActionStatus status = ActionStatus.Expired;
            try {
                if (!next.Authorized(() => {
                    if (prepareBinding != null) prepareBinding();
                    // Reserve the exact source and player before executing even the text chunk.
                    status = LocalActionBridge.Start(target.Input, target.Player, target.Origin,
                                                     target.Start, next.StopHost, target.Publish,
                                                     next.Consume, out next.bridge);
                    if (status != ActionStatus.Ok) return;
                    LuaSettings settings = null;
                    if (target.SettingsRoot != null) {
                        try {
                            next.settingsStore = new LuaSettingsStore(target.SettingsRoot, name, digest);
                            settings = next.settingsStore.Current;
                        } catch (Exception e) when (LuaSettingsStore.StorageError(e)) {
                            next.Error = name + " settings: " + e.Message;
                            status = ActionStatus.Invalid;
                            return;
                        }
                    }
                    next.script = CreateActionsLua();
                    if (next.script == IntPtr.Zero) { status = ActionStatus.Exhausted; return; }
                    if (settings != null)
                        ConfigureActionsLua(next.script, settings.Invert ? 1 : 0, settings.GainPercent, settings.OffsetMm);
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
            settingsStore = null;
            if (script == IntPtr.Zero) return;
            ReleaseActionsLua(script);
            script = IntPtr.Zero;
        }

        // Trusted host only. Render outside the approval lock. Never call Lua or
        // refresh the active script's immutable settings during an edit.
        public ActionStatus EditSettings(Func<string, LuaSettings, LuaSettings> panel, out string error)
        {
            error = null;
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (busy || stopping) return ActionStatus.Busy;
            if (Closed || settingsStore == null) return ActionStatus.Expired;
            if (panel == null) return ActionStatus.Invalid;
            LuaSettings shown = null;
            try {
                if (!Authorized(() => {
                    if (!Closed && settingsStore != null) shown = settingsStore.Current;
                }) || shown == null) return ActionStatus.Expired;
                var edited = panel(Name, shown);
                if (edited == null) return ActionStatus.Ok; // dismissed
                bool saved = false;
                Authorized(() => {
                    if (Closed || busy || stopping || settingsStore == null || settingsStore.Current != shown) return;
                    settingsStore.Save(edited);
                    saved = true;
                });
                return saved ? ActionStatus.Ok : ActionStatus.Expired;
            } catch (InvalidOperationException e) {
                error = e.Message;
                return ActionStatus.Expired;
            } catch (Exception e) when (LuaSettingsStore.StorageError(e)) {
                error = e.Message;
                return ActionStatus.Invalid;
            }
        }

        // Binding loss can also initiate a synchronous stop outside Disable.
        ActionStatus StopHost()
        {
            bool wasStopping = stopping;
            stopping = true;
            try { return target.Stop(); }
            finally { stopping = wasStopping; }
        }

        public ActionStatus Disable()
        {
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (busy || stopping) return ActionStatus.Busy;
            stopping = true;
            try {
                var status = bridge == null ? ActionStatus.Ok : bridge.Stop();
                if (status == ActionStatus.Ok) {
                    Release();
                    target = default(Target);
                }
                return status;
            } finally { stopping = false; }
        }

        // Stop-first, like LuaPose. Never replay the old script if approval,
        // fresh neutral binding or replacement load fails.
        public ActionStatus ReloadTrusted(ulong binding, Action prepareBinding, byte[] source,
            string approvedActionSha256, Action<Action> runIfCurrent,
            out LuaActions replacement, out string error)
        {
            replacement = null;
            error = null;
            if (Thread.CurrentThread != owner) return ActionStatus.WrongThread;
            if (busy || stopping) return ActionStatus.Busy;
            if (Closed || script == IntPtr.Zero) return ActionStatus.Expired;
            if (binding <= target.Origin.Binding || prepareBinding == null) return ActionStatus.Invalid;

            var next = target;
            var status = Disable();
            if (status != ActionStatus.Ok) {
                error = Name + " stop unconfirmed";
                return status;
            }
            if (Error != null || bridge.Status != ActionStatus.Ok) {
                error = Error ?? Name + " cancellation failed";
                return ActionStatus.CallbackFailed;
            }

            if (next.SettingsRoot != null &&
                !String.Equals(approvedActionSha256, Sha256, StringComparison.OrdinalIgnoreCase)) {
                error = Name + " settings require the original approved source.";
                return ActionStatus.Invalid;
            }
            next.Origin.Binding = binding;
            int slash = Name.IndexOf('/');
            return Activate(next, prepareBinding, Name.Substring(0, slash), Name.Substring(slash + 1),
                            source, approvedActionSha256, runIfCurrent, report, out replacement, out error);
        }
    }
}
