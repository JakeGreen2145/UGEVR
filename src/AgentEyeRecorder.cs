using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Ugevr
{
    internal sealed class AgentClip
    {
        internal readonly int Seconds, Fps, Width;
        internal readonly bool Stereo;
        internal readonly double Start;
        double next;
        internal int Samples { get; private set; }

        internal AgentClip(AgentJson request, double now)
        {
            Seconds = request.Integer("max_seconds", 5, 1, 10);
            Fps = request.Integer("target_fps", 4, 1, 10);
            Width = request.Integer("max_width", 512, 256, 1024);
            Stereo = request.Get("stereo", true);
            Start = next = now;
        }

        internal bool Expired(double now) { return now >= Start + Seconds || Samples >= 40; }

        internal bool Sample(double now)
        {
            if (Expired(now) || now < next) return false;
            ++Samples;
            next = now + 1.0 / Fps;
            return true;
        }
    }

    // A single-slot mailbox. Only managed pixel copies and immutable metadata
    // reach this thread. Never wait for disk or queue another frame behind it.
    internal sealed class AgentEyeRecorder
    {
        internal sealed class Frame
        {
            internal AgentJson Metadata;
            internal int Width, Height;
            internal byte[][] Pixels;
            internal bool Rgba, Flip;
        }

        readonly EyeCaptureWriter writer;
        readonly object gate = new object();
        readonly List<AgentJson> frames = new List<AgentJson>(40);
        readonly Thread worker;
        internal readonly string Id, DirectoryPath;
        internal readonly AgentClip Clip;
        readonly string started = AgentJson.Timestamp();
        Frame pending;
        bool stopping, busy;
        internal volatile bool Done;
        internal volatile string Error;
        internal volatile AgentJson Latest;

        internal AgentEyeRecorder(string directory, AgentClip clip, EyeCaptureWriter output)
        {
            writer = output;
            Clip = clip;
            Id = Guid.NewGuid().ToString("N");
            DirectoryPath = Path.Combine(Path.Combine(directory, clip == null ? "captures" : "recordings"), Id);
            if (clip != null) Latest = Recording(true);
            worker = new Thread(Write) { IsBackground = true, Name = "UGEVR agent eyes" };
            worker.Start();
        }

        internal bool Available { get { lock (gate) return !busy && !stopping && !Done; } }

        internal void Submit(Frame frame)
        {
            lock (gate)
            {
                if (busy || stopping || Done) throw new InvalidOperationException("Eye writer unavailable.");
                pending = frame;
                busy = true;
                if (Clip == null) stopping = true;
                Monitor.Pulse(gate);
            }
        }

        internal void Stop()
        {
            lock (gate) { stopping = true; Monitor.Pulse(gate); }
        }

        internal bool Join(int milliseconds) { return worker.Join(milliseconds); }

        AgentJson Recording(bool active)
        {
            return new AgentJson {
                { "recording_id", Id }, { "manifest_json", Path.Combine(DirectoryPath, "manifest.json") },
                { "frame_count", frames.Count }, { "active", active }
            };
        }

        static byte[] Rgb(Frame frame, byte[] pixels)
        {
            if (!frame.Rgba && !frame.Flip) return pixels;
            int stride = frame.Rgba ? 4 : 3;
            if (pixels.Length != checked(frame.Width * frame.Height * stride)) throw new IOException("Invalid readback length.");
            var rgb = new byte[frame.Width * frame.Height * 3];
            int dest = 0;
            for (int y = 0; y < frame.Height; ++y)
            {
                int source = (frame.Flip ? frame.Height - y - 1 : y) * frame.Width * stride;
                for (int x = 0; x < frame.Width; ++x, source += stride)
                {
                    rgb[dest++] = pixels[source];
                    rgb[dest++] = pixels[source + 1];
                    rgb[dest++] = pixels[source + 2];
                }
            }
            return rgb;
        }

        void Save(Frame frame)
        {
            string prefix = Clip == null ? "" : "frame-" + frames.Count.ToString("D3", CultureInfo.InvariantCulture) + "-";
            for (int i = 0; i < frame.Pixels.Length; ++i)
            {
                string path = Path.Combine(DirectoryPath, prefix + "eye-" + i + ".png");
                writer.WriteImage(path, new EyeSnapshot("", frame.Width, frame.Height, Rgb(frame, frame.Pixels[i])));
                frame.Metadata.Add(i == 0 ? "left_png" : "right_png", path);
            }
            frame.Metadata.Add("width", frame.Width);
            frame.Metadata.Add("height", frame.Height);
            if (Clip == null)
            {
                string receipt = Path.Combine(DirectoryPath, "receipt.json");
                frame.Metadata.Add("capture_id", Id);
                frame.Metadata.Add("receipt_json", receipt);
                frame.Metadata.Publish(receipt);
                Latest = new AgentJson {
                    { "capture_id", Id }, { "left_png", frame.Metadata["left_png"] },
                    { "right_png", frame.Metadata["right_png"] }, { "receipt_json", receipt },
                    { "timestamp_utc", frame.Metadata["timestamp_utc"] }
                };
            }
            else
            {
                frames.Add(frame.Metadata);
                Latest = Recording(true);
            }
        }

        void Write()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                while (true)
                {
                    Frame frame;
                    lock (gate)
                    {
                        while (pending == null && !stopping) Monitor.Wait(gate);
                        if (pending == null) break;
                        frame = pending;
                        pending = null;
                    }
                    Save(frame);
                    lock (gate) busy = false;
                }
            }
            catch (Exception ex) { Error = ex.Message; }
            finally
            {
                if (Clip != null)
                {
                    try
                    {
                        var summary = Recording(false);
                        var manifest = new AgentJson {
                            { "recording_id", Id }, { "started_utc", started }, { "ended_utc", AgentJson.Timestamp() },
                            { "target_fps", Clip.Fps }, { "max_seconds", Clip.Seconds }, { "max_width", Clip.Width },
                            { "stereo", Clip.Stereo }, { "frame_count", frames.Count }, { "frames", frames }, { "error", Error }
                        };
                        manifest.Publish((string)summary["manifest_json"]);
                        Latest = summary;
                    }
                    catch (Exception ex) { Error = ex.Message; Latest = null; }
                }
                Done = true;
            }
        }
    }
}
