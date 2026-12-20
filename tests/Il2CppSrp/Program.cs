using System;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.HighDefinition;
using Ugevr.Il2Cpp;
using static UnityEngine.Rendering.RenderPipelineManager;

sealed class Program : IRetainedBuild, ISrpRegistration, ISrpSink, ISrpEyeObserver
{
    public Thread UnityThread { get; } = Thread.CurrentThread;
    public string BuildSha256 { get; } = new string('a', 64);
    public bool Current { get; set; } = true;
    public long Generation { get; set; } = 8;
    readonly Camera left = new Camera(), right = new Camera();
    readonly RenderTexture a = new RenderTexture(), b = new RenderTexture();
    Func<MethodInfo, bool> retained = m => true;
    int releases;
    int aborts;
    SrpPair aborted;
    Action onRetired;
    int eyes;
    bool observerFault;
    public void EndEye(Camera camera, int frame, int eye, long generation)
    {
        Check(frame == Time.frameCount && eye == eyes % 2 && generation == 8 &&
            camera == (eye == 0 ? left : right) && camera.enabled);
        eyes++;
        if (observerFault) throw new ApplicationException();
    }
    bool fault;
    SrpPair borrowed;
    RetainedApi api;
    string identity;

    public bool HasImplementation(string build, MethodInfo m) => build == BuildSha256 && retained(m);
    public bool Matches(RenderTexture t, IntPtr id) => (t == a && id == (IntPtr)1) || (t == b && id == (IntPtr)2);
    public void Aborted(SrpPair pair) { aborts++; aborted = pair; }
    public void Retired() { releases++; onRetired?.Invoke(); }
    public void Submit(SrpPair p)
    {
        borrowed = p;
        Check(Idle && p.Valid && p.Epoch == 3 && p.Generation == 8 && p.Revision == 2 &&
            p.Frame == Time.frameCount && p.PredictedTime == 42 + releases && p.PipelineIdentity == identity &&
            p.Left == (IntPtr)1 && p.Right == (IntPtr)2 && p.Width == 800 && p.Height == 600);
        if (fault) throw new ApplicationException("uncertain delivery");
    }

    bool Idle => !left.enabled && !right.enabled && left.targetTexture == null && right.targetTexture == null;
    static void Check(bool ok) { if (!ok) throw new Exception("fixture mismatch"); }
    static void Reject<T>(Action a) where T : Exception
    {
        try { a(); } catch (T) { return; }
        throw new Exception("expected " + typeof(T).Name);
    }
    static void Foreign(Action a)
    {
        Exception result = null;
        var worker = new Thread(() => { try { a(); } catch (Exception ex) { result = ex; } });
        worker.Start();
        worker.Join();
        Check(result is InvalidOperationException);
    }

    SrpCapture Open() => new SrpCapture(api, identity, 3, 2, left, right, this, this);
    void Arm(SrpCapture session) => session.Arm(42, this, a, b, (IntPtr)1, (IntPtr)2);
    static void Render(Camera c) { Begin(c); End(c); }
    void Setup(bool hdrp = false)
    {
        api = new RetainedApi(this, BuildSha256, Generation);
        Application.unityVersion = hdrp ? "6000.0.10f1" : "2020.3.12f1";
        currentPipeline = hdrp ? new HDRenderPipeline() : new UniversalRenderPipeline();
        GraphicsSettings.currentRenderPipeline = hdrp ? new HDRenderPipelineAsset() : new UniversalRenderPipelineAsset();
        identity = SrpCapture.Identify(api);
        Check(identity.StartsWith((hdrp ? "HDRP|" : "URP|") + Application.unityVersion + "|D3D12|"));
    }

