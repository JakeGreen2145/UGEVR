using System;
using System.Collections.Generic;
using Ugevr;

// Mock URP / HDRP VolumeComponent hierarchy (uses public bool active field)
namespace UnityEngine.Rendering.Universal
{
    class VolumeComponent { public bool active = true; }
    sealed class Vignette : VolumeComponent { }
    sealed class LensDistortion : VolumeComponent { }
    sealed class ChromaticAberration : VolumeComponent { }
    sealed class Tonemapping : VolumeComponent { } // Safe effect: must NOT be suppressed
    sealed class VolumeProfile { public List<VolumeComponent> components = new List<VolumeComponent>(); }
}

// Mock HDRP SSR
namespace UnityEngine.Rendering.HighDefinition
{
    sealed class ScreenSpaceReflection { public bool active = true; }
}

// Mock PostProcessing v2 (uses BoolParameter active { public bool value; })
namespace UnityEngine.Rendering.PostProcessing
{
    sealed class BoolParameter { public bool value = true; }
    class PostProcessEffectSettings { public BoolParameter active = new BoolParameter(); }
    sealed class MotionBlur : PostProcessEffectSettings { }
    sealed class PostProcessProfile { public List<PostProcessEffectSettings> settings = new List<PostProcessEffectSettings>(); }
}

// Mock Custom SRP (PineDraw / MoonSRP) RendererFeature + Built-in MonoBehaviour
namespace PineDraw
{
    sealed class PineSSRFeature
    {
        bool m_Active = true;
        public bool isActive => m_Active;
        public void SetActive(bool active) { m_Active = active; }
    }

    sealed class PassRendererFeature
    {
        // Contains "ssR" inside "PassRenderer" — must NOT false-positive as SSR!
        bool m_Active = true;
        public bool isActive => m_Active;
        public void SetActive(bool active) { m_Active = active; }
    }
}

namespace MoonSRP
{
    sealed class MoonVignetteBehaviour
    {
        public bool enabled { get; set; } = true;
    }
}

static class Program
{
    sealed class FakeMaterialHandle : IPostFxMaterialHandle
    {
        readonly Dictionary<string, float> floats = new Dictionary<string, float>();
        public string ShaderName { get; set; }

        public void DefineFloat(string name, float value) => floats[name] = value;
        public bool HasFloatProperty(string propertyName) => floats.ContainsKey(propertyName);
        public float GetFloat(string propertyName) => floats[propertyName];
        public void SetFloat(string propertyName, float value) => floats[propertyName] = value;
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    static void TestSignatureCatalogAndFalsePositiveSafety()
    {
        var catalog = new PostFxSignatureCatalog();
        Assert(catalog.ClassifyType(typeof(UnityEngine.Rendering.Universal.Vignette)) == PostFxHazardKind.Vignette, "URP Vignette");
        Assert(catalog.ClassifyType(typeof(UnityEngine.Rendering.Universal.LensDistortion)) == PostFxHazardKind.LensDistortion, "URP LensDistortion");
        Assert(catalog.ClassifyType(typeof(UnityEngine.Rendering.Universal.ChromaticAberration)) == PostFxHazardKind.ChromaticAberration, "URP ChromaticAberration");
        Assert(catalog.ClassifyType(typeof(UnityEngine.Rendering.HighDefinition.ScreenSpaceReflection)) == PostFxHazardKind.ScreenSpaceReflections, "HDRP SSR");
        Assert(catalog.ClassifyType(typeof(PineDraw.PineSSRFeature)) == PostFxHazardKind.ScreenSpaceReflections, "Custom SRP PineSSRFeature");
        Assert(catalog.ClassifyType(typeof(PineDraw.PassRendererFeature)) == PostFxHazardKind.None, "PassRendererFeature must NOT false-positive as SSR");
        Assert(catalog.ClassifyType(typeof(UnityEngine.Rendering.Universal.Tonemapping)) == PostFxHazardKind.None, "Tonemapping is VR-safe");

        // Allowlist override
        catalog.AllowName("PineSSRFeature");
        Assert(catalog.ClassifyType(typeof(PineDraw.PineSSRFeature)) == PostFxHazardKind.None, "Allowlisted SSR skipped");

        // Custom studio override
        catalog.RegisterCustomSignature("CustomWobblePass", PostFxHazardKind.LensDistortion);
        Assert(catalog.ClassifyName("CustomWobblePass") == PostFxHazardKind.LensDistortion, "Custom signature override");
    }

