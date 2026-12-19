using System;
using System.IO;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Reflection;
using Ugevr;
using UGEVR.Pose;

// Standalone owner harness. The embedded script receives only the existing
// pose registration point. It runs to completion before the first callback.
static class ExternalHost
{
    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    static PSObject Invoke(Runspace runspace, string script, object argument)
    {
        using (var ps = PowerShell.Create())
        {
            ps.Runspace = runspace;
            var output = ps.AddScript(script, true).AddArgument(argument).Invoke();
            if (ps.HadErrors) throw new InvalidOperationException(ps.Streams.Error[0].ToString());
            Check(output.Count == 1, "unexpected script output");
            return output[0];
        }
    }

    static T Get<T>(PSObject state, string name)
    {
        return (T)PSObject.AsPSObject(state.Properties[name].Value).BaseObject;
    }

    static void Match(PSObject state, int calls, ulong generation, ulong frame, double height)
    {
        var pose = Get<HeadPose>(state, "Latest");
        Check(Get<int>(state, "Calls") == calls && pose.Generation == generation && pose.Frame == frame &&
              pose.X == 2 && pose.Y == height && pose.Z == 3 && pose.Qx == 0 && pose.Qy == 0 &&
              pose.Qz == 0 && pose.Qw == 1, "script copy does not match owner");
        HeadPose expired = pose;
        Check(Get<PoseBorrow>(state, "Previous").TryRead(out expired) == PoseStatus.Expired &&
              expired.Generation == 0 && expired.Frame == 0 && expired.Y == 0, "late borrow");
    }

    static void Frame(FrameOwner owner, ulong generation, ulong frame, double y)
    {
        Check(owner.Publish(generation, frame, y) == 0 && owner.Code == 0, "owner publication");
    }

    static void Detach(Runspace runspace, PSObject state)
    {
        var result = Invoke(runspace, "$args[0].Client.Stop()", state);
        Check((PoseStatus)result.BaseObject == PoseStatus.Ok, "script detach");
    }

    static void Refuse(Runspace runspace, string script, OpenVrPoseHost session, PoseStatus expected)
    {
        try { Invoke(runspace, script, session); }
        catch (RuntimeException error) {
            Check(error.Message == "Pose registration refused (" + expected + ")", error.Message);
            return;
        }
        throw new InvalidOperationException("script should have refused " + expected);
    }

    static void Independent(FrameOwner owner, ulong frame, double height, PoseBorrow saved, Action beforeFrame)
    {
        PoseClient other;
        int calls = 0;
        Check(OpenVrPoseRegistration.Attach(owner.Host, delegate(PoseBorrow current) {
            HeadPose pose;
            Check(saved.TryRead(out pose) == PoseStatus.Expired, "script borrow revived during delivery");
            Check(current.TryRead(out pose) == PoseStatus.Ok && pose.Generation == 4 &&
                  pose.Frame == frame && pose.Y == height, "independent client");
            ++calls;
        }, out other) == PoseStatus.Ok, "owner slot not released");
        try {
            beforeFrame();
            Frame(owner, 4, frame, height);
            Check(calls == 1, "independent callback count");
        } finally { Check(other.Stop() == PoseStatus.Ok, "independent stop"); }
    }

    static PoseBorrow Run(Runspace runspace, FrameOwner owner, string script)
    {
        var session = owner.Host;
        Refuse(runspace, script, null, PoseStatus.Stopped);
        Frame(owner, 3, 10, 0);
        var first = Invoke(runspace, script, session);
        try {
            Check(Get<int>(first, "Calls") == 0, "replayed pre-subscription pose");
            Refuse(runspace, script, session, PoseStatus.Busy);
            Frame(owner, 3, 11, 1.25);
            Match(first, 1, 3, 11, 1.25);
            CheckModules();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Frame(owner, 3, 12, -2);
            Match(first, 2, 3, 12, -2);
            Frame(owner, 4, 1, 0.5);
            Match(first, 3, 4, 1, 0.5);
            Detach(runspace, first);
        } catch {
            Check(Get<PoseClient>(first, "Client").Stop() == PoseStatus.Ok, "first cleanup");
            throw;
        }
        Frame(owner, 4, 2, 7);
        Match(first, 3, 4, 1, 0.5);
        Console.WriteLine("PowerShell matched 3:11, 3:12, 4:1 and detached before 4:2");

        Independent(owner, 3, 8, Get<PoseBorrow>(first, "Previous"), () => Detach(runspace, first));
        var second = Invoke(runspace, script, session);
        try {
            Detach(runspace, first);
            Frame(owner, 4, 4, 9);
            Match(second, 1, 4, 4, 9);
            Match(first, 3, 4, 1, 0.5);
            Detach(runspace, second);
        } catch {
            Check(Get<PoseClient>(second, "Client").Stop() == PoseStatus.Ok, "second cleanup");
            throw;
        }
        Check(ReferenceEquals(session, owner.Host), "owner replaced");
        Console.WriteLine("Independent client matched 4:3, fresh script matched 4:4, stale script expired");
        return Get<PoseBorrow>(second, "Previous");
    }

    static void CheckModules()
    {
        bool publisher = false;
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
        {
            foreach (System.Diagnostics.ProcessModule module in process.Modules)
            {
                string name = module.ModuleName.ToLowerInvariant();
                Check(name != "openvr_api.dll" && name != "openxr_loader.dll" &&
                      name != "ugevr.openxr.dll" && name != "vrclient_x64.dll", "unexpected module " + name);
                if (name == "unityvrrenderbridge.dll")
                    publisher = String.Equals(module.FileName,
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name), StringComparison.OrdinalIgnoreCase);
            }
        }
        Check(publisher, "private pose exports not loaded");
    }

    static void Main()
    {
        Check(IntPtr.Size == 8 && typeof(OpenVrPoseHost).Assembly != typeof(OpenVrPoseRegistration).Assembly,
              "requires separate x64 owner and external client");
        string source;
        using (var input = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Observe.ps1")))
            source = input.ReadToEnd();
        var owner = new FrameOwner();
        try {
            PoseBorrow saved;
            var prior = Runspace.DefaultRunspace;
            using (var runspace = RunspaceFactory.CreateRunspace())
            {
                runspace.ThreadOptions = PSThreadOptions.UseCurrentThread;
                runspace.Open();
                Runspace.DefaultRunspace = runspace;
                try { saved = Run(runspace, owner, source); }
                finally { Runspace.DefaultRunspace = prior; }
            }
            Independent(owner, 5, 10, saved, () => {});
            CheckModules();
            Console.WriteLine("Independent client matched 4:5 after runspace disposal");
        } finally { owner.Close(); }
    }
}
