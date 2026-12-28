using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Ugevr;
using UGEVR.Pose;

namespace UGEVR.Examples
{
    // Compile in the trusted consumer. One object owns one registration.
    // Never finalize or unload callback code while the host can still call it.
    public sealed class LuaPose
    {
        const string Library = "UGEVRLuaPose";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr LuaCreate(out OpenVrPoseHost.Client descriptor);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int LuaLoad(IntPtr script, byte[] source, uint length, string name);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr LuaReport(IntPtr script, out ulong generation, out ulong frame, out double value);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void LuaRelease(IntPtr script);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void LuaEyeResize(IntPtr script, ulong previous, ulong next);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void LuaSettings(IntPtr script, int invert, int gain, int offset);

        readonly Thread owner = Thread.CurrentThread;
        readonly OpenVrPoseHost host;
        IntPtr script;
        ulong ticket;
        OpenVrPoseHost.Client descriptor;
        LuaSettingsStore store;
        public LuaSettings Settings { get { return store == null ? null : store.Current; } }

        public readonly string Name, Sha256;

        LuaPose(OpenVrPoseHost host, string name, string digest)
        {
            this.host = host;
            Name = name;
            Sha256 = digest;
        }

        internal static bool Label(string s)
        {
            const string allowed = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-";
            if (String.IsNullOrEmpty(s) || s.Length > 64 || s == "." || s == "..") return false;
            foreach (char c in s) if (allowed.IndexOf(c) < 0) return false;
            return true;
        }

        public static PoseStatus TriggerTrusted(OpenVrPoseHost host, string profile, string file,
            byte[] source, string approvedSha256, out LuaPose registration, out string error)
        {
            return Trigger(host, profile, file, source, approvedSha256, null, out registration, out error);
        }

        public static PoseStatus TriggerWithSettings(OpenVrPoseHost host, string profile, string file,
            byte[] source, string approvedSha256, string root, out LuaPose registration, out string error)
        {
            if (!LuaSettingsStore.ValidSelection(root, profile, file))
            {
                registration = null;
                error = "Invalid settings selection.";
                return PoseStatus.Invalid;
            }
            return Trigger(host, profile, file, source, approvedSha256, root, out registration, out error);
        }

        static PoseStatus Trigger(OpenVrPoseHost host, string profile, string file, byte[] source,
            string approvedSha256, string root, out LuaPose registration, out string error)
        {
            registration = null;
            error = null;
            if (host == null) return PoseStatus.Stopped;
            if (!Label(profile) || !Label(file) || source == null || source.Length == 0 ||
                source.Length > 16384) return PoseStatus.Invalid;

            // No path lookup or second read between approval and execution.
            byte[] copy = (byte[])source.Clone();
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(copy)).Replace("-", "");
            string name = profile + "/" + file;
            if (!String.Equals(digest, approvedSha256, StringComparison.OrdinalIgnoreCase))
            {
                error = name + " unapproved source SHA-256 " + digest;
                return PoseStatus.Invalid;
            }

            var candidate = new LuaPose(host, name, digest);
            candidate.script = LuaCreate(out candidate.descriptor);
            if (candidate.script == IntPtr.Zero) return PoseStatus.Exhausted;
            try
            {
                // Reserve the slot on the frame owner before running any Lua.
                var status = (PoseStatus)host.Start(candidate.descriptor, out candidate.ticket);
                if (status != PoseStatus.Ok) return status;
                if (root != null)
                {
                    try { candidate.store = new LuaSettingsStore(root, name, digest); }
                    catch (Exception e) when (LuaSettingsStore.StorageError(e))
                    {
                        error = name + " settings: " + e.Message;
                        return PoseStatus.Invalid;
                    }
                    candidate.ApplySettings();
                }
                status = (PoseStatus)LuaLoad(candidate.script, copy, (uint)copy.Length, "@" + name);
                if (status != PoseStatus.Ok)
                {
                    ulong generation, frame;
                    double value;
                    candidate.Read(out generation, out frame, out value, out error);
                    return status;
                }
                registration = candidate;
                return PoseStatus.Ok;
            }
            finally
            {
                if (registration == null) candidate.Disable();
            }
        }

        void ApplySettings()
        {
            LuaSettings(script, Settings.Invert ? 1 : 0, Settings.GainPercent, Settings.OffsetMm);
        }

        public PoseStatus SaveSettings(LuaSettings next, out string error)
        {
            error = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (script == IntPtr.Zero) return PoseStatus.Stopped;
            if (store == null) return PoseStatus.Unsupported;
            if (next == null) return PoseStatus.Invalid;
            ulong generation, frame;
            double value;
            if (Read(out generation, out frame, out value, out error) == PoseStatus.CallbackFailed)
                return PoseStatus.CallbackFailed;
            try { store.Save(next); }
            catch (Exception e) when (LuaSettingsStore.StorageError(e))
            {
                error = Name + " settings: " + e.Message;
                return PoseStatus.Invalid;
            }
            ApplySettings();
            return PoseStatus.Ok;
        }

        // Last observation only. The host can close or detach without notification.
        public PoseStatus Read(out ulong generation, out ulong frame, out double value, out string error)
        {
            generation = frame = 0;
            value = 0;
            error = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (script == IntPtr.Zero) return PoseStatus.Stopped;
            IntPtr message = LuaReport(script, out generation, out frame, out value);
            if (Marshal.ReadByte(message) != 0)
            {
                error = Name + " SHA-256 " + Sha256 + " " + Marshal.PtrToStringAnsi(message);
                value = 0;
                return PoseStatus.CallbackFailed;
            }
            return frame == 0 ? PoseStatus.Stopped : PoseStatus.Ok;
        }

