using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class StoredAttachmentCli
{
    readonly string cli, store, game, build;

    public StoredAttachmentCli(string cli, string store, string game, string build)
    {
        this.cli = cli;
        this.store = store;
        this.game = game;
        this.build = build;
    }

    static string Arg(string value)
    {
        if (String.IsNullOrEmpty(value) || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 ||
            value.EndsWith("\\", StringComparison.Ordinal))
            throw new ArgumentException("Invalid fixture CLI argument.");
        return "\"" + value + "\"";
    }

    public string Resolve()
    {
        return Run("resolve", "--rule-revision 1 --calibration-revision 1");
    }

    public string Run(string action, string options)
    {
        var output = new StringBuilder();
        bool oversized = false;
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo("dotnet", Arg(cli) + " attachment " + action +
                " --storage-root " + Arg(store) + " --game-id " + Arg(game) + " --build-sha256 " + Arg(build) +
                " --selector-revision 1 " + options);
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
                if (e.Data == null || oversized) return;
                oversized = output.Length + e.Data.Length + 1 > 65536;
                if (!oversized) output.Append(e.Data).Append('\n');
            };
            process.Start();
            process.BeginOutputReadLine();
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                process.WaitForExit();
                throw new TimeoutException("Attachment controller timed out.");
            }
            process.WaitForExit();
            if (oversized) throw new FormatException("Oversized controller response.");
            if (process.ExitCode == 2 && action == "resolve")
            {
                if (!Regex.IsMatch(output.ToString(), @"\Aerror: ""[^\r\n]+""\n\z"))
                    throw new FormatException("Unexpected controller refusal.");
                return null;
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException("Attachment controller failed: " + output);
            return output.ToString();
        }
    }
}
