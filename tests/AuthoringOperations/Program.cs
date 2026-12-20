using System;
using System.Threading;
using Ugevr;
using UnityEngine;
using S = Ugevr.AuthoringOperationStatus;

namespace UnityEngine
{
    public sealed class Camera : Component
    {
        public int Value = 17, Gets, Sets, Calls;
        public int ViewResets;
        public bool CustomView = true;
        public bool enabled = true, orthographic;
        public float DepthValue;
        public int DepthGets, DepthSets;
        public bool IgnoreDepthWrite;
        public float depth
        {
            get { ++DepthGets; return DepthValue; }
            set { ++DepthSets; if (!IgnoreDepthWrite) DepthValue = value; }
        }
        public bool FailRead, FailEffect;
        public Action Callback;
        public int cullingMask
        {
            get
            {
                Gets++;
                if (FailRead) throw new InvalidOperationException();
                return Value;
            }
            set
            {
                Sets++;
                Value = value;
                if (FailEffect) throw new InvalidOperationException();
            }
        }

        public void ResetProjectionMatrix()
        {
            Calls++;
            Callback?.Invoke();
            if (FailEffect) throw new InvalidOperationException();
        }

        public void ResetWorldToCameraMatrix()
        {
            ViewResets++;
            CustomView = false;
            Callback?.Invoke();
            if (FailEffect) throw new InvalidOperationException();
        }
    }
}

