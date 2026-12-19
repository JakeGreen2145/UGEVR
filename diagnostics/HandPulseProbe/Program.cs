using System.Diagnostics;
using Valve.VR;

if (!OperatingSystem.IsWindows() || !args.SequenceEqual(new[] { "--send-isolated-pattern" }))
{
    Console.Error.WriteLine("Requires Windows and --send-isolated-pattern");
    return 2;
}

try
{
    string repo = Path.GetFullPath("../../../../..", AppContext.BaseDirectory);
    Isolation Read() => Isolation.ReadSession(repo, Environment.GetEnvironmentVariable);
    var session = Read();
    using var server = Process.GetProcessesByName("vrserver").Single();
    var started = server.StartTime;
    bool StillIsolated()
    {
        if (session != Read() || server.HasExited) return false;
        using var current = Process.GetProcessesByName("vrserver").Single();
        return current.Id == server.Id && current.StartTime == started &&
            string.Equals(current.MainModule.FileName, Path.Combine(session.Runtime, "bin", "win64", "vrserver.exe"),
                          StringComparison.OrdinalIgnoreCase);
    }

    string startup = $"startup with PID={server.Id}, config={session.Config},";
    if (!StillIsolated() || !File.ReadLines(Path.Combine(session.Logs, "vrserver.txt")).Any(line => line.Contains(startup)))
        throw new InvalidOperationException("No matching running isolated server");

    var error = EVRInitError.None;
    var system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
    if (error != EVRInitError.None || system == null) throw new InvalidOperationException($"OpenVR initialization failed ({error})");
    try
    {
        return Stimulus.Run(system, StillIsolated, Console.Out) ? 0 : 1;
    }
    finally { OpenVR.Shutdown(); }
}
catch (Exception e)
{
    Console.Error.WriteLine($"Probe stopped: {e.Message}");
    return 1;
}
