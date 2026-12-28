using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class StoredAttachmentCli
{
    public const string EntryPoint = "UGEVR.Controller.dll";
    readonly string deployment, store, game, build;
    readonly Dictionary<string, string> pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public StoredAttachmentCli(string[] context)
    {
        if (context.Length < 7) throw new FormatException("Incomplete controller deployment pins.");
        deployment = context[0];
        store = context[1];
        game = context[2];
        build = context[3];
        for (int i = 4; i < context.Length; i++)
        {
            string row = context[i];
            if (!Regex.IsMatch(row, @"\A[0-9a-f]{64} [A-Za-z0-9_.-]+\z"))
                throw new FormatException("Malformed controller deployment pin.");
            string name = row.Substring(65);
            if (name == "." || name == ".." || pins.ContainsKey(name))
                throw new FormatException("Invalid or duplicate controller deployment pin.");
            pins.Add(name, row.Substring(0, 64));
        }
        foreach (string name in new[] { EntryPoint, "UGEVR.Controller.deps.json", "UGEVR.Controller.runtimeconfig.json" })
            if (!pins.ContainsKey(name)) throw new FormatException("Missing controller deployment pin: " + name);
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
        var leases = new List<FileStream>();
        try
        {
            if (Directory.GetDirectories(deployment).Length != 0 ||
                Directory.GetFiles(deployment).Length != pins.Count)
                throw new InvalidDataException("Controller deployment inventory differs from its pins.");
            using (var sha = SHA256.Create())
            {
                foreach (var pin in pins)
                {
                    // Hold the verified Windows file handles through process exit.
                    var lease = File.Open(Path.Combine(deployment, pin.Key), FileMode.Open, FileAccess.Read, FileShare.Read);
                    leases.Add(lease);
                    string actual = BitConverter.ToString(sha.ComputeHash(lease)).Replace("-", "").ToLowerInvariant();
                    if (actual != pin.Value)
                        throw new InvalidDataException("Controller deployment hash mismatch: " + pin.Key);
                }
            }
            return Execute(action, options);
        }
        finally
        {
            foreach (var lease in leases) lease.Dispose();
        }
    }

    string Execute(string action, string options)
    {
        var output = new StringBuilder();
        bool oversized = false;
        using (var process = new Process())
        {
            process.StartInfo = new ProcessStartInfo("dotnet", Arg(Path.Combine(deployment, EntryPoint)) +
                " attachment " + action +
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
