using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Ugevr;
using Debug = UnityEngine.Debug;

// Only the generated disposable scene contains this host. The actual probe has no startup hook.
public sealed class VisibilityPlayerHost : MonoBehaviour
{
    public Shader Unlit, Lit;

    void Start()
    {
        try
        {
            string context = Argument("--i59-context");
            string captures = Argument("--i59-captures");
            var profile = new Profile(context);
            VisibilityPassProbe.Run(captures, Unlit, Lit, profile.Game, profile.Build, profile.Load, profile.Unsave);
            Debug.Log("I59 fixture complete");
            Application.Quit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            Application.Quit(1);
        }
    }

    static string Argument(string key)
    {
        string value = null;
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != key) continue;
            if (value != null || i + 1 == args.Length || !Path.IsPathRooted(args[i + 1]))
                throw new ArgumentException("Invalid private fixture argument " + key);
            value = args[++i];
        }
        if (value == null) throw new ArgumentException("Missing private fixture argument " + key);
        return value;
    }

    sealed class Profile
    {
        const string Controller = "UGEVR.Controller.dll";
        readonly string deployment, store, expected;
        readonly Dictionary<string, string> pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly AuthoringVisibilityRecord record;
        internal readonly string Game, Build;

        internal Profile(string context)
        {
            var lines = File.ReadAllLines(context);
            if (lines.Length < 8) throw new InvalidDataException("Incomplete fixture context.");
            deployment = lines[0];
            store = lines[1];
            Game = lines[2];
            Build = lines[3];
            if (Game != "assigned:c38ef9a1-b179-48a5-b756-78f622713db9" ||
                Build != HashFile(typeof(VisibilityPlayerHost).Assembly.Location))
                throw new InvalidDataException("Invalid fixture game or running build.");
            string reviewed = Path.Combine(Path.GetDirectoryName(context), "visibility-before.yaml");
            if (HashFile(reviewed) != lines[4]) throw new InvalidDataException("Reviewed fixture rule changed.");
            expected = File.ReadAllText(reviewed);
            for (int i = 5; i < lines.Length; ++i)
            {
                string row = lines[i];
                if (!Regex.IsMatch(row, @"\A[0-9a-f]{64} [A-Za-z0-9_.-]+\z"))
                    throw new InvalidDataException("Malformed private controller pin.");
                string name = row.Substring(65);
                if (name == "." || name == "..") throw new InvalidDataException("Invalid pinned file name.");
                pins.Add(name, row.Substring(0, 64));
            }
            foreach (var name in new[] { Controller, "UGEVR.Controller.deps.json", "UGEVR.Controller.runtimeconfig.json" })
                if (!pins.ContainsKey(name)) throw new InvalidDataException("Incomplete private controller inventory.");
            // The offline runner verifies the exact YAML mapping. Build the same fixed fixture mapping
            // using the running renderer type; every use still compares fresh controller stdout.
            record = AuthoringVisibilityRecord.Read(new Dictionary<string, string>
            {
                { "schema_version", "1" }, { "kind", AuthoringVisibilityRecord.Kind },
                { "game_id", Game }, { "build_sha256", Build }, { "revision", "1" }, { "selector_revision", "1" },
                { "scene_name", "Visibility" }, { "path_count", "2" }, { "path_0", "Rig" }, { "path_1", "Body/Inner" },
                { "component_type", typeof(MeshRenderer).AssemblyQualifiedName }, { "mode", "hide_eye_color" }
            });
        }

        internal AuthoringVisibilityRecord Load()
        {
            return ReadOrUnsave(false) == expected ? record : null;
        }

        internal void Unsave() { ReadOrUnsave(true); }

        string ReadOrUnsave(bool unsave)
        {
            var leases = new List<FileStream>();
            try
            {
                if (Directory.GetDirectories(deployment).Length != 0 ||
                    Directory.GetFiles(deployment).Length != pins.Count)
                    throw new InvalidDataException("Private controller inventory changed.");
                using (var sha = SHA256.Create())
                foreach (var pin in pins)
                {
                    var file = File.Open(Path.Combine(deployment, pin.Key), FileMode.Open, FileAccess.Read, FileShare.Read);
                    leases.Add(file);
                    if (Hex(sha.ComputeHash(file)) != pin.Value)
                        throw new InvalidDataException("Private controller file changed: " + pin.Key);
                }
                return Invoke(unsave);
            }
            finally { foreach (var lease in leases) lease.Dispose(); }
        }

        string Invoke(bool unsave)
        {
            var stdout = new StringBuilder();
            bool truncated = false;
            using (var child = new Process())
            {
                child.StartInfo = new ProcessStartInfo("dotnet",
                    Quoted(Path.Combine(deployment, Controller)) + " selector visibility " +
                    (unsave ? "unsave --expected-revision 1" : "load") +
                    " --storage-root " + Quoted(store) + " --game-id " + Quoted(Game) + " --build-sha256 " + Quoted(Build));
                child.StartInfo.UseShellExecute = false;
                child.StartInfo.CreateNoWindow = true;
                child.StartInfo.RedirectStandardOutput = true;
                child.StartInfo.StandardOutputEncoding = Encoding.UTF8;
                child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null || truncated) return;
                    truncated = stdout.Length + e.Data.Length + 1 > 65536;
                    if (!truncated) stdout.Append(e.Data).Append('\n');
                };
                child.Start();
                child.BeginOutputReadLine();
                if (!child.WaitForExit(10000))
                {
                    // The external runner retains the entire fixture on any failure.
                    child.Kill();
                    child.WaitForExit();
                    throw new TimeoutException("I59 controller call timed out.");
                }
                child.WaitForExit();
                if (truncated || child.ExitCode != 0) throw new InvalidDataException("I59 controller call failed.");
                return stdout.ToString();
            }
        }

        static string Quoted(string value)
        {
            if (String.IsNullOrEmpty(value) || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 ||
                value.EndsWith("\\", StringComparison.Ordinal))
                throw new ArgumentException("Invalid private fixture path or identity.");
            return "\"" + value + "\"";
        }

        static string HashFile(string path)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(file));
        }

        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
    }
}
