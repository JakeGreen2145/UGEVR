using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Ugevr.Hosted;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BepInEx
{
    public class BepInPlugin(string id, string name, string version) : Attribute
    {
        public string Info = id + name + version;
    }
    public class BepInProcess(string process) : Attribute { public string Name = process; }
    public static class Paths { public const string ExecutablePath = "mock.exe"; }
}
namespace BepInEx.Unity.IL2CPP
{
    public abstract class BasePlugin
    {
        public BasePlugin Log => this;
        public readonly List<string> Events = new();
        public void LogInfo(string value) => Events.Add(value);
        public abstract void Load();
        public abstract bool Unload();
        public Observer Owner;
        public T AddComponent<T>() where T : class => (Owner = new Observer(IntPtr.Zero)) as T;
    }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene { public int handle; public bool isLoaded; }
    public static class SceneManager
    {
        public static Scene Active = new Scene { handle = 10, isLoaded = true };
        public static Scene GetActiveScene() => Active;
    }
}
namespace UnityEngine
{
    public static class Time { public static int frameCount = 105; }
    public static class Application { public static string unityVersion = "2019.4.31f1"; }
    public class Object
    {
        public bool Dead;
        public static void Destroy(Object o) => o.Dead = true;
        public static bool operator ==(Object a, Object b) =>
            ReferenceEquals(a, b) || ((a?.Dead ?? true) && (b?.Dead ?? true));
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object o) => ReferenceEquals(this, o);
        public override int GetHashCode() => base.GetHashCode();
    }
    public class MonoBehaviour : Object { public MonoBehaviour(IntPtr pointer) { } }
    public class Camera(int id) : Object
    {
        public static Camera main;
        public int GetInstanceID() => id;
        public bool isActiveAndEnabled = true;
        public Camera gameObject => this;
        public Scene scene => SceneManager.Active;
        public Camera transform => this;
        public (float x, float y, float z) position = (11, 2, -3);
        public (float x, float y, float z, float w) rotation = (0, 0, 0, 1);
    }
}

class Offline
{
    static void Require(bool value)
    {
        if (!value) throw new Exception("Unexpected hosted camera state");
    }

    static void Main(string[] args)
    {
        var target = Path.Combine(AppContext.BaseDirectory, "UgevrCamera.dll");
        File.Copy(args[0], target, true);
        var plugin = new Plugin();
        Environment.SetEnvironmentVariable("UGEVR_HOSTED_PLAYER", args[1] == "inactive" ? "other" : "mock.exe");
        if (args[1] == "version") Application.unityVersion = "2019.4.32f1";
        plugin.Load();
        plugin.Load();
        var events = plugin.Events;
        void Expect(string line) => Require(events[^1] == "UGEVR_HOST " + line);
        Require(events.Count == 1);
        if (args[1] == "inactive") { Expect("inactive=opt_in_required"); return; }
        if (args[1] == "version") { Expect("refusal=version_or_platform"); return; }
        Expect("startup=LateUpdate");
        var owner = plugin.Owner;
        var other = new Thread(() => Require(!plugin.Unload()));
        other.Start();
        other.Join();
        Camera.main = new Camera(22);
        owner.LateUpdate();
        Expect("sample 1 105 1 22 10 0 11 2 -3 0 0 0 1");
        Camera.main = new Camera(22) { position = (12, 2, -3) };
        owner.LateUpdate();
        Expect("sample 2 105 1 22 10 0 12 2 -3 0 0 0 1");
        Camera.main = new Camera(23);
        owner.LateUpdate();
        Expect("sample 3 105 2 23 10 0 11 2 -3 0 0 0 1");
        Camera.main.Dead = true;
        owner.LateUpdate();
        Expect("sample 4 105 2 0 0 1 0 0 0 0 0 0 0");
        Camera.main = new Camera(22);
        owner.LateUpdate();
        Expect("sample 5 105 3 22 10 0 11 2 -3 0 0 0 1");
        SceneManager.Active.handle = 12;
        owner.LateUpdate();
        Expect("sample 6 105 4 22 12 0 11 2 -3 0 0 0 1");
        if (args[1] == "fault")
        {
            Camera.main.position.x = float.NaN;
            owner.LateUpdate();
            Require(events[^2].Contains("Publish_InvalidSample"));
        }
        else owner.OnApplicationQuit();
        Expect("cleanup=Ok read=Drained");
        int count = events.Count;
        owner.OnDisable();
        owner.LateUpdate();
        Require(plugin.Unload() && owner.Dead && !Camera.main.Dead && events.Count == count);
    }
}
