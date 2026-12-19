using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

static class EyeHdrChecks
{
    static EyeHdrOverride Select() => new EyeHdrOverride(false, false, false, false);

    public static void Run(Action<bool,string> check)
    {
        void Reject<T>(Action action, string reason) where T : Exception
        {
            try { action(); }
            catch (T) { check(true, reason); return; }
            throw new Exception("Expected refusal: " + reason);
        }

        const string flag = "-ugevrDisableEyeHDR";
        check(!EyeHdrOverride.Requested(new[]{"player", "-ugevrOpenXR"}), "No override by default");
        check(EyeHdrOverride.Requested(new[]{"player", flag.ToLowerInvariant()}), "Explicit HDR remedy");
        Reject<ArgumentException>(() => EyeHdrOverride.Requested(new[]{"player", flag, flag}), "Duplicate");
        Reject<ArgumentException>(() => EyeHdrOverride.Requested(new[]{"player", flag+"=false"}), "Malformed");
        Reject<NotSupportedException>(() => EyeHdrOverride.Requested(new[]{"player", flag, "-ugevrOpenXR"}), "D3D11");
        Reject<NotSupportedException>(() => EyeHdrOverride.Requested(new[]{"player", "-ugevrOpenXRV5", flag}), "V5");
        for (int i=0; i<4; ++i)
            Reject<NotSupportedException>(() => new EyeHdrOverride(i==0,i==1,i==2,i==3), "Adapter or preset "+i);

        var scene = new Camera {allowHDR=true};
        var other = new Camera {allowHDR=true};
        var owner = Select();
        var pipeline = GraphicsSettings.currentRenderPipeline;
        try
        {
            GraphicsSettings.currentRenderPipeline = new object();
            Reject<NotSupportedException>(() => Select(), "SRP startup");
            Reject<InvalidOperationException>(() => owner.Begin(scene), "Pipeline switched");
            check(scene.HdrWrites==1, "Refusal before mutation");
        }
        finally { GraphicsSettings.currentRenderPipeline = pipeline; }

        var left = owner.Begin(scene);
        using (left)
        {
            check(!scene.allowHDR && other.allowHDR, "Only borrowed camera during draw");
            Reject<InvalidOperationException>(() => owner.Begin(other), "No nested borrow");
        }
        check(scene.allowHDR && scene.HdrWrites==3, "Restored between eyes");
        Reject<ApplicationException>(() => {
            using (owner.Begin(scene))
            {
                left.Dispose();
                check(!scene.allowHDR, "Old scope cannot release next eye");
                throw new ApplicationException();
            }
        }, "Render fault propagates");
        check(scene.allowHDR && scene.HdrWrites==5, "Restored on draw fault");
        var off = new Camera();
        using (owner.Begin(off)) { }
        check(off.HdrWrites==0, "Already disabled stays untouched");
        foreach (bool initial in new[]{false,true})
        {
            var game = new Camera {allowHDR=initial};
            var lease = Select();
            Reject<InvalidOperationException>(() => {
                using (lease.Begin(game)) game.allowHDR=true;
            }, "Game reclaimed camera");
            Reject<InvalidOperationException>(() => lease.Begin(game), "No reassertion");
            check(game.allowHDR && game.HdrWrites==(initial?3:2), "No write over game edit");
        }
        var lost = new Camera {allowHDR=true};
        Reject<InvalidOperationException>(() => {
            using (Select().Begin(lost)) UnityEngine.Object.Destroy(lost);
        }, "Destroyed camera");
        check(lost.HdrWrites==2, "No restore on destroyed object");
        scene.AfterHdrWrite = value => { if (!value) throw new ApplicationException(); };
        Reject<ApplicationException>(() => Select().Begin(scene), "Setter throws after mutation");
        check(scene.allowHDR, "Failed acquisition rolled back");
        scene.AfterHdrWrite = value => { if (!value) scene.allowHDR=true; };
        Reject<InvalidOperationException>(() => Select().Begin(scene), "Disabled value refused");
        scene.AfterHdrWrite = value => { if (value) scene.allowHDR=false; };
        Reject<InvalidOperationException>(() => owner.Begin(scene).Dispose(), "Restore refused");
        check(!scene.allowHDR, "Do not force a contested restore");
        Reject<InvalidOperationException>(() => owner.Begin(other), "Restoration failure latched");
    }
}
