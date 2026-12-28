using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Ugevr;
using UGEVR.Examples;
using UGEVR.Pose;

static class Program
{
    static void Check(bool ok, string step)
    {
        if (!ok) throw new Exception(step);
    }

    static string Digest(byte[] source)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
    }

    static void Main(string[] args)
    {
        Check(typeof(LuaPose).Assembly != typeof(OpenVrPoseHost).Assembly, "consumer isolation");
        SettingsChecks.Run(args[1]);
        var owner = new FrameOwner();
        var host = owner.Host;
        var height = File.ReadAllBytes(args[0]);
        var pin = Digest(height);
        Check(pin == "EAB28413B4927C33CEACCB6275BD95A09787FB5365DECC0C24132914ACCA10F9" ||
              pin == "20297C44629FF61E68348FAC044F1E65D0F8812D640DA876B6B780764F4D8228", "height fixture");
        LuaPose client, next;
        string error;
        ulong generation, frame;
        double value;
        Check(owner.Publish(1, 1, 1) == 0, "disabled");
        Check(LuaPose.TriggerTrusted(null, "demo", "height.lua", height, pin, out client, out error)
              == PoseStatus.Stopped, "host unavailable");
        var changed = (byte[])height.Clone();
        changed[0]++;
        Check(LuaPose.TriggerTrusted(host, "demo", "height.lua", changed, pin, out client, out error)
              == PoseStatus.Invalid && client == null && error.Contains("unapproved"), "source mismatch");
        Check(LuaPose.TriggerTrusted(host, "demo", "height.lua", height, pin, out client, out error)
              == PoseStatus.Ok, "manual");
        Check(client.Read(out generation, out frame, out value, out error) == PoseStatus.Stopped, "no sample");
        var invalid = Encoding.ASCII.GetBytes("return (");
        Check(LuaPose.TriggerTrusted(host, "demo", "bad.lua", invalid, Digest(invalid), out next, out error)
              == PoseStatus.Busy && next == null, "slot admission precedes Lua");
        PoseStatus stop = PoseStatus.Ok, trigger = PoseStatus.Ok;
        var worker = new Thread(new ThreadStart(delegate {
            LuaPose rejected;
            string why;
            stop = client.Disable();
            trigger = LuaPose.TriggerTrusted(host, "demo", "bad.lua", invalid, Digest(invalid), out rejected, out why);
        }));
        worker.Start();
        Check(worker.Join(3000) && stop == PoseStatus.WrongThread && trigger == PoseStatus.WrongThread, "owner");
        for (ulong i = 2; i <= 42; i += 2)
        {
            Check(owner.Publish(1, i, 1.5) == 0 && owner.Publish(1, i+1, 1.75) == 0 &&
                  client.Read(out generation, out frame, out value, out error) == PoseStatus.Ok &&
                  generation == 1 && frame == i+1 && value == 0.25 && host.LastCallbackNanoseconds >= 0, "height");
            Check(client.ReloadTrusted(height, pin, out next, out error) == PoseStatus.Ok, "reload");
            Check(client.Disable() == PoseStatus.Stopped, "retired object");
            client = next;
        }
        Check(client.ReloadTrusted(changed, pin, out next, out error) == PoseStatus.Invalid && next == null,
              "reload approval");
        Check(LuaPose.TriggerTrusted(host, "demo", "bad.lua", invalid, Digest(invalid), out client, out error)
              == PoseStatus.CallbackFailed && client == null && error.Contains("demo/bad.lua:1"), "load failure");

        foreach (string text in new[] {
            "local old return function(read) old=old or read return old() end",
            "return function() while true do end end",
            "return function() return 1 end" })
        {
            var source = Encoding.ASCII.GetBytes(text);
            string digest = Digest(source);
            Check(LuaPose.TriggerTrusted(host, "demo", "test.lua", source, digest, out client, out error)
                  == PoseStatus.Ok, "registration after failure");
            bool slow = text.Contains("while"), stale = text.Contains("old");
            if (!slow) Check(owner.Publish(1, 50, 1) == 0, "first frame");
            Check(owner.Publish(stale || slow ? 1UL : 2UL, 51, 1) == (int)PoseStatus.CallbackFailed &&
                  owner.Code != 0, "bridge retired failed callback");
            Check(client.Read(out generation, out frame, out value, out error) == PoseStatus.CallbackFailed &&
                  frame == 51 && generation == (stale || slow ? 1UL : 2UL) && value == 0 &&
                  error.Contains("demo/test.lua") && error.Contains(digest) &&
                  error.Contains(slow ? "instruction budget" : stale ? "pose read failed (-6)" : "generation changed"),
                  "attribution");
            Console.WriteLine(error);
            Check(LuaPose.TriggerTrusted(host, "demo", "height.lua", height, pin, out next, out error)
                  == PoseStatus.Ok, "new host ticket");
            Check(client.Disable() == PoseStatus.Ok && owner.Publish(2, 52, 1) == 0 &&
                  next.Read(out generation, out frame, out value, out error) == PoseStatus.Ok &&
                  generation == 2 && frame == 52, "stale cleanup left replacement intact");
            Check(next.Disable() == PoseStatus.Ok, "detach");
        }
        var session = new LuaSessionScript();
        session.Review("demo", "height.lua", height, pin);
        Check(!session.Execute(host, "lua-load", Digest(changed), out error), "session refuses an unreviewed digest");
        Check(session.Execute(host, "lua-load", pin.ToLowerInvariant(), out error) && owner.Publish(3, 60, 1) == 0,
            "session starts the reviewed Lua");
        Check(!session.Execute(host, "lua-reload", Digest(changed), out error) &&
            session.Execute(host, "lua-status", null, out error) && error == "Ok", "refused reload preserves Lua");
        ((IEyeResizeListener)session).OnEyeResize(host, 3, 5);
        Check(session.Execute(host, "lua-status", null, out error) && error == "Waiting for pose" &&
            owner.Publish(5, 1, 1) == 0, "eye resize invalidates the old observation and preserves the active VM");
        session.Review("demo", "bad.lua", invalid, Digest(invalid));
        Check(!session.Execute(host, "lua-reload", Digest(invalid), out error) && error.Contains("bad.lua") &&
            session.Execute(host, "lua-status", null, out error) && error == "Ok" && owner.Publish(5, 2, 1) == 0,
            "bad approved source preserves the previous VM, observation and callback");
        session.Review("demo", "height.lua", height, pin);
        Check(session.Execute(host, "lua-reload", pin, out error) &&
            session.Execute(host, "lua-status", null, out error) && error == "Waiting for pose",
            "approved session reload starts with fresh Lua state");
        Check(session.Execute(host, "lua-disable", null, out error) &&
            session.Execute(host, "lua-disable", null, out error), "session disable releases the slot");
        Check(LuaPose.TriggerTrusted(host, "demo", "height.lua", height, pin, out client, out error)
              == PoseStatus.Ok, "last registration");
        owner.Close();
        Check(client.Disable() == PoseStatus.Ok && LuaPose.TriggerTrusted(host, "demo", "height.lua",
              height, pin, out next, out error) == PoseStatus.Stopped, "host closed first");
        Console.WriteLine("Shipping Lua pose adapter passed on CLR " + Environment.Version);
    }
}