    void Admission()
    {
        Setup();
        Reject<InvalidOperationException>(() => new RetainedApi(this, new string('b', 64), 8));
        Foreign(() => Open());
        retained = m => m.Name != "remove_endCameraRendering";
        Reject<NotSupportedException>(() => Open());
        retained = m => m.Name != "set_targetTexture";
        Reject<NotSupportedException>(() => Open());
        retained = m => m.Name != "get_renderingThreadingMode";
        Reject<NotSupportedException>(() => Open());
        retained = m => m.Name != "get_dimension";
        Reject<NotSupportedException>(() => Open());
        retained = m => m.Name != "GetKey" || m.GetParameters()[0].ParameterType == typeof(string);
        Check(api.TryReadSpace(out bool held, out var reason) && held && reason == "space" && Input.codes == 0);
        retained = m => m.Name != "GetKey";
        Check(!api.TryReadSpace(out held, out reason) && !held && reason.Contains("body unconfirmed"));
        retained = m => true;
        Input.fault = true;
        Check(!api.TryReadSpace(out held, out reason) && !held && Input.names == 1 && Input.codes == 1);
        Input.fault = false;
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Unknown;
        Reject<InvalidOperationException>(() => Open());
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D12;
        SystemInfo.renderingThreadingMode = RenderingThreadingMode.Direct;
        Reject<InvalidOperationException>(() => Open());
        SystemInfo.renderingThreadingMode = RenderingThreadingMode.MultiThreaded;
        SystemInfo.graphicsMultiThreaded = false;
        Reject<InvalidOperationException>(() => Open());
        SystemInfo.graphicsMultiThreaded = true;
        Application.unityVersion = "2020.3.13f1";
        Reject<InvalidOperationException>(() => Open());
        currentPipeline = new HDRenderPipeline();
        Reject<NotSupportedException>(() => Open());
        currentPipeline = null;
        Reject<InvalidOperationException>(() => Open());
        Check(Hooks == 0 && Idle);
    }

    void Deliver(bool hdrp, bool throws)
    {
        Setup(hdrp);
        using var session = Open();
        Reject<InvalidOperationException>(() => Open());
        Check(Hooks == 2);
        Foreign(session.Dispose);
        a.antiAliasing = 2;
        Reject<InvalidOperationException>(() => Arm(session));
        a.antiAliasing = 1;
        b.width++;
        Reject<InvalidOperationException>(() => Arm(session));
        b.width--;
        a.dimension = TextureDimension.Tex2DArray;
        Reject<InvalidOperationException>(() => Arm(session));
        a.dimension = TextureDimension.Tex2D;
        b.volumeDepth = 2;
        Reject<InvalidOperationException>(() => Arm(session));
        b.volumeDepth = 1;
        b.mipmapCount = 2;
        Reject<InvalidOperationException>(() => Arm(session));
        b.mipmapCount = 1;
        a.useDynamicScale = true;
        Reject<InvalidOperationException>(() => Arm(session));
        a.useDynamicScale = false;
        Reject<InvalidOperationException>(() => session.Arm(42, this, a, b, (IntPtr)1, (IntPtr)1));
        Check(Idle && releases == 0);
        Arm(session);
        Render(new Camera());
        Render(left);
        Render(right);
        fault = throws;
        if (throws) Reject<ApplicationException>(session.Finish);
        else session.Finish();
        Check(borrowed != null && borrowed.Valid == !throws && releases == 0 && Idle && eyes == 2);
        Foreign(borrowed.Retire);
        if (!throws)
        {
            b.mipmapCount = 2;
            Check(!borrowed.Valid);
            b.mipmapCount = 1;
            Check(!borrowed.Valid);
        }
        session.Dispose();
        Check(Hooks == 0 && !borrowed.Valid && releases == 0);
        Reject<InvalidOperationException>(() => Open());
        borrowed.Retire();
        Reject<InvalidOperationException>(borrowed.Retire);
        Render(left);
        Check(releases == 1 && Idle && eyes == 2);
    }

    void Refuse(int scenario)
    {
        Setup();
        using var session = Open();
        Arm(session);
        if (scenario == 0) Render(right);
        Render(left);
        if (scenario == 1) Render(left);
        if (scenario == 2) Generation++;
        if (scenario == 3) Time.frameCount++;
        if (scenario == 4) currentPipeline = new UniversalRenderPipeline();
        if (scenario == 5) b.created = false;
        if (scenario == 6) Current = false;
        if (scenario == 8) observerFault = true;
        if (scenario == 9) SystemInfo.graphicsMultiThreaded = false;
        if (scenario == 10) b.dimension = TextureDimension.Tex2DArray;
        if (scenario == 7) { Begin(right); }
        else Render(right);
        Reject<InvalidOperationException>(session.Finish);
        Check(Idle && borrowed == null && releases == 0 && Hooks == 0 && aborts == 1);
        Check(!aborted.Valid);
        aborted.Retire();
        Check(releases == 1);
        SystemInfo.graphicsMultiThreaded = true;
    }