class Program
{
    static int checks;
    static void Check(bool passed, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!passed) throw new Exception("Failed at line " + line);
        ++checks;
    }

    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--visibility-type")
        {
            Console.WriteLine(typeof(MeshRenderer).AssemblyQualifiedName);
            return;
        }
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        var root = new GameObject("Rig");
        var roots = new[] { root };
        var camera = new Camera();
        root.Attached.Add(camera);
        root.Attached.Add(new Player());
        AuthoringHandle Resolve(Type type)
        {
            var selector = new AuthoringSelector("Map", new[] { "Rig" }, type.AssemblyQualifiedName);
            Check(browser.Resolve(roots, selector, out var handle) == AuthoringStatus.Unique);
            return handle;
        }
        var target = Resolve(typeof(Camera));
        var ops = new AuthoringOperations(browser, true);
        const string owner = "author";
        Check(new AuthoringOperations(browser).PreviewMask(roots, owner, target, 1, 2).Status == S.Unsupported);
        Check(ops.PreviewMask(roots, " ", target, 1, 2).Status == S.InvalidRequest);
        Check(ops.PreviewResetProjection(roots, owner, Resolve(typeof(Player)), 2).Status == S.Unsupported);
        Check(Player.SideEffects == 0);
        Check(new AuthoringOperations(new AuthoringBrowser(Thread.CurrentThread), true)
            .PreviewMask(roots, owner, target, 1, 2).Validation == AuthoringStatus.Disabled);
        Check(new AuthoringOperations(new AuthoringBrowser(Thread.CurrentThread, true), true)
            .PreviewMask(roots, owner, target, 1, 2).Validation == AuthoringStatus.Stale);

        AuthoringOperation Queue(AuthoringOperationResult preview)
        {
            Check(preview.Status == S.Previewed);
            Check(ops.Approve(preview.Command).Status == S.Queued);
            return preview.Command;
        }
        AuthoringOperationResult Run(AuthoringOperation cmd) => ops.ExecuteLateUpdate(roots, cmd, cmd.Frame);
        var preview = ops.PreviewMask(roots, owner, target, -1, 8);
        var edit = preview.Command;
        Check(edit.Owner == owner && edit.Target == target && edit.Reversible && edit.Mask == -1 &&
              edit.Signature == "UnityEngine.Camera.cullingMask = System.Int32" &&
              AuthoringOperation.Phase == "LateUpdate" && edit.Frame == 8);
        Check(Run(edit).Status == S.NotApproved);
        Check(new AuthoringOperations(browser, true).Approve(edit).Status == S.Stale);
        Queue(preview);
        Check(ops.Approve(edit).Status == S.Duplicate);
        Check(ops.PreviewResetProjection(roots, owner, target, 9).Status == S.Busy);
        Check(ops.ExecuteLateUpdate(roots, edit, 7).Status == S.TooEarly);
        int reads = UnityEngine.Object.Reads;
        var worker = new Thread(() => Check(Run(edit).Status == S.WrongThread));
        worker.Start();
        worker.Join();
        Check(UnityEngine.Object.Reads == reads && camera.Gets == 0 && camera.Sets == 0);
        camera.Value = 19;
        Check(Run(edit).Status == S.Applied && camera.Value == -1 && camera.Sets == 1);
        Check(Run(edit).Status == S.Stale && ops.Approve(edit).Status == S.Stale);
        Check(ops.PreviewMask(roots, owner, target, 3, 9).Status == S.Busy);
        var restore = Queue(ops.PreviewRestore(roots, edit, 9));
        Check(restore.Mask == 19 && restore.Owner == owner && camera.Sets == 1);
        Check(Run(restore).Status == S.Restored && camera.Value == 19 && camera.Sets == 2);
        Check(ops.PreviewRestore(roots, edit, 10).Status == S.Stale);

        edit = Queue(ops.PreviewMask(roots, owner, target, 3, 10));
        Check(Run(edit).Status == S.Applied);
        restore = Queue(ops.PreviewRestore(roots, edit, 11));
        camera.Value = 30;
        Check(Run(restore).Status == S.ExternalChange && camera.Value == 30 && camera.Sets == 3);
        Check(ops.PreviewRestore(roots, edit, 12).Status == S.Stale);
        edit = Queue(ops.PreviewMask(roots, owner, target, 30, 12));
        Check(Run(edit).Status == S.Unchanged && camera.Sets == 3);
        Check(ops.PreviewRestore(roots, edit, 13).Status == S.Stale);

        AuthoringOperation Reset() => Queue(ops.PreviewResetProjection(roots, owner, target, 20));
        var call = Reset();
        Check(!call.Reversible && call.Mask == null && call.Signature == "void UnityEngine.Camera.ResetProjectionMatrix()");
        Check(ops.Cancel(call).Status == S.Cancelled && Run(call).Status == S.Stale);
        call = Reset();
        Check(ops.ExecuteLateUpdate(roots, call, 21).Status == S.Expired && Run(call).Status == S.Stale);
        call = Reset();
        Check(ops.ExecuteLateUpdate(new[] { root, root }, call, 20).Validation == AuthoringStatus.Ambiguous);
        Check(Run(call).Status == S.Stale);
        call = Reset();
        root.scene = new("Map", 2);
        Check(Run(call).Validation == AuthoringStatus.Stale);
        root.scene = new("Map", 1);
        call = Reset();
        root.Attached[1] = new Camera { Id = camera.Id };
        Check(Run(call).Validation == AuthoringStatus.Stale && ((Camera)root.Attached[1]).Calls == 0);
        root.Attached[1] = camera;
        call = Reset();
        camera.Dead = true;
        var error = Run(call);
        Check(error.Validation == AuthoringStatus.Destroyed && error.Command == call && camera.Calls == 0);
        camera.Dead = false;

        call = Reset();
        S nested = S.Unsupported;
        camera.Callback = () => nested = Run(call).Status;
        Check(Run(call).Status == S.Applied && nested == S.Stale && camera.Calls == 1);
        Check(ops.PreviewRestore(roots, call, 21).Status == S.Stale);
        camera.FailEffect = true;
        call = Reset();
        Check(Run(call).Status == S.EffectUnknown && Run(call).Status == S.Stale && camera.Calls == 2);
        camera.FailRead = true;
        edit = Queue(ops.PreviewMask(roots, owner, target, 0, 22));
        Check(Run(edit).Status == S.ReadFailed && camera.Sets == 3);
        camera.FailRead = false;
        edit = Queue(ops.PreviewMask(roots, owner, target, 0, 23));
        Check(Run(edit).Status == S.EffectUnknown && camera.Sets == 4 && camera.Value == 0);
        Check(Run(edit).Status == S.Stale && ops.PreviewRestore(roots, edit, 24).Status == S.Stale);
        camera.FailEffect = false;
        edit = Queue(ops.PreviewMask(roots, owner, target, 12, 25));
        Check(Run(edit).Status == S.Applied);
        restore = Queue(ops.PreviewRestore(roots, edit, 26));
        root.scene = new("Map", 3);
        Check(Run(restore).Validation == AuthoringStatus.Stale && camera.Sets == 5);
        root.scene = new("Map", 1);
        Check(ops.PreviewRestore(roots, edit, 27).Status == S.Stale && camera.Value == 12);
        CameraViewChecks.Run();
        CameraDepthChecks.Run();
        FixtureCallChecks.Run();
        CameraInspectionChecks.Run();
        ComponentMetadataChecks.Run();
        ButtonTraceChecks.Run();
        Console.WriteLine("Authoring operations passed " + checks + " checks.");
        ReferenceChecks.Run();
        RendererScopeChecks.Run();
        MaterialScopeChecks.Run();
        MaterialSetScopeChecks.Run();
        VisibilityProfileChecks.Run(args.Length == 1 ? args[0] : null);
    }
}
