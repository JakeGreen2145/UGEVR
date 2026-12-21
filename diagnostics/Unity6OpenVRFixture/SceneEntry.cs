using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ugevr;
using Scheduler = Ugevr.UnityD3D12Scheduler;

internal sealed class SceneEntry
{
    const string Plugin = "UgevrUnityD3D12.dll";
    const string Runtime = @"X:\UGEVR\private-runtime-candidates\SteamVR-il2cpp-provider-free";
    const string LoaderSha = "31F3FE4852266A8B01911505FF088259CEA7560AFEF361B6996CECADEFBA176A";
    const string OptIn = "-ugevr-d3d12-openvr-scene";

    [DllImport(Plugin, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr UgevrSceneOpen(string path);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern IntPtr UgevrSceneCurrent();
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrScenePace();
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneArm(IntPtr device, ref Scheduler.Frame frame);
    [StructLayout(LayoutKind.Sequential)]
    struct MirrorReceipt
    {
        internal uint Width, Height, PriorPresent, Present, AfterCopies, AfterRead, LeftFormat, RightFormat, Pid;
        internal ulong ProcessCreated, OpeningQpc, ClosingQpc, QpcFrequency;
    }

    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneObserve(out MirrorReceipt receipt);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneRead(uint eye, [Out] byte[] pixels, uint length);
    [DllImport(Plugin, ExactSpelling = true)]
    static extern int UgevrSceneClose();

    readonly string output, nonce;
    readonly Stopwatch deadline = Stopwatch.StartNew();
    UnityD3D12FixtureTextures textures;
    Scheduler.Frame frame;
    IntPtr compositor;
    UnityD3D12OpenVROwner.Binding binding;
    bool attempted, submitted, openAttempted;
    Stopwatch warmupPresentation;

    internal SceneEntry(string[] args)
    {
        Require(args.Length == 13 && args[1] == "-force-d3d12" && args[2] == "-screen-fullscreen" &&
            args[3] == "0" && args[4] == "-screen-width" && args[5] == "640" && args[6] == "-screen-height" &&
            args[7] == "480" && args[8] == "-logFile" && args[10] == OptIn &&
            args[11] == "-ugevr-openvr-nonce" && Regex.IsMatch(args[12], "\\A[0-9a-f]{32}\\z"), "exact Scene argv");
        nonce = args[12];
        Require(nonce == Env("UGEVR_OPENVR_FIXTURE_NONCE"), "fixture nonce");
        string scope = Full(Env("UGEVR_OPENVR_FIXTURE_SCOPE"));
        Require(Regex.IsMatch(Path.GetFileName(scope), "\\Aopenvr-[0-9a-f]{32}\\z"), "private scope name");
        Same(Env("UGEVR_OPENVR_FIXTURE_RUNTIME"), Runtime);
        Same(Env("VR_OVERRIDE"), Runtime);
        Same(Env("VR_PATHREG_OVERRIDE"), Path.Combine(scope, "openvrpaths.vrpath"));
        Same(Env("VR_CONFIG_PATH"), Path.Combine(scope, "config"));
        Same(Env("VR_LOG_PATH"), Path.Combine(scope, "logs"));
        string log = Full(args[9]);
        Require(Path.GetFileName(log) == "player.log", "private player log name");
        output = Path.Combine(Path.GetDirectoryName(log), "mirrors");
        for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
            Require(dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0, "ordinary mirror directory");
        Require(Directory.GetFileSystemEntries(output).Length == 0, "fresh mirror directory");
    }

    static string Env(string name) { return Environment.GetEnvironmentVariable(name); }

    static string Full(string path)
    {
        Require(!String.IsNullOrEmpty(path) && Path.IsPathRooted(path) &&
            String.Equals(Path.GetPathRoot(path), @"X:\", StringComparison.OrdinalIgnoreCase), "private absolute path");
        string normalized = Path.GetFullPath(path);
        Require(String.Equals(normalized, path, StringComparison.OrdinalIgnoreCase), "canonical private path");
        return normalized;
    }

    static void Same(string left, string right)
    {
        Require(String.Equals(Full(left), Full(right), StringComparison.OrdinalIgnoreCase), "private OpenVR paths");
    }

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    // Returns null while pending. Never drain or dispose this pair after queue
    // transfer. Even after an orderly shutdown, no consumer retirement is inferred.
    internal string Step()
    {
        var state = Scheduler.Read();
        if (deadline.Elapsed.TotalSeconds >= 20)
            throw new TimeoutException("Scene submission or mirror deadline");
        if (!attempted)
        {
            if (state.Generation == 0 || state.Result != Scheduler.Result.Ready) return null;
            frame = new Scheduler.Frame { Generation = state.Generation, Number = 16, Revision = 1 };
            Require(frame.Generation <= 254, "frame tag generation");
            textures = UnityD3D12FixtureTextures.Allocate(frame.Generation);
            Require(textures != null, "typed Scene textures");
            binding = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
            Require(binding.Device != IntPtr.Zero && binding.Queue != IntPtr.Zero, "v7 direct binding");

            string loader = Path.Combine(Runtime, "bin", "win64", "openvr_api.dll");
            // The independently admitted runtime envelope also pins this file
            // and client/server custody. These checks do not establish isolation.
            using (var file = new FileStream(loader, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
            {
                Require(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") == LoaderSha, "private loader bytes");
                openAttempted = true;
                compositor = UgevrSceneOpen(loader);
            }
            Require(compositor != IntPtr.Zero && UgevrScenePace() == 1, "private Scene or simulator pose refused");
            attempted = true;
            Require(textures.Queue(frame, compositor, UgevrSceneCurrent, _ => false, _ => false), "geometry ticket refused");
            return null;
        }
        Require(state.Generation == frame.Generation, "Scene generation changed");
        if (state.Outstanding) return null;
        if (state.InFlight)
        {
            Require(UgevrScenePace() == 1 && Scheduler.Poll(), "Scene pace or callback refused");
            return null;
        }
        if (!submitted)
        {
            var outcome = Scheduler.UgevrD3D12Outcome();
            Require(outcome.Frame.Generation == frame.Generation && outcome.Frame.Number == frame.Number &&
                outcome.Frame.Revision == frame.Revision, "wrong submit frame");
            UnityEngine.Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "UGEVR_D3D12_SCENE submit nonce={0} generation={1} frame={2} revision={3} status={4} transfer={5} left={6} right={7}",
                nonce, frame.Generation, frame.Number, frame.Revision, outcome.Status, outcome.Transfer, outcome.Left, outcome.Right));
            Require(state.Result == Scheduler.Result.Complete && outcome.Transfer == Scheduler.Result.Complete &&
                outcome.Status == Scheduler.Submission.Submitted && outcome.Left == 0 && outcome.Right == 0, "eye submission refused");
            submitted = true;

        }

        if (frame.Number == 16)
        {
            if (warmupPresentation == null) warmupPresentation = Stopwatch.StartNew();
            var actual = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
            Require(actual.Device == binding.Device && actual.Queue == binding.Queue, "Scene device or queue changed");
            var scored = frame;
            scored.Number = 17;
            int preparation = UgevrSceneArm(binding.Device, ref scored);
            if (preparation == 0 && warmupPresentation.Elapsed.TotalSeconds < 2) return null;
            if (preparation != 1)
            {
                Require(UgevrSceneClose() == 1, "Scene shutdown held");
                return preparation == 0 ? "SCENE_SUBMIT_ONLY no positive pre-submit baseline" :
                    "SCENE_SUBMIT_ONLY matched mirror setup refused";
            }

            Require(Scheduler.ParkWarmup(frame), "warmup custody transfer refused");
            // The prior canonical identities are still reserved and both
            // native and managed owners retain their original resources.
            textures = UnityD3D12FixtureTextures.Allocate(scored.Generation);
            Require(textures != null, "typed scored Scene textures");
            Require(UgevrScenePace() == 1, "scored Scene pace refused");
            frame = scored;
            submitted = false;
            Require(textures.Queue(frame, compositor, UgevrSceneCurrent, _ => false, _ => false), "scored geometry ticket refused");
            return null;
        }

        MirrorReceipt receipt;
        int result = UgevrSceneObserve(out receipt);
        if (result == 0) return null;
        Require(result != -2, "mirror copy custody held");
        if (result == 1)
        {
            Require(receipt.Width >= 6 && receipt.Width <= 2048 && receipt.Height >= 4 && receipt.Height <= 2048 &&
                receipt.Present > receipt.PriorPresent && receipt.Present == receipt.AfterCopies &&
                receipt.Present == receipt.AfterRead, "mirror bounds or bracket");
            var pixels = new byte[checked((int)(receipt.Width * receipt.Height * 4))];
            for (uint eye = 0; eye < 2; ++eye)
            {
                Require(UgevrSceneRead(eye, pixels, (uint)pixels.Length) == 1, "mirror eye read refused");
                Write(eye == 0 ? "left.rgba" : "right.rgba", pixels);
            }
            Write("scene.json", System.Text.Encoding.ASCII.GetBytes(String.Format(CultureInfo.InvariantCulture,
                "{{\"generation\":{0},\"frame\":{1},\"revision\":{2},\"present\":{3},\"width\":{4},\"height\":{5}," +
                "\"leftFormat\":{6},\"rightFormat\":{7},\"pid\":{8},\"processCreated\":{9},\"priorPresent\":{10}," +
                "\"afterCopies\":{11},\"afterRead\":{12},\"openingQpc\":{13},\"closingQpc\":{14},\"qpcFrequency\":{15}," +
                "\"independentAssociation\":false,\"consumerRetired\":false}}\n",
                frame.Generation, frame.Number, frame.Revision, receipt.Present, receipt.Width, receipt.Height,
                receipt.LeftFormat, receipt.RightFormat, receipt.Pid, receipt.ProcessCreated, receipt.PriorPresent,
                receipt.AfterCopies, receipt.AfterRead, receipt.OpeningQpc, receipt.ClosingQpc, receipt.QpcFrequency)));
        }
        Require(UgevrSceneClose() == 1, "Scene shutdown held");
        return result == 1 ? "SCENE_MIRROR_CAPTURED same-client only; consumer retirement unverified" :
            "SCENE_SUBMIT_ONLY mirror bracket or tags refused";
    }

    internal bool CloseAfterFailure()
    {
        if (!openAttempted) return true;
        var status = Scheduler.Read();
        return !status.Outstanding && !status.InFlight && UgevrSceneClose() == 1;
    }

    void Write(string name, byte[] bytes)
    {
        using (var stream = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes, 0, bytes.Length);
    }
}
