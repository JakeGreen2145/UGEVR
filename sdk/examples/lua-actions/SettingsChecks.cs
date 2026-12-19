using System;
using System.IO;
using System.Text;
using UGEVR.Actions;
using UGEVR.Examples;

static partial class Program
{
    const string AdjustedLf = "2E9EFA6C0CB3479AA5B6FAD8E8C0CF474C31D230F8B471C2FABD0FD8AF2C3043";
    const string AdjustedCrLf = "AF5EB07D492515625819B7B69F8D215DB62B1668EDF5897D2C60FD2853AD68FC";

    static ActionStatus WithSettings(string root, string profile, string file, byte[] bytes, string pin)
    {
        values.Clear();
        phases.Clear();
        return LuaActions.TriggerWithSettings(input, player,
            new ActionOrigin { Binding = ++serial, Source = ActionSource.OpenXR, Profile = ActionProfile.Index },
            Begin, StopHost, PublishLocal, profile, file, bytes, pin, root, RunIfCurrent, Report,
            out script, out error);
    }

    static void SettingsChecks(string path)
    {
        const string file = "adjusted-trigger.lua";
        string root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path),
            @"..\..\build\LuaPose\" + Guid.NewGuid().ToString("N"))).FullName;
        var bytes = File.ReadAllBytes(path);
        string pin = Digest(bytes) == AdjustedLf ? AdjustedLf : AdjustedCrLf;
        Check(Digest(bytes) == pin);
        PanelChecks(root, file, bytes, pin);
        int before = starts;
        Check(WithSettings(root, "demo.", file, bytes, pin) == ActionStatus.Invalid);
        Check(WithSettings(root, "demo", "../test.lua", bytes, pin) == ActionStatus.Invalid);
        Check(WithSettings(null, "demo", file, bytes, pin) == ActionStatus.Invalid);
        Check(WithSettings(root, "demo", file, bytes, "wrong") == ActionStatus.Invalid);
        approved = false;
        Check(WithSettings(root, "demo", file, bytes, pin) == ActionStatus.Expired && starts == before);
        approved = true;
        Check(WithSettings(".", "demo", file, bytes, pin) == ActionStatus.Invalid && script == null);
        Check(WithSettings(root, "demo", file, bytes, pin) == ActionStatus.Ok);
        Offer(1); Offer(2);
        Check(values[1] == .75 && Directory.GetFiles(root).Length == 0);

        // Only this controlled fixture edits settings, through the existing owner store.
        var store = new LuaSettingsStore(root, "demo/" + file, pin);
        store.Save(new LuaSettings(true, 200, -500));
        string record = Directory.GetFiles(root, "*.yaml")[0];
        string original = File.ReadAllText(record);
        Offer(3);
        Check(values[2] == .25); // activation snapshot, no disk refresh inside a callback
        LuaActions next;
        Check(script.ReloadTrusted(++serial, Rebind, bytes, pin, RunIfCurrent, out next, out error) == ActionStatus.Ok);
        script = next;
        Offer(1); Offer(2);
        Check(values.Count == 6 && phases[3] == ActionEvent.Cancelled && values[5] == -1.5);
        Check(File.ReadAllText(record) == original);

        Reset();
        Check(WithSettings(root, "Demo", file, bytes, pin) == ActionStatus.Ok);
        Offer(1); Offer(2);
        Check(values[1] == .75 && Directory.GetFiles(root).Length == 1);
        Reset();
        string wrongRecord = Path.Combine(root, Digest(Encoding.ASCII.GetBytes("Demo/" + file)) + ".yaml");
        File.Copy(record, wrongRecord);
        Check(WithSettings(root, "Demo", file, bytes, pin) == ActionStatus.Invalid &&
              script == null && error.Contains("mismatch") && input.Bound);

        var changed = Encoding.ASCII.GetBytes("return function() return 42 end");
        Check(WithSettings(root, "demo", file, changed, Digest(changed)) == ActionStatus.Invalid);
        Check(WithSettings(root, "demo", file, bytes, pin) == ActionStatus.Ok);
        Offer(1);
        File.WriteAllText(record, original.Replace("gain_percent: 200", "gain_percent: 0200"));
        Check(script.ReloadTrusted(++serial, Rebind, bytes, pin, RunIfCurrent, out next, out error)
              == ActionStatus.Invalid && script.Closed && next == null && error.Contains("Noncanonical"));
        Check(File.ReadAllText(record).Contains("0200"));

        Reset();
        Check(WithSettings(root, "fresh", file, bytes, pin) == ActionStatus.Ok);
        int prepared = preparations;
        Check(script.ReloadTrusted(++serial, Rebind, changed, Digest(changed), RunIfCurrent,
                                   out next, out error) == ActionStatus.Invalid);
        Check(script.Closed && next == null && preparations == prepared);

        Reset();
        var probe = Encoding.ASCII.GetBytes(
            "local old return function(r,s) if s==old then return -1 end old=s " +
            "if s.invert~=true or s.gain_percent~=150 or s.offset_mm~=-125 then return -2 end return 1 end");
        new LuaSettingsStore(root, "demo/typed.lua", Digest(probe)).Save(new LuaSettings(true, 150, -125));
        Check(WithSettings(root, "demo", "typed.lua", probe, Digest(probe)) == ActionStatus.Ok);
        Offer(1); Offer(2);
        Check(script.Disable() == ActionStatus.Ok && values.Count == 3 &&
              values[0] == 1 && values[1] == 1 && values[2] == 1);

        foreach (string key in new[] { "invert", "extra" }) {
            Reset();
            var write = Encoding.ASCII.GetBytes("return function(r,s) s." + key + "=false return 0 end");
            Check(WithSettings(root, "demo", "write.lua", write, Digest(write)) == ActionStatus.Ok);
            Offer(1);
            Check(script.Closed && script.Error.Contains("read-only") && values.Count == 0 && input.Bound);
        }
        Reset();
        Check(Fixture("return function(r,s) if s==nil then return 1 end return 0 end") == ActionStatus.Ok);
        Offer(1);
        Check(values[0] == 1);
        Console.WriteLine("Read-only Lua action settings passed " + Environment.Version);
    }
}
