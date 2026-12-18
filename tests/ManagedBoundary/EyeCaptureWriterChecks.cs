using System;
using System.IO;
using System.Threading;
using Ugevr;

static class EyeCaptureWriterChecks
{
    public static void Run(Action<bool,string> check)
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        using var entered = new ManualResetEvent(false);
        using var release = new ManualResetEvent(false);
        int owner = Thread.CurrentThread.ManagedThreadId;
        int encoder = owner;
        bool fail = false;
        var writer = new EyeCaptureWriter((path, image) =>
        {
            encoder = Thread.CurrentThread.ManagedThreadId;
            File.WriteAllBytes(path, image.Pixels);
            if (image.Prefix == "eye-1")
            {
                entered.Set();
                if (!release.WaitOne(5000)) throw new TimeoutException();
                if (fail) throw new IOException("test failure");
            }
        });
        var images = new[] {new EyeSnapshot("eye-0", 1, 1, new byte[]{1,2,3}),
                            new EyeSnapshot("eye-1", 1, 1, new byte[]{4,5,6})};
        string FileAt(string path) => Path.Combine(directory, path);
        try
        {
            writer.Start(directory, "1", images, "receipt");
            check(entered.WaitOne(5000) && encoder != owner, "Worker encodes outside the owner thread");
            check(!writer.Ready(out _) && !File.Exists(FileAt("capture-1.json")), "Partial pair has no receipt");
            bool refused = false;
            try { writer.Start(directory, "2", images, "overlap"); }
            catch (InvalidOperationException) { refused = true; }
            check(refused, "No parallel capture batch");
            release.Set();
            check(writer.Ready(out var error, 5000) && error == null &&
                File.ReadAllText(FileAt("capture-1.json")) == "receipt" &&
                File.ReadAllBytes(FileAt("eye-0-1.png"))[0] == 1 &&
                File.ReadAllBytes(FileAt("eye-1-1.png"))[0] == 4, "Receipt follows both images");
            fail = true;
            writer.Start(directory, "2", images, "failure");
            check(writer.Ready(out error, 5000) && error.Contains("test failure") &&
                !File.Exists(FileAt("capture-2.json")) && Directory.GetFiles(directory, "*.tmp").Length == 0,
                "Encoder failure leaves no false completion or temporary file");
            fail = false;
            writer.Start(directory, "3", images, "retry");
            check(writer.Ready(out error, 5000) && error == null && File.Exists(FileAt("capture-3.json")),
                "Next capture succeeds after worker failure");
        }
        finally
        {
            release.Set();
            if (writer.Ready(out _, 5000)) Directory.Delete(directory, true);
        }
    }
}
