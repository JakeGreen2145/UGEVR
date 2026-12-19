using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Ugevr;
using Valve.VR;
using Output = Ugevr.OpenVrActionFeedback;

static class Checks
{
    static int checks, calls;
    static long now;
    static string fault;
    static CVRInput input;
    static CVRSystem system;
    static GamepadFeedbackContext context;
    static Output.Selection selection;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        checks++;
    }

    static IVRInput Input()
    {
        var table = new IVRInput();
        table.GetActionSetHandle = delegate(IntPtr path, ref ulong handle)
        {
            handle = Marshal.PtrToStringAnsi(path) == "/actions/owned" ? 10ul : 0;
            return EVRInputError.None;
        };
        table.GetActionHandle = delegate(IntPtr path, ref ulong handle)
        {
            string name = Marshal.PtrToStringAnsi(path);
            handle = name == "/actions/owned/out/l" ? 11ul :
                name == "/actions/owned/out/r" && fault != "action" ? 12ul : 0;
            return fault == "lookup" ? EVRInputError.NameNotFound : EVRInputError.None;
        };
        table.GetInputSourceHandle = delegate(IntPtr path, ref ulong handle)
        {
            string name = Marshal.PtrToStringAnsi(path);
            handle = name == "/user/hand/left" ? 21ul :
                name == "/user/hand/right" ? (fault == "alias" ? 21ul : 22ul) : 0;
            return EVRInputError.None;
        };
        table.GetActionOrigins = (set, action, origins, count) =>
        {
            if (set != 10 || count != 16) return EVRInputError.InvalidParam;
            origins[0] = fault == "unbound" ? 0 : action + 20;
            if (fault == "ambiguous") origins[1] = 33;
            return EVRInputError.None;
        };
        table.GetOriginTrackedDeviceInfo = delegate(ulong origin, ref InputOriginInfo_t info, uint size)
        {
            if (size != Marshal.SizeOf(typeof(InputOriginInfo_t))) return EVRInputError.InvalidParam;
            info.devicePath = fault == "origin" ? 21 : origin - 10;
            info.trackedDeviceIndex = fault == "index" ? 1u : (uint)(origin - 30);
            return EVRInputError.None;
        };
        table.TriggerHapticVibrationAction = (action, start, duration, hz, amplitude, source) =>
        {
            calls++;
            bool left = action == 11 && source == 21 && hz == 80 && amplitude == .25f;
            bool right = action == 12 && source == 22 && hz == 160 && amplitude == .875f;
            Check(start == 0 && duration == .1f && (calls == 2 ? right : left), "ABI pulse " + calls);
            return fault == "reject" ? EVRInputError.WrongType : EVRInputError.None;
        };
        return table;
    }

    static IVRSystem SystemTable()
    {
        var table = new IVRSystem();
        table.GetTrackedDeviceIndexForControllerRole = role => role == ETrackedControllerRole.LeftHand ? 1u : 2u;
        table.GetControllerRoleForTrackedDeviceIndex = i => i == 1 || fault == "role" ?
            ETrackedControllerRole.LeftHand : ETrackedControllerRole.RightHand;
        table.GetTrackedDeviceClass = i => ETrackedDeviceClass.Controller;
        table.IsTrackedDeviceConnected = i => i == 1 || fault != "disconnect";
        table.GetStringTrackedDeviceProperty = delegate(uint i, ETrackedDeviceProperty key,
            StringBuilder value, uint size, ref ETrackedPropertyError error)
        {
            if (key != ETrackedDeviceProperty.Prop_SerialNumber_String || size != 257) return 0;
            if (i == 2 && fault == "mid-read") fault = "left-replaced";
            value.Append(i == 1 ? (fault == "left-replaced" ? "Y" : "L") : fault == "serial" ? "X" : "R");
            return 2;
        };
        table.IsInputAvailable = () =>
        {
            if (fault == "late") context.Focused = false;
            return fault != "input";
        };
        return table;
    }

    static Output Create(Output.Selection chosen)
    {
        return new Output(input, system, chosen, s => fault != "revoked" && s.Context.Session == 5,
            () => context, () => now);
    }

    static bool Left(IOwnedFeedbackOutput output)
    {
        return output.Pulse(FeedbackHand.Left, .25f, 80, 100);
    }

    static void Refuse(Output.Selection chosen, string name)
    {
        int before = calls;
        Check(!Left(Create(chosen)) && calls == before, name);
    }

    static void Run()
    {
        context = new GamepadFeedbackContext { Enabled = true, Focused = true, Session = 5, Source = 6, DeviceId = 7 };
        selection = new Output.Selection {
            Mode = Output.Policy.FiniteWithoutCancellation, Context = context, SetPath = "/actions/owned", Set = 10,
            Left = new Output.Route { ActionPath = "/actions/owned/out/l", Action = 11,
                SourcePath = "/user/hand/left", Source = 21, Index = 1, Serial = "L" },
            Right = new Output.Route { ActionPath = "/actions/owned/out/r", Action = 12,
                SourcePath = "/user/hand/right", Source = 22, Index = 2, Serial = "R" }
        };
        var output = Create(selection);
        Check(Left(output) && calls == 1, "left");
        Check(!output.Stop(FeedbackHand.Left) && output.Stop(FeedbackHand.Right), "no cancellation");
        Check(output.Pulse(FeedbackHand.Right, .875f, 160, 100) && calls == 2, "independent right");
        now = (Stopwatch.Frequency + 9) / 10 - 1;
        Check(!Left(output) && output.Last == Output.Result.ReplacementUnsupported && calls == 2, "overlap");
        now++;
        Check(output.Stop(FeedbackHand.Left) && Left(output) && calls == 3, "deadline");
        now *= 2;
        fault = "serial";
        Check(!Left(output) && output.Last == Output.Result.PairChanged, "replacement after admission");
        fault = "";
        Check(!Left(output) && calls == 3, "terminal");

        var s = selection;
        s.Mode = Output.Policy.Disabled; Refuse(s, "default");
        s = selection; s.Left.Source = 0; Refuse(s, "unrestricted");
        s = selection; s.Left.Action = 0; Refuse(s, "zero action");
        s = selection; s.Set = 0; Refuse(s, "zero set");
        s = selection; s.Right.Source = 21; Refuse(s, "duplicate source");
        s = selection; s.Right.Action = 11; Refuse(s, "duplicate action");
        s = selection; s.Left.SourcePath = s.Right.SourcePath; Refuse(s, "wrong source");
        s = selection; s.Left.ActionPath += "\0bad"; Refuse(s, "embedded nul");
        s = selection; s.Left.Serial = "R"; Refuse(s, "duplicate serial");
        context.Source++; Refuse(selection, "source"); context = selection.Context;
        context.Session++; Refuse(selection, "session"); context = selection.Context;
        context.DeviceId++; Refuse(selection, "slot"); context = selection.Context;
        context.InMenu = true; Refuse(selection, "menu"); context = selection.Context;
        context.Enabled = false; Refuse(selection, "disabled"); context = selection.Context;
        foreach (string name in new[] { "action", "lookup", "alias", "unbound", "ambiguous", "origin",
            "index", "role", "disconnect", "mid-read", "input", "revoked", "late" })
        {
            fault = name;
            Refuse(selection, name);
            context = selection.Context;
        }
        fault = "";
        output = Create(selection);
        foreach (float value in new[] { float.NaN, float.PositiveInfinity, 0f, -1f, 1.01f })
            Check(!output.Pulse(FeedbackHand.Left, value, 80, 100), "amplitude");
        Check(!output.Pulse(FeedbackHand.Left, .25f, 160, 100) &&
            !output.Pulse(FeedbackHand.Left, .25f, 80, 101) &&
            !output.Pulse((FeedbackHand)2, .25f, 160, 100) && !output.Stop((FeedbackHand)2) && calls == 3, "limits");
        fault = "reject";
        Check(!Left(output) && output.Error == EVRInputError.WrongType && !output.Stop(FeedbackHand.Left) &&
            !Left(output) && calls == 4, "runtime refusal without retry");
    }

    static void Main()
    {
        var i = Input();
        var s = SystemTable();
        IntPtr ip = Marshal.AllocHGlobal(Marshal.SizeOf(i));
        IntPtr sp = Marshal.AllocHGlobal(Marshal.SizeOf(s));
        try
        {
            Marshal.StructureToPtr(i, ip, false);
            Marshal.StructureToPtr(s, sp, false);
            input = new CVRInput(ip);
            system = new CVRSystem(sp);
            Run();
            Console.WriteLine("OpenVR action feedback: {0} offline checks passed", checks);
        }
        finally
        {
            GC.KeepAlive(i);
            GC.KeepAlive(s);
            Marshal.FreeHGlobal(ip);
            Marshal.FreeHGlobal(sp);
        }
    }
}