        internal void EyeResize(OpenVrPoseHost expected, ulong previous, ulong next)
        {
            if (Thread.CurrentThread == owner && host == expected && ticket != 0 && script != IntPtr.Zero)
                LuaEyeResize(script, previous, next);
        }

        // Retain the old VM and its exact state until the replacement owns the slot.
        internal PoseStatus Pause(OpenVrPoseHost expected)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (host != expected || ticket == 0) return PoseStatus.Invalid;
            var status = (PoseStatus)host.Stop(ticket);
            if (status == PoseStatus.Ok) ticket = 0;
            return status;
        }

        internal PoseStatus Resume()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (ticket != 0 || script == IntPtr.Zero) return PoseStatus.Invalid;
            return (PoseStatus)host.Start(descriptor, out ticket);
        }

        public PoseStatus Disable()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (script == IntPtr.Zero) return PoseStatus.Stopped;
            if (ticket != 0)
            {
                var status = (PoseStatus)host.Stop(ticket);
                if (status != PoseStatus.Ok) return status;
            }
            LuaRelease(script);
            script = IntPtr.Zero;
            store = null;
            return PoseStatus.Ok;
        }

        public PoseStatus ReloadTrusted(byte[] source, string approvedSha256,
            out LuaPose replacement, out string error)
        {
            replacement = null;
            error = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            string root = store == null ? null : store.Root;
            var status = Disable();
            if (status != PoseStatus.Ok) return status;
            if (root != null && !String.Equals(approvedSha256, Sha256, StringComparison.OrdinalIgnoreCase))
            {
                error = Name + " settings require the original approved source.";
                return PoseStatus.Invalid;
            }
            int slash = Name.IndexOf('/');
            return Trigger(host, Name.Substring(0, slash), Name.Substring(slash + 1),
                source, approvedSha256, root, out replacement, out error);
        }
    }

    // Register Execute with Injector.RegisterSessionLua from a trusted Unity consumer.
    // The controller can select the reviewed digest but cannot supply paths or bytes.
    public sealed class LuaSessionScript : IEyeResizeListener
    {
        readonly Thread owner = Thread.CurrentThread;
        string profile, file, digest;
        byte[] source;
        LuaPose active;

        void IEyeResizeListener.OnEyeResize(OpenVrPoseHost host, ulong previousGeneration, ulong nextGeneration)
        {
            if (Thread.CurrentThread == owner && active != null)
                active.EyeResize(host, previousGeneration, nextGeneration);
        }

        public void Review(string profile, string file, byte[] source, string approvedSha256)
        {
            if (Thread.CurrentThread != owner) throw new InvalidOperationException("Review Lua on its frame owner.");
            if (!LuaPose.Label(profile) || !LuaPose.Label(file) || source == null || source.Length == 0 ||
                source.Length > 16384 || approvedSha256 == null ||
                approvedSha256.Length != 64) throw new ArgumentException("Expected a bounded reviewed Lua source and digest.");
            var copy = (byte[])source.Clone();
            using (var sha = SHA256.Create())
                if (!String.Equals(BitConverter.ToString(sha.ComputeHash(copy)).Replace("-", ""), approvedSha256,
                    StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Lua bytes differ from the approved digest.");
            this.profile = profile;
            this.file = file;
            this.source = copy;
            digest = approvedSha256;
        }

        public bool Execute(OpenVrPoseHost host, string operation, string approval, out string detail)
        {
            detail = null;
            if (Thread.CurrentThread != owner) { detail = "WrongThread"; return false; }
            if (operation == "lua-status")
            {
                if (active == null) { detail = "Disabled"; return true; }
                ulong generation, frame;
                double value;
                var observed = active.Read(out generation, out frame, out value, out detail);
                detail = detail ?? (observed == PoseStatus.Stopped ? "Waiting for pose" : observed.ToString());
                return observed == PoseStatus.Ok || observed == PoseStatus.Stopped;
            }
            if (operation == "lua-disable") return Stop(out detail);
            if ((operation != "lua-load" && operation != "lua-reload") || source == null ||
                !String.Equals(approval, digest, StringComparison.OrdinalIgnoreCase))
            {
                detail = "No matching reviewed Lua source.";
                return false;
            }
            if (host == null || (operation == "lua-load") != (active == null))
            {
                detail = host == null ? "Pose host unavailable." : "Use load for a disabled slot and reload for an active slot.";
                return false;
            }
            var prior = active;
            if (prior != null)
            {
                var stopped = prior.Pause(host);
                if (stopped != PoseStatus.Ok) { detail = stopped.ToString(); return false; }
            }
            LuaPose next = null;
            try
            {
                var status = LuaPose.TriggerTrusted(host, profile, file, source, digest, out next, out detail);
                detail = detail ?? status.ToString();
            }
            catch (Exception error) { detail = error.ToString(); }
            if (next != null)
            {
                active = next;
                if (prior != null) prior.Disable();
                return true;
            }
            if (prior != null)
            {
                try
                {
                    var restored = prior.Resume();
                    if (restored == PoseStatus.Ok) return false;
                    detail += " | rollback: " + restored;
                }
                catch (Exception error) { detail += " | rollback: " + error; }
                active = null;
                prior.Disable();
            }
            return false;
        }

        bool Stop(out string detail)
        {
            var status = active == null ? PoseStatus.Stopped : active.Disable();
            detail = status.ToString();
            if (status != PoseStatus.Ok && status != PoseStatus.Stopped) return false;
            active = null;
            return true;
        }
    }
}