    void ReserveThenArm()
    {
        Setup();
        using var session = Open();
        var commits = 0;
        Action commit = () =>
        {
            Check(Idle);
            Reject<InvalidOperationException>(() => Arm(session));
            Reject<InvalidOperationException>(session.Dispose);
            Check(Idle);
            commits++;
        };
        Reject<InvalidOperationException>(() =>
            session.Arm(42, this, a, b, (IntPtr)1, (IntPtr)1, commit));
        Check(commits == 0 && aborts == 0 && releases == 0 && Idle);
        Reject<ApplicationException>(() =>
            session.Arm(42, this, a, b, (IntPtr)1, (IntPtr)2, () => throw new ApplicationException()));
        Check(commits == 0 && aborts == 0 && releases == 0 && Idle);

        right.RejectAttachment = true;
        Reject<InvalidOperationException>(() =>
            session.Arm(42, this, a, b, (IntPtr)1, (IntPtr)2, commit));
        Check(commits == 1 && aborts == 1 && releases == 0 && Idle && !aborted.Valid);
        Reject<InvalidOperationException>(() => Open());
        aborted.Retire();
        Check(releases == 1);
    }

    void AbortAfterFirstEye()
    {
        Setup();
        using var session = Open();
        Arm(session);
        Render(left);
        session.Dispose();
        session.Dispose();
        Check(eyes == 1 && Idle && Hooks == 0 && borrowed == null && aborts == 1 &&
            !aborted.Valid && aborted.Frame == Time.frameCount && releases == 0);
        Reject<InvalidOperationException>(() => Open());
        Foreign(aborted.Retire);
        // Model acknowledgment after the original Unity frame fence.
        aborted.Retire();
        Check(releases == 1);
        using var replacement = Open();
    }

    void RetirementCallback(bool throws)
    {
        Setup();
        using var session = Open();
        Arm(session);
        Render(left);
        Render(right);
        session.Finish();
        onRetired = () =>
        {
            Time.frameCount++;
            Check(!borrowed.Valid);
            Reject<InvalidOperationException>(() => session.Arm(43, this, a, b, (IntPtr)1, (IntPtr)2));
            Reject<InvalidOperationException>(borrowed.Retire);
            Reject<InvalidOperationException>(session.Dispose);
            if (throws) throw new ApplicationException("registration retirement failed");
        };
        if (throws) Reject<ApplicationException>(borrowed.Retire);
        else borrowed.Retire();
        Check(releases == 1 && !borrowed.Valid);
        Reject<InvalidOperationException>(borrowed.Retire);
        session.Dispose();
        if (throws)
        {
            Reject<InvalidOperationException>(() => Open());
            Check(releases == 1 && Hooks == 0 && Idle);
        }
        else
        {
            using var replacement = Open();
        }
    }

    void Consecutive()
    {
        Setup();
        using var session = Open();
        Arm(session);
        Render(left);
        Render(right);
        session.Finish();
        var old = borrowed;
        old.Retire();
        Reject<InvalidOperationException>(() => session.Arm(43, this, a, b, (IntPtr)1, (IntPtr)2));
        Time.frameCount++;
        Reject<InvalidOperationException>(() => Arm(session));
        session.Arm(43, this, a, b, (IntPtr)1, (IntPtr)2);
        Render(left);
        Render(right);
        session.Finish();
        Reject<InvalidOperationException>(old.Retire);
        Check(!old.Valid && borrowed.Valid && eyes == 4);
        borrowed.Retire();
        Check(Idle && releases == 2);
    }

    static void Main()
    {
        new Program().Admission();
        new Program().Consecutive();
        new Program().Deliver(false, false);
        new Program().Deliver(true, false);
        new Program().Deliver(true, true);
        for (int i = 0; i < 11; i++) new Program().Refuse(i);
        new Program().ReserveThenArm();
        new Program().AbortAfterFirstEye();
        new Program().RetirementCallback(false);
        // The terminal failure deliberately keeps the global owner in custody.
        new Program().RetirementCallback(true);
        Console.WriteLine("PASS synthetic SRP admission, input fallback, ordered pairs, invalidation and retirement");
    }
}
