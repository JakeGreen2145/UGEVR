using System;
using System.Globalization;
using System.IO;
using System.Threading;
using UGEVR.Actions;
using UGEVR.Examples;

// Explicit host-side text panel. Bind to Console.In/Out only in a trusted
// editor between frames. The offline example supplies disposable text streams.
sealed class SettingsPanel
{
    readonly TextReader input;
    readonly TextWriter output;

    internal SettingsPanel(TextReader input, TextWriter output)
    {
        this.input = input;
        this.output = output;
    }

    int Number(string label, int current)
    {
        output.WriteLine("{0} [{1}]", label, current);
        int value;
        if (!Int32.TryParse(input.ReadLine(), NumberStyles.AllowLeadingSign,
                            CultureInfo.InvariantCulture, out value))
            throw new ArgumentException("Expected a whole number.");
        return value;
    }

    internal LuaSettings Draw(string name, LuaSettings current)
    {
        output.WriteLine("{0} | Invert (yes/no) [{1}]", name, current.Invert ? "yes" : "no");
        string toggle = input.ReadLine();
        if (toggle != "yes" && toggle != "no") throw new ArgumentException("Expected yes or no.");
        var draft = new LuaSettings(toggle == "yes", Number("Gain % (0..400)", current.GainPercent),
                                   Number("Offset mm (-2000..2000)", current.OffsetMm));
        output.WriteLine("Type save to apply on next activation.");
        return input.ReadLine() == "save" ? draft : null;
    }
}

static partial class Program
{
    static void PanelChecks(string parent, string file, byte[] bytes, string pin)
    {
        string root = Directory.CreateDirectory(Path.Combine(parent, "panel")).FullName;
        var view = new StringWriter();
        var edit = new SettingsPanel(new StringReader("yes\n200\n-25\nsave"), view);
        Reset();
        Check(WithSettings(root, "panel", file, bytes, pin) == ActionStatus.Ok);
        var first = script;
        Offer(1);
        var thread = new Thread(() => {
            string ignored;
            Check(first.EditSettings(edit.Draw, out ignored) == ActionStatus.WrongThread);
        });
        thread.Start();
        thread.Join();
        Check(view.ToString().Length == 0);
        foreach (var bad in new[] { "no\n401\n0", "no\n2.5\n0", "yes\n1\n-2001", "../bad" })
            Check(first.EditSettings(new SettingsPanel(new StringReader(bad), view).Draw,
                                     out error) == ActionStatus.Invalid);
        Check(first.EditSettings(new SettingsPanel(new StringReader("no\n1\n0\ncancel"), view).Draw,
                                 out error) == ActionStatus.Ok && Directory.GetFiles(root).Length == 0);
        Check(first.EditSettings(edit.Draw, out error) == ActionStatus.Ok);
        Offer(2);
        Check(values[1] == .75 && view.ToString().Contains("panel/" + file));
        Reset();
        Check(WithSettings(root, "panel", file, bytes, pin) == ActionStatus.Ok);
        Check(first.EditSettings(edit.Draw, out error) == ActionStatus.Expired);
        Offer(1); Offer(2);
        Check(values[1] == -1.5);
        string record = Directory.GetFiles(root)[0], original = File.ReadAllText(record);
        Check(script.EditSettings((name, shown) => {
            Check(!inside && shown.Invert && shown.GainPercent == 200 && shown.OffsetMm == -25);
            approved = false;
            return new LuaSettings(false, 0, 0);
        }, out error) == ActionStatus.Expired);
        bool drawn = false;
        Check(script.EditSettings((name, shown) => { drawn = true; return shown; }, out error)
              == ActionStatus.Expired && !drawn && File.ReadAllText(record) == original);
        Offer(3);
        Check(script.Closed && values.Count == 2);
        Reset();
        Console.WriteLine("Approved settings panel reopen and revocation passed " + Environment.Version);
    }
}