    sealed class CustomVignette
    {
        bool active { get; set; } = true;
        public bool enabled { get; private set; } = true;
        public bool InternalState => active;
    }

    static void TestCrossPipelineSuppressionAndExactRestore()
    {
        var custom = new CustomVignette();
        var toggles = new PostFxNeutralizer();
        Assert(toggles.RegisterTarget(custom), "Custom toggle registered");
        using (toggles.BeginScope())
            Assert(!custom.enabled && custom.InternalState, "Select the public control and preserve private state");
        Assert(custom.enabled, "Restore through a private setter");

        var urpProfile = new UnityEngine.Rendering.Universal.VolumeProfile();
        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var distortion = new UnityEngine.Rendering.Universal.LensDistortion { active = true };
        var chromatic = new UnityEngine.Rendering.Universal.ChromaticAberration { active = false }; // Already off
        var tonemap = new UnityEngine.Rendering.Universal.Tonemapping { active = true };
        urpProfile.components.Add(vignette);
        urpProfile.components.Add(distortion);
        urpProfile.components.Add(chromatic);
        urpProfile.components.Add(tonemap);

        var ppv2Profile = new UnityEngine.Rendering.PostProcessing.PostProcessProfile();
        var motionBlur = new UnityEngine.Rendering.PostProcessing.MotionBlur();
        ppv2Profile.settings.Add(motionBlur);

        var ssrFeature = new PineDraw.PineSSRFeature();
        var passFeature = new PineDraw.PassRendererFeature();
        var moonVignette = new MoonSRP.MoonVignetteBehaviour { enabled = true };

        var uberMat = new FakeMaterialHandle { ShaderName = "Hidden/Universal Render Pipeline/UberPost" };
        uberMat.DefineFloat("_Vignette_Settings", 0.45f);
        uberMat.DefineFloat("_ChromaticAberration_Amount", 0.25f);

        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        Assert(neutralizer.RegisterVolumeProfile(urpProfile) == 3, "3 hazard components registered from URP profile");
        Assert(neutralizer.RegisterVolumeProfile(ppv2Profile) == 1, "1 hazard component registered from PPv2 profile");
        Assert(neutralizer.RegisterRendererFeatures(new object[] { ssrFeature, passFeature }) == 1, "1 hazard RendererFeature registered");
        Assert(neutralizer.RegisterTarget(moonVignette), "MoonVignetteBehaviour registered");
        Assert(neutralizer.RegisterShaderMaterial(uberMat) == 2, "2 material float params registered");

        using (neutralizer.BeginScope())
        {
            Assert(!vignette.active, "URP Vignette suppressed");
            Assert(!distortion.active, "URP LensDistortion suppressed");
            Assert(!chromatic.active, "Already-inactive ChromaticAberration remains off");
            Assert(tonemap.active, "Safe Tonemapping untouched");
            Assert(!motionBlur.active.value, "PPv2 MotionBlur suppressed");
            Assert(!ssrFeature.isActive, "Custom SRP PineSSRFeature suppressed");
            Assert(passFeature.isActive, "Safe PassRendererFeature untouched");
            Assert(!moonVignette.enabled, "MoonVignetteBehaviour suppressed");
            Assert(uberMat.GetFloat("_Vignette_Settings") == 0f, "Material vignette zeroed");
            Assert(uberMat.GetFloat("_ChromaticAberration_Amount") == 0f, "Material chromatic aberration zeroed");

            var report = neutralizer.GetReport();
            Assert(report.ActiveSuppressed == 7, "7 active targets suppressed, got " + report.ActiveSuppressed);
            Assert((report.SuppressedHazards & PostFxHazardKind.Vignette) != 0, "Report includes Vignette");
            Assert((report.SuppressedHazards & PostFxHazardKind.ScreenSpaceReflections) != 0, "Report includes SSR");
        }

        // Exact restoration after scope exit
        Assert(vignette.active, "URP Vignette restored");
        Assert(distortion.active, "URP LensDistortion restored");
        Assert(!chromatic.active, "Already-inactive ChromaticAberration NOT turned on");
        Assert(tonemap.active, "Tonemapping unchanged");
        Assert(motionBlur.active.value, "PPv2 MotionBlur restored");
        Assert(ssrFeature.isActive, "PineSSRFeature restored");
        Assert(moonVignette.enabled, "MoonVignetteBehaviour restored");
        Assert(uberMat.GetFloat("_Vignette_Settings") == 0.45f, "Material vignette exact restore");
        Assert(uberMat.GetFloat("_ChromaticAberration_Amount") == 0.25f, "Material chromatic aberration exact restore");
    }

