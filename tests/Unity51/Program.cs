using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

static class Program
{
    static void Require(bool condition, string failure)
    {
        if (!condition) throw new Exception(failure);
    }

    static void Refuse<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    sealed class Bridge
    {
        public readonly List<int> staged = new(), broadcast = new(), ended = new(), deferred = new();
        public int begin = 31, ticket = 4000;
        public bool failQueue;

        public LegacyOpenVrEvents Start() => new LegacyOpenVrEvents(() => begin,
            (session, id) =>
            {
                Require(session == 31, "Use the native session identity");
                staged.Add(id);
                return ticket++;
            },
            value =>
            {
                broadcast.Add(value);
                if (failQueue) throw new InvalidOperationException();
            }, ended.Add, deferred.Add);
    }

    static void Main()
    {
        var bridge = new Bridge();
        var events = bridge.Start();
        Refuse<ArgumentOutOfRangeException>(() => events.Issue(8));
        Refuse<NotSupportedException>(() => GL.IssuePluginEvent(new IntPtr(1), 0));
        Refuse<NotSupportedException>(() => new CommandBuffer().IssuePluginEvent(new IntPtr(1), 0));
        Require(bridge.staged.Count == 0 && GL.count == 0, "Timing and pointer callbacks must never broadcast");
        Exception wrongThread = null;
        var thread = new Thread(() =>
        {
            try { events.Issue(0); }
            catch (Exception error) { wrongThread = error; }
        });
        thread.Start();
        thread.Join();
        Require(wrongThread is InvalidOperationException && bridge.staged.Count == 0, "One issuer thread");
        foreach (int id in new[] { 0, 1, 2, 3 }) events.Issue(id);
        Refuse<InvalidOperationException>(() => events.Issue(0));
        events.DrainAcknowledged();
        events.Issue(0);
        events.Issue(6);
        events.Issue(3);
        events.Dispose();
        events.Dispose();
        Refuse<InvalidOperationException>(() => events.Issue(1));
        Require(bridge.staged.SequenceEqual(new[] { 0, 1, 2, 3, 0, 6, 3 }) &&
            bridge.broadcast.SequenceEqual(Enumerable.Range(4000, 7)), "Only native tickets reach the integer API");
        Require(bridge.deferred.SequenceEqual(new[] { 31 }) && bridge.ended.Count == 0,
            "Terminal drain retains its ticket until native completion");

        bridge = new Bridge();
        events = bridge.Start();
        events.Issue(3);
        events.DrainAcknowledged();
        events.Dispose();
        Require(bridge.ended.SequenceEqual(new[] { 31 }) && bridge.deferred.Count == 0,
            "An acknowledged drain requires no pending callback");
        foreach (int invalid in new[] { 0, -1 })
        {
            bridge = new Bridge { begin = invalid };
            Refuse<InvalidOperationException>(() => bridge.Start());
            bridge = new Bridge { ticket = invalid };
            events = bridge.Start();
            Refuse<InvalidOperationException>(() => events.Issue(0));
            Require(!events.Active && bridge.broadcast.Count == 0 && bridge.ended.Count == 1, "Refuse invalid tickets");
        }
        bridge = new Bridge { failQueue = true };
        events = bridge.Start();
        Refuse<InvalidOperationException>(() => events.Issue(3));
        Require(!events.Active && bridge.ended.Count == 1 && bridge.deferred.Count == 0,
            "Revoke even a possibly queued event after an issuer exception");

        foreach (string version in new[] { null, "", "Direct3D 9.0", "Direct3D 12.0", "Direct3D 11.", "Direct3D 11.0bad", "OpenGL" })
            Require(Unity50.Classify(version) == GraphicsDeviceType.Unknown, "Unknown device must be refused");
        Require(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, "Legacy Direct3D 11 description");
        var image = new Texture2D { data = new[] { new Color32(1, 2, 3, 4), new Color32(5, 6, 7, 8) } };
        Require(Unity50.ReadRgb24(image).SequenceEqual(new byte[] { 1, 2, 3, 5, 6, 7 }), "RGB24 readback preserves pixel order");
        image.data = Array.Empty<Color32>();
        Refuse<InvalidOperationException>(() => Unity50.ReadRgb24(image));
        Console.WriteLine("Unity 5.0/5.1 ticket, drain, D3D11 and RGB capture checks passed.");
    }
}

namespace UnityEngine
{
    class GL
    {
        public static int count;
        public static void IssuePluginEvent(int ticket) => ++count;
    }
    class CanvasRenderer { }
    class Material { }
    struct Rect { }
    class SystemInfo { public static string graphicsDeviceVersion => "Direct3D 11.0 [level 11.0]"; }
    record struct Color32(byte r, byte g, byte b, byte a);
    class Texture2D
    {
        public int width => 2;
        public int height => 1;
        public Color32[] data;
        public Color32[] GetPixels32() => data;
    }
}

namespace UnityEngine.Rendering { class CommandBuffer { } }
namespace UnityEngine.SceneManagement
{
    static class LegacyLevels { internal static NotSupportedException NoInventory() => new NotSupportedException(); }
}
