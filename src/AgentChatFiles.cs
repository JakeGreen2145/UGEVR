using System;
using System.IO;
using System.Text;
using System.Threading;

namespace Ugevr
{
    // Shared by the Mono player and the controller. Serialize read/modify/rename
    // across processes, including appends from the keyboard and microphone.
    internal static class AgentChatFiles
    {
        internal const int MaxLine = 32 * 1024;
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        const FileShare Readers = FileShare.ReadWrite | FileShare.Delete;

        internal static FileStream Lock(string directory, int retries)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "state.json.lock");
            for (;;)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
                catch (IOException) when (retries-- > 0) { Thread.Sleep(2); }
            }
        }

        internal static string Read(string path, int limit = MaxLine)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, Readers))
            {
                if (input.Length > limit) throw new InvalidDataException("Oversized chat file.");
                byte[] bytes = new byte[input.Length];
                int n = 0;
                while (n < bytes.Length)
                {
                    int count = input.Read(bytes, n, bytes.Length - n);
                    if (count == 0) throw new EndOfStreamException();
                    n += count;
                }
                return Utf8.GetString(bytes, 0, n);
            }
        }

        internal static void Replace(string path, string json)
        {
            if (Utf8.GetByteCount(json) > MaxLine) throw new InvalidDataException("Oversized chat state.");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, Utf8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static void Append(string path, string json)
        {
            if (json.IndexOf('\n') >= 0 || json.IndexOf('\r') >= 0)
                throw new InvalidDataException("Expected a single chat record.");
            if (Utf8.GetByteCount(json) > MaxLine) throw new InvalidDataException("Chat message exceeds 32 KiB.");
            byte[] bytes = Utf8.GetBytes(json + "\n");
            using (var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, Readers))
            {
                // Preserve a crashed writer's fragment without joining it to the next message.
                if (output.Length > 0)
                {
                    output.Position = output.Length - 1;
                    if (output.ReadByte() != '\n') output.WriteByte((byte)'\n');
                }
                output.Write(bytes, 0, bytes.Length);
            }
        }

        // Cursor counts bytes, not characters. Buffer only one bounded unfinished
        // line, even if a writer stops halfway through a UTF-8 code point.
        internal sealed class Tail
        {
            readonly FileInfo file;
            readonly bool recent;
            readonly byte[] line = new byte[MaxLine];
            readonly byte[] buffer = new byte[8192];
            long offset;
            int length;
            bool skipping;

            internal Tail(string path, bool recentOnly = false)
            {
                file = new FileInfo(path);
                recent = recentOnly;
            }

            internal void ReadNew(Action<string> receive)
            {
                file.Refresh();
                if (!file.Exists) return;
                long end = file.Length;
                if (end == offset) return;
                if (end < offset) { offset = length = 0; skipping = false; }
                using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, Readers))
                {
                    const int batch = 128 * 1024;
                    if (recent && end - offset > batch)
                    {
                        offset = end - batch;
                        length = 0;
                        skipping = true;
                    }
                    input.Position = offset;
                    end = Math.Min(end, offset + batch);
                    while (offset < end)
                    {
                        int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, end - offset));
                        if (n == 0) break;
                        for (int i = 0; i < n; ++i)
                        {
                            byte b = buffer[i];
                            ++offset;
                            if (b == '\n')
                            {
                                int count = skipping ? 0 : length;
                                length = 0;
                                skipping = false;
                                if (count == 0) continue;
                                try { receive(Utf8.GetString(line, 0, count)); }
                                catch (DecoderFallbackException) { }
                            }
                            else if (length == MaxLine) skipping = true;
                            else if (!skipping) line[length++] = b;
                        }
                    }
                }
            }
        }
    }
}