    static void TestGameMutationRelinquishesOwnership()
    {
        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(vignette);

        using (neutralizer.BeginScope())
        {
            Assert(!vignette.active, "Suppressed during eye render");
            // Simulate game script forcibly re-enabling vignette mid-render
            vignette.active = true;
        }

        var report = neutralizer.GetReport();
        Assert(report.GameMutatedCount == 1, "Detected game mutation");
        Assert(vignette.active, "Game's mutated state preserved");

        // Subsequent scopes must respect relinquished ownership and not fight the game
        using (neutralizer.BeginScope())
        {
            Assert(vignette.active, "Ownership relinquished on subsequent scope");
        }
    }

    static void TestZeroAllocationHotPath()
    {
        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var motionBlur = new UnityEngine.Rendering.PostProcessing.MotionBlur();
        var ssrFeature = new PineDraw.PineSSRFeature();
        var moonVignette = new MoonSRP.MoonVignetteBehaviour { enabled = true };

        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(vignette);
        neutralizer.RegisterTarget(motionBlur);
        neutralizer.RegisterTarget(ssrFeature);
        neutralizer.RegisterTarget(moonVignette);

        // Warmup JIT
        for (int i = 0; i < 10; ++i)
        {
            using (neutralizer.BeginScope()) { }
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            using (neutralizer.BeginScope())
            {
                if (vignette.active || motionBlur.active.value || ssrFeature.isActive || moonVignette.enabled)
                    throw new InvalidOperationException("Target not suppressed");
            }
            if (!vignette.active || !motionBlur.active.value || !ssrFeature.isActive || !moonVignette.enabled)
                throw new InvalidOperationException("Target not restored");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert(after == before, "Expected 0 B hot-path allocations across 1,000 scope toggles, got " + (after - before));
    }

    sealed class ThrowingVignetteBehaviour
    {
        bool state = true;
        public bool ThrowAfterMutateOnDisable;
        public bool ThrowOnEnable;
        public List<string> OrderLog;
        public string Label;

        public bool enabled
        {
            get => state;
            set
            {
                state = value;
                if (value && OrderLog != null) OrderLog.Add("restore:" + Label);
                if (!value && ThrowAfterMutateOnDisable)
                    throw new InvalidOperationException("Disable threw after mutating state");
                if (value && ThrowOnEnable)
                    throw new InvalidOperationException("Enable threw during restore");
            }
        }
    }

    static void TestThrowingSetterRollsBackMutatedAndPriorEntries()
    {
        var first = new ThrowingVignetteBehaviour { Label = "first" };
        var second = new ThrowingVignetteBehaviour { Label = "second", ThrowAfterMutateOnDisable = true };
        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(first);
        neutralizer.RegisterTarget(second);

        bool threw = false;
        try
        {
            using (neutralizer.BeginScope()) { }
        }
        catch (InvalidOperationException ex)
        {
            threw = ex.Message.Contains("Disable threw");
        }

        Assert(threw, "Primary setter exception propagated");
        Assert(!neutralizer.IsInScope, "Neutralizer exited scope after failure");
        Assert(first.enabled, "Earlier entry restored after setter failure");
        Assert(second.enabled, "Mutated-then-threw entry also restored because intent was recorded before mutation");
    }

    static void TestIndependentReverseOrderRestoreAndCombinedFailure()
    {
        var log = new List<string>();
        var first = new ThrowingVignetteBehaviour { Label = "first", OrderLog = log };
        var second = new ThrowingVignetteBehaviour { Label = "second", ThrowOnEnable = true, OrderLog = log };
        var third = new ThrowingVignetteBehaviour { Label = "third", OrderLog = log };

        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(first);
        neutralizer.RegisterTarget(second);
        neutralizer.RegisterTarget(third);

        bool cleanupThrew = false;
        try
        {
            using (neutralizer.BeginScope())
            {
                Assert(!first.enabled && !second.enabled && !third.enabled, "All three suppressed");
            }
        }
        catch (InvalidOperationException ex)
        {
            cleanupThrew = ex.Message.Contains("Enable threw");
        }

        Assert(cleanupThrew, "Cleanup exception propagated on Dispose");
        Assert(first.enabled && third.enabled, "Both non-throwing entries restored despite middle throw");
        Assert(log.Count == 3 && log[0] == "restore:third" && log[1] == "restore:second" && log[2] == "restore:first",
            "Entries restored in strict reverse acquisition order");

        // Combined primary + cleanup failure: both exceptions preserved via PostFxScopeException
        var a = new ThrowingVignetteBehaviour { Label = "a", ThrowOnEnable = true };
        var b = new ThrowingVignetteBehaviour { Label = "b", ThrowAfterMutateOnDisable = true };
        var combinedNeutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        combinedNeutralizer.RegisterTarget(a);
        combinedNeutralizer.RegisterTarget(b);

        PostFxScopeException combined = null;
        try
        {
            using (combinedNeutralizer.BeginScope()) { }
        }
        catch (PostFxScopeException ex)
        {
            combined = ex;
        }

        Assert(combined != null, "Combined failure threw PostFxScopeException");
        Assert(combined.PrimaryException != null && combined.PrimaryException.Message.Contains("Disable threw"),
            "Primary exception preserved");
        Assert(combined.CleanupException != null && combined.CleanupException.Message.Contains("Enable threw"),
            "Cleanup exception preserved");
        Assert(b.enabled, "Second entry still restored despite first throwing on restore");
    }

    static void TestStaleCopiedScopeCannotEndLaterScope()
    {
        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(vignette);

        var scope1 = neutralizer.BeginScope();
        var staleCopy = scope1; // Struct copy holding generation 1
        Assert(!vignette.active, "Scope 1 suppressed vignette");
        scope1.Dispose();
        Assert(vignette.active && !neutralizer.IsInScope, "Scope 1 restored vignette");

        using (var scope2 = neutralizer.BeginScope())
        {
            Assert(!vignette.active && neutralizer.IsInScope, "Scope 2 active");
            // Disposing stale copy from generation 1 MUST NOT end scope 2!
            staleCopy.Dispose();
            Assert(!vignette.active && neutralizer.IsInScope, "Stale Scope.Dispose() ignored during Scope 2");
        }

        Assert(vignette.active && !neutralizer.IsInScope, "Scope 2 properly restored on its own Dispose");
    }

    sealed class ReentrantVignetteBehaviour
    {
        bool state = true;
        public Action OnRestore;
        public bool enabled
        {
            get => state;
            set
            {
                state = value;
                if (value && OnRestore != null) OnRestore();
            }
        }
    }

    static void TestReentrantCallbackDuringRestoreIsGuarded()
    {
        var first = new MoonSRP.MoonVignetteBehaviour { enabled = true };
        var reentrant = new ReentrantVignetteBehaviour();
        var neutralizer = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        neutralizer.RegisterTarget(first);
        neutralizer.RegisterTarget(reentrant);

        bool beginBlocked = false;
        bool clearBlocked = false;
        reentrant.OnRestore = () =>
        {
            try { neutralizer.BeginScope(); }
            catch (InvalidOperationException) { beginBlocked = true; }
            try { neutralizer.Clear(); }
            catch (InvalidOperationException) { clearBlocked = true; }
        };

        using (neutralizer.BeginScope())
        {
            Assert(!first.enabled && !reentrant.enabled, "Both suppressed");
        }

        Assert(beginBlocked, "Re-entrant BeginScope() blocked while EndScopeCore() is still restoring");
        Assert(clearBlocked, "Re-entrant Clear() blocked while EndScopeCore() is still restoring");
        Assert(!neutralizer.IsInScope, "inScope released after EndScopeCore() finished");
        Assert(first.enabled && reentrant.enabled, "Both entries restored cleanly");
    }

    static int Main()
    {
        TestSignatureCatalogAndFalsePositiveSafety();
        TestCrossPipelineSuppressionAndExactRestore();
        TestGameMutationRelinquishesOwnership();
        TestThrowingSetterRollsBackMutatedAndPriorEntries();
        TestIndependentReverseOrderRestoreAndCombinedFailure();
        TestStaleCopiedScopeCannotEndLaterScope();
        TestReentrantCallbackDuringRestoreIsGuarded();
        TestZeroAllocationHotPath();
        Console.WriteLine("PostFxNeutralizer tests passed (URP/HDRP/PPv2/CustomSRP/Material + exception/stale-scope/reentrancy safety + 0 B hot-path allocations).");
        return 0;
    }
}
