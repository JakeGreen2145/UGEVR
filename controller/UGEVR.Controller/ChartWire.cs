using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace Ugevr;

// Private, fixed-size messages. No path, type name or user payload crosses this boundary.
internal static class ChartWire
{
    internal enum Verb : byte { Status = 1, Attach, Detach }
    internal enum State : byte
    {
        Refused, Invited, Starting, Attached, Draining, Detached, ClientLost, Expired, LeaseExpired, Unavailable
    }

    internal static string Name(Guid run, int pid, long ticks) =>
        FormattableString.Invariant($"UGEVR.Chart.Receiver.{run:N}.{pid}.{ticks}");

    internal static async Task<byte[]> Read(PipeStream pipe, int size, CancellationToken token)
    {
        byte[] bytes = new byte[size];
        for (int offset = 0; offset < size;)
        {
            int n = await pipe.ReadAsync(bytes, offset, size - offset, token).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("Chart receiver disconnected.");
            offset += n;
        }
        return bytes;
    }

    internal static async Task<State> Request(PipeStream pipe, Verb verb, Action verify, CancellationToken token)
    {
        byte[] challenge = await Read(pipe, 16, token).ConfigureAwait(false);
        byte[] frame = new byte[33];
        challenge.CopyTo(frame, 0);
        Guid.NewGuid().ToByteArray().CopyTo(frame, 16);
        frame[32] = (byte)verb;
        verify();
        await pipe.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
        byte[] response = await Read(pipe, 17, token).ConfigureAwait(false);
        for (int i = 0; i < 16; i++)
            if (frame[i + 16] != response[i]) throw new IOException("Stale receiver response.");
        verify();
        await pipe.WriteAsync(challenge, 0, challenge.Length, token).ConfigureAwait(false);
        return (State)response[16];
    }

    internal static async Task<Verb> Receive(PipeStream pipe, Func<Verb, State> preview, CancellationToken token)
    {
        byte[] challenge = Guid.NewGuid().ToByteArray();
        await pipe.WriteAsync(challenge, 0, challenge.Length, token).ConfigureAwait(false);
        byte[] frame = await Read(pipe, 33, token).ConfigureAwait(false);
        if (!frame.AsSpan(0, 16).SequenceEqual(challenge)) throw new IOException("Replayed chart request.");
        var verb = (Verb)frame[32];
        byte[] response = new byte[17];
        Array.Copy(frame, 16, response, 0, 16);
        var result = preview(verb);
        response[16] = (byte)result;
        await pipe.WriteAsync(response, 0, response.Length, token).ConfigureAwait(false);
        byte[] ack = await Read(pipe, 16, token).ConfigureAwait(false);
        if (!ack.AsSpan().SequenceEqual(challenge)) throw new IOException("Stale chart confirmation.");
        return result == State.Refused ? Verb.Status : verb;
    }
}
