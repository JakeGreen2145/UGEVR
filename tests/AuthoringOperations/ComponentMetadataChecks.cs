using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Ugevr;
using UnityEngine;
using static Ugevr.AuthoringStatus;

static class ComponentMetadataChecks
{
#pragma warning disable CS0649 // Fixture fields are discovered through declaration metadata.
    sealed class Example : Component
    {
        public int ZCount = 887766;
        public readonly string ALabel = "fixture value must not be exported";
        public static int StaticField;
        string Hidden = "private";
        public string Getter { get { throw new InvalidOperationException(Hidden); } }
    }

    // The fixtures exercise the exact cap and an overflow of one declaration.
    sealed class AtCapacity : Component
    {
        public int F01, F02, F03, F04, F05, F06, F07, F08;
        public int F09, F10, F11, F12, F13, F14, F15, F16;
        public int F17, F18, F19, F20, F21, F22, F23, F24;
        public int F25, F26, F27, F28, F29, F30, F31, F32;
        public int F33, F34, F35, F36, F37, F38, F39, F40;
        public int F41, F42, F43, F44, F45, F46, F47, F48;
        public int F49, F50, F51, F52, F53, F54, F55, F56;
        public int F57, F58, F59, F60, F61, F62, F63, F64;
    }

    sealed class OverCapacity : Component
    {
        public int F01, F02, F03, F04, F05, F06, F07, F08;
        public int F09, F10, F11, F12, F13, F14, F15, F16;
        public int F17, F18, F19, F20, F21, F22, F23, F24;
        public int F25, F26, F27, F28, F29, F30, F31, F32;
        public int F33, F34, F35, F36, F37, F38, F39, F40;
        public int F41, F42, F43, F44, F45, F46, F47, F48;
        public int F49, F50, F51, F52, F53, F54, F55, F56;
        public int F57, F58, F59, F60, F61, F62, F63, F64, F65;
    }
#pragma warning restore CS0649

    static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    public static void Run()
    {
        var thread = Thread.CurrentThread;
        var browser = new AuthoringBrowser(thread, true);
        var root = new GameObject("Rig");
        var node = new GameObject("Script/Node");
        root.transform.Children.Add(node);
        var script = new Example { gameObject = node, Id = 8 };
        node.Attached.Add(script);
        node.Attached.Add(new AtCapacity { gameObject = node });
        node.Attached.Add(new OverCapacity { gameObject = node });
        var roots = new[] { root };
        var path = new[] { "Rig", "Script/Node" };

        AuthoringHandle Resolve(Type type)
        {
            var selector = new AuthoringSelector("Map", path, type?.AssemblyQualifiedName);
            Check(browser.Resolve(roots, selector, out var handle) == Unique, "resolve metadata target");
            return handle;
        }

        var handle = Resolve(typeof(Example));
        Check(browser.ExportComponentFields(roots, handle, false, out var yaml) == Disabled && yaml == null,
              "metadata export needs separate opt-in");
        Check(new AuthoringBrowser(thread).ExportComponentFields(roots, handle, true, out yaml) == Disabled &&
              yaml == null, "browser must also be enabled");
        int reads = UnityEngine.Object.Reads;
        AuthoringStatus crossThread = Complete;
        var other = new Thread(() => crossThread = browser.ExportComponentFields(roots, handle, true, out _));
        other.Start();
        other.Join();
        Check(crossThread == WrongThread && reads == UnityEngine.Object.Reads, "wrong thread reaches no Unity reads");
        Check(browser.ExportComponentFields(roots, Resolve(null), true, out yaml) == UnsupportedComponent &&
              yaml == null, "GameObjects have no component declaration export");
        Check(browser.ExportComponentFields(roots, handle, true, out yaml) == Complete, "metadata export");
        var rows = JsonSerializer.Deserialize<string[][]>(yaml);
        Check(rows.Length == 3 && rows[0].SequenceEqual(new[] { "ugevr-component-fields-v1", "Map",
              typeof(Example).AssemblyQualifiedName, "Rig", "Script/Node" }) &&
              rows[1].SequenceEqual(new[] { "ALabel", typeof(string).AssemblyQualifiedName }) &&
              rows[2].SequenceEqual(new[] { "ZCount", typeof(int).AssemblyQualifiedName }) &&
              !yaml.Contains(script.ALabel) && !yaml.Contains("887766"), "only sorted declared public instance fields");

        Check(browser.ExportComponentFields(roots, Resolve(typeof(AtCapacity)), true, out yaml) == Complete &&
              JsonSerializer.Deserialize<string[][]>(yaml).Length == AuthoringBrowser.MaxExportedComponentFields + 1,
              "exact field capacity succeeds");
        Check(browser.ExportComponentFields(roots, Resolve(typeof(OverCapacity)), true, out yaml) ==
              LimitExceeded && yaml == null, "overflow exports no partial header or fields");
        root.transform.Children.Add(new GameObject("Script/Node"));
        Check(browser.ExportComponentFields(roots, handle, true, out yaml) == Ambiguous && yaml == null,
              "a unique component type cannot disambiguate its owner");
        root.transform.Children.RemoveAt(1);
        node.Attached[1] = new Example { gameObject = node, Id = script.Id };
        Check(browser.ExportComponentFields(roots, handle, true, out yaml) == Stale && yaml == null,
              "replacement with recycled identity is refused");
        node.Attached[1] = script;
        script.Dead = true;
        Check(browser.ExportComponentFields(roots, handle, true, out yaml) == Destroyed && yaml == null,
              "destroyed component is refused");
        Console.WriteLine("Selected component metadata export checks passed.");
    }
}
