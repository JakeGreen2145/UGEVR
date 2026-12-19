using System;
using System.IO;
using UGEVR.Actions;
using UGEVR.Examples;

static partial class Program
{
    static void TravelExample(string path)
    {
        const string lf = "5869A3E53B643158F9C340F0BEBE107CC62747E43B4E0AE3E10FD66277D03456";
        const string crlf = "0537C2CCB056D0641F3BCCF70AB564C4E1BE5BFBA61342D2FDC69F1FB359CA82";
        const string file = "trigger-travel.lua";
        byte[] bytes = File.ReadAllBytes(path);
        string pin = Digest(bytes) == lf ? lf : crlf;
        Check(Digest(bytes) == pin);
        string root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path),
            @"..\..\build\LuaPose\" + Guid.NewGuid().ToString("N"))).FullName;

        // The host owns the display. Keep the report history separate from live state.
        double? display = null;
        phases.Clear();
        values.Clear();
        var origin = new ActionOrigin {
            Binding = ++serial, Source = ActionSource.OpenXR, Profile = ActionProfile.Index
        };
        Check(LuaActions.TriggerWithSettings(input, player, origin, Begin, StopHost, PublishLocal,
            "slider", file, bytes, pin, root, RunIfCurrent, (phase, value) => {
                Report(phase, value);
                display = value;
            }, out script, out error) == ActionStatus.Ok);
        Offer(1);
        Offer(2);
        Check(display == 75 && Directory.GetFiles(root).Length == 0);

        // An explicit owner edit cannot change the running script's snapshot.
        var store = new LuaSettingsStore(root, "slider/" + file, pin);
        store.Save(new LuaSettings(true, 200, 10));
        string record = Directory.GetFiles(root, "*.yaml")[0];
        string saved = File.ReadAllText(record);
        Offer(3);
        Check(display == 25 && phases.Count == 3 && phases[2] == ActionEvent.Sample);
        Console.WriteLine("Quarter travel before reload = {0} mm", display);

        LuaActions next;
        Check(script.ReloadTrusted(++serial, Rebind, bytes, pin, RunIfCurrent,
                                   out next, out error) == ActionStatus.Ok);
        Check(script.Closed && phases.Count == 4 && phases[3] == ActionEvent.Cancelled && display == 0);
        script = next;
        Offer(1);
        Check(phases[4] == ActionEvent.Admitted && display == 0);
        Offer(2);
        Check(display == -140);
        Offer(3);
        Check(display == -40 && phases.Count == 7 && phases[6] == ActionEvent.Sample);
        Console.WriteLine("Quarter travel after reload = {0} mm", display);

        // Withdrawal skips even the Lua cancellation. The owner clears the
        // display on closure and keeps the gameplay binding intact.
        int priorChecks = checks;
        approved = false;
        Offer(4);
        if (script.Closed) display = null;
        Check(!display.HasValue && script.Error != null && input.Bound);
        Check(checks == priorChecks + 1 && phases.Count == 7);
        approved = true;
        Offer(5);
        Check(script.Disable() == ActionStatus.Ok && checks == priorChecks + 1 && phases.Count == 7);
        Check(!display.HasValue && File.ReadAllText(record) == saved);
        Console.WriteLine("Revoked display cleared without a Lua callback on " + Environment.Version);
    }
}
