using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UGEVR.Actions;
using UGEVR.Examples;
using Ugevr;
using UnityEngine;

sealed class Player : MonoBehaviour, IOpenXRLocalPlayer
{
    public bool Refuse;
    public bool AcceptOpenXR(OpenXRLocalEvent value)
    {
        return !Refuse || value.Phase != OpenXRLocalPhase.Sample;
    }
}

static partial class Program
{
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus BeginLocal(ref ActionDescriptor descriptor);
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus PublishLocal(ref ActionSnapshot value);
    [DllImport("LocalActions", CallingConvention = CallingConvention.Cdecl)]
    static extern ActionStatus EndLocal();

    const string Lf = "B0928DD33DA7DF2E3121D674E3B4B861D71272B13BCD95F29FEAA478707D303F";
    const string CrLf = "0AF76F77E374C3D6C999B6231CCABC736E0387E28D016FFDB0A0184FE0E79A91";
    static readonly Injector injector = new Injector();
    static readonly OpenXRLocalInput input = new OpenXRLocalInput();
    static readonly Player player = new Player { gameObject = input.gameObject };
    static readonly List<ActionEvent> phases = new List<ActionEvent>();
    static readonly List<double> values = new List<double>();
    static bool approved, reserve, inside;
    static int starts, checks;
    static ulong serial;
    static LuaActions script;
    static string error;

    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Lua action example failed");
    }

    static string Digest(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }

    static void RunIfCurrent(Action run)
    {
        checks++;
        if (!approved) throw new InvalidOperationException("Revoked");
        inside = true;
        try { run(); }
        finally { inside = false; }
    }

    static ActionStatus Begin(ref ActionDescriptor descriptor)
    {
        Check(inside);
        starts++;
        return reserve ? BeginLocal(ref descriptor) : ActionStatus.Busy;
    }

    static void Report(ActionEvent phase, double value)
    {
        Check(inside && script.Disable() == ActionStatus.Busy);
        Check(script.ReloadTrusted(serial + 1, Rebind, null, null, null, out _, out _) == ActionStatus.Busy);
        values.Add(value);
        phases.Add(phase);
    }

    static ActionStatus Start(byte[] bytes, string pin, Action<Action> guard, string file = "trigger.lua")
    {
        values.Clear();
        phases.Clear();
        return LuaActions.TriggerTrusted(input, player,
            new ActionOrigin { Binding = ++serial, Source = ActionSource.OpenXR, Profile = ActionProfile.Index },
            Begin, StopHost, PublishLocal, "demo", file, bytes, pin, guard, Report, out script, out error);
    }

    // Only fixed test literals use generated digests. External bytes must match the reviewed pins.
    static ActionStatus Fixture(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        return Start(bytes, Digest(bytes), RunIfCurrent, "fixture.lua");
    }

    static void Offer(int frame)
    {
        var state = new OwnedDualPadState();
        if (frame > 1) {
            state.RightTrigger = frame == 2 ? .75 : .25;
            state.Pad.ButtonDown = true;
            state.LookY = -1;
        }
        injector.Delivery.Publish(new ActionPair {
            Generation = 7, Number = (ulong)frame, DisplayTime = 10000000000L + frame, Profile = 2
        }, UInt64.MaxValue, state);
    }

    static void Reset()
    {
        if (script != null) Check(script.Disable() == ActionStatus.Ok);
        input.Unbind();
        approved = true;
        player.Refuse = false;
        input.Bind(injector, player);
    }

    static void Failure(string text, string expected, int frame)
    {
        Reset();
        Check(Fixture(text) == ActionStatus.Ok);
        for (int i = 1; i <= frame; ++i) Offer(i);
        Check(script.Closed && input.Bound && values.Count == frame - 1);
        Check(script.Error.Contains("demo/fixture.lua") && script.Error.Contains(expected));
    }

    static void Main(string[] args)
    {
        Check(args.Length == 2 && (args[0] == "--managed-only" || args[0] == "--approved-example"));
        byte[] bytes = File.ReadAllBytes(args[1]);
        string pin = Digest(bytes) == Lf ? Lf : CrLf;
        Check(Digest(bytes) == pin);
        Reset();
        Check(Start(bytes, null, RunIfCurrent) == ActionStatus.Invalid);
        Check(Start(bytes, pin, null) == ActionStatus.Invalid);
        Check(Start(bytes, pin, RunIfCurrent, "../trigger.lua") == ActionStatus.Invalid);
        Check(Start(new byte[16385], pin, RunIfCurrent) == ActionStatus.Invalid);
        var altered = (byte[])bytes.Clone();
        altered[0]++;
        Check(Start(altered, pin, RunIfCurrent) == ActionStatus.Invalid && starts == 0 && checks == 0);
        approved = false;
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Expired && starts == 0);
        Action deferred = null;
        Check(Start(bytes, pin, run => deferred = run) == ActionStatus.Expired);
        try { deferred(); throw new Exception("Unexpected deferred load"); }
        catch (InvalidOperationException) { Check(starts == 0); }
        approved = true;
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Busy && starts == 1 && script == null);
        var otherOwner = new Thread(() => {
            Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Expired && starts == 1);
        });
        otherOwner.Start();
        otherOwner.Join();
        Console.WriteLine("Managed opt-in refusals passed " + Environment.Version);
        if (args[0] == "--managed-only") return;

        reserve = true;
        ReloadChecks(bytes, pin);
        Reset();
        SettingsChecks(Path.Combine(Path.GetDirectoryName(args[1]), "adjusted-trigger.lua"));
        Reset();
        TravelExample(Path.Combine(Path.GetDirectoryName(args[1]), "trigger-travel.lua"));
        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        input.Unbind();
        Check(script.Closed && values.Count == 0 && script.Disable() == ActionStatus.Ok);
        Reset();
        int before = checks;
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        var other = new Thread(() => Check(script.Disable() == ActionStatus.WrongThread));
        other.Start(); other.Join();
        Offer(1); Offer(2); Offer(3);
        input.Unbind();
        Check(script.Closed && script.Disable() == ActionStatus.Ok && script.Error == null);
        Check(checks == before + 5 && script.LastCallbackTicks >= 0);
        Check(values.Count == 4 && values[0] == 0 && values[1] == .75 && values[2] == .75 && values[3] == 0);
        Check(phases[0] == ActionEvent.Admitted && phases[1] == ActionEvent.Sample && phases[3] == ActionEvent.Cancelled);

        Reset();
        Check(Fixture("return function(r) if r('event') == 'sample' and r('west') and " +
            "r('look_y') == -1 and r('trigger') == r('trigger') then return r('trigger') end return 0 end")
            == ActionStatus.Ok);
        Offer(1); Offer(2);
        Check(script.Disable() == ActionStatus.Ok && script.Disable() == ActionStatus.Ok);
        Check(input.Bound && values.Count == 3 && values[1] == .75 && values[2] == 0 &&
              phases[2] == ActionEvent.Cancelled);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1); Offer(2);
        approved = false;
        Offer(3);
        Check(script.Closed && input.Bound && values.Count == 2 && script.Error != null);
        approved = true;
        Offer(4);
        Check(values.Count == 2);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        approved = false;
        Check(script.Disable() == ActionStatus.Ok && script.Closed && values.Count == 1 && script.Error != null);

        Reset();
        Check(Fixture("return function(r) if r('source') ~= 'openxr' or r('profile') ~= 'index' " +
            "or r('generation') ~= '7' or r('epoch') ~= '18446744073709551615' " +
            "or r('frame') ~= '1' or r('display_time') ~= 10000000001 or r('west') " +
            "or r('trigger') ~= 0 then return -1 end return 1 end") == ActionStatus.Ok);
        Offer(1);
        player.Refuse = true;
        try { Offer(2); throw new Exception("Missing player refusal"); }
        catch (InvalidOperationException) { Check(script.Closed); }
        Check(values.Count == 2 && values[0] == 1 && values[1] == 1 && phases[1] == ActionEvent.Cancelled);

        Reset();
        Check(Fixture("while true do end") == ActionStatus.CallbackFailed && error.Contains("budget"));
        Check(Fixture("return 1") == ActionStatus.CallbackFailed && error.Contains("action callback"));
        Failure("local old return function(r) if old then return old('trigger') end old=r return 0 end",
                "reader expired", 2);
        Reset();
        Check(Fixture("local old return function(r) if old then return old('trigger') end old=r return 0 end")
            == ActionStatus.Ok);
        Offer(1);
        input.Unbind();
        Check(script.Closed && values.Count == 1 && script.Error.Contains("reader expired"));
        Failure("return function(r) return r('rumble') end", "unknown action field", 1);
        Failure("return function(r) return r('trigger', 1) end", "expected one action field", 1);
        Failure("return function() while true do end end", "instruction budget", 1);
        Failure("return function() return 0/0 end", "finite number", 1);
        Failure("return function() local s='x' for i=1,24 do s=s..s end return #s end",
                "memory", 1);
        Check(script.Disable() == ActionStatus.Ok);
        input.Unbind();
        Console.WriteLine("Lua actions passed " + Environment.Version);
    }
}
