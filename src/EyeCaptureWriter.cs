using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr
{
    internal sealed class EyeSnapshot
    {
        internal readonly string Prefix;
        internal readonly int Width, Height;
        internal readonly byte[] Pixels;

        internal EyeSnapshot(string prefix, int width, int height, byte[] pixels)
        {
            if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 3))
                throw new ArgumentException("Expected packed RGB24 pixels.");
            Prefix = prefix;
            Width = width;
            Height = height;
            Pixels = pixels;
        }
    }

    // Only the Unity thread starts and retires workers. A busy writer leaves the
    // next request marker in place, bounding memory to one set of snapshots.
    internal sealed class EyeCaptureWriter
    {
        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        static extern int WriteEyePng([MarshalAs(UnmanagedType.LPWStr)] string path,
            [In] byte[] pixels, int length, int width, int height);

        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        static extern int WriteDeferredMirrorCapture(ulong ticket);

        static void Encode(string path, EyeSnapshot image)
        {
            try
            {
                if (WriteEyePng(path, image.Pixels, image.Pixels.Length, image.Width, image.Height) >= 0) return;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { }
            StoredPng.Write(path, image);
        }

        readonly Action<string, EyeSnapshot> encode;
        Thread worker;
        string failure;

        internal EyeCaptureWriter() : this(Encode) {}
        internal EyeCaptureWriter(Action<string, EyeSnapshot> encode) { this.encode = encode; }

        internal bool Ready(out string error, int waitMilliseconds = 0)
        {
            error = null;
            if (worker == null) return true;
            if (!worker.Join(waitMilliseconds)) return false;
            worker = null;
            error = failure;
            failure = null;
            return true;
        }

        internal void WriteImage(string path, EyeSnapshot image)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                encode(temporary, image);
                File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal void Start(string directory, string frame, EyeSnapshot[] images, string receipt, ulong mirrorTicket = 0)
        {
            if (worker != null) throw new InvalidOperationException("Capture still pending.");
            var next = new Thread(delegate()
            {
                string temporary = null;
                try
                {
                    if (mirrorTicket != 0)
                    {
                        int result = WriteDeferredMirrorCapture(mirrorTicket);
                        if (result != 0) throw new IOException("Mirror capture failed: " + result);
                    }
                    foreach (var image in images)
                    {
                        var path = Path.Combine(directory, image.Prefix + "-" + frame + ".png");
                        WriteImage(path, image);
                    }
                    var marker = Path.Combine(directory, "capture-" + frame + ".json");
                    temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllText(temporary, receipt);
                    File.Move(temporary, marker);
                    temporary = null;
                }
                catch (ThreadAbortException)
                {
#if !NETCOREAPP
                    try { Thread.ResetAbort(); } catch {}
#endif
                }
                catch (Exception error) { failure = "frame=" + frame + " " + error.Message; }
                finally
                {
                    if (temporary != null) try { File.Delete(temporary); } catch {}
                }
            });
            next.IsBackground = true;
            next.Start();
            worker = next;
        }
    }
}
