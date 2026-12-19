using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

internal static class TaaHistoryChecks
{
    sealed class Behaviour
    {
        public Func<Vector2,Matrix4x4> jitteredMatrixFunc;
        public Taa m_Taa = new Taa { m_HistoryTexture = new RenderTexture(), m_SampleIndex = 5, m_ResetHistory = false };
    }

    sealed class Taa
    {
        public Taa() {}
        public RenderTexture m_HistoryTexture;
        public int m_SampleIndex;
        public bool m_ResetHistory = true;
        public int Disables;
        public RenderTexture ReleasedTexture;
        public void OnDisable()
        {
            Disables++;
            ReleasedTexture = m_HistoryTexture;
            m_HistoryTexture = null;
        }
    }

    static Matrix4x4 Projection(float x)
    {
        var result = new Matrix4x4();
        result[0,0] = .875f;
        result[1,1] = 1.5f;
        result[0,2] = x;
        result[1,2] = -.0625f;
        result[2,2] = -1.25f;
        result[2,3] = -2.25f;
        result[3,2] = -1;
        return result;
    }

    static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; i++) if (a[i] != b[i]) return false;
        return true;
    }

    public static void Run(Action<bool,string> assert)
    {
        var desktop = Projection(.03125f);
        var camera = new Camera { nonJitteredProjectionMatrix = desktop,
            useJitteredProjectionMatrixForTransparentRendering = true };
        var offset = new Vector2(.25f, -.375f);
        var owner = new Behaviour();
        var game = owner.m_Taa;
        var gameTexture = game.m_HistoryTexture;
        bool DesktopRestored(Behaviour behaviour, Taa original) =>
            behaviour.m_Taa == original && behaviour.jitteredMatrixFunc == null &&
            Same(camera.nonJitteredProjectionMatrix, desktop) && camera.useJitteredProjectionMatrixForTransparentRendering;

        void Restored(Behaviour behaviour, Taa original) =>
            assert(DesktopRestored(behaviour, original), "Restore desktop TAA component, callback and camera fields");

        bool RenderEye(Behaviour behaviour, Matrix4x4 stable, Vector2 jitter, int width, int height)
        {
            var taa = behaviour.m_Taa;
            camera.nonJitteredProjectionMatrix = stable;
            camera.useJitteredProjectionMatrixForTransparentRendering = false;
            var projected = behaviour.jitteredMatrixFunc(jitter);
            camera.projectionMatrix=projected;
            Camera.onPreRender(camera);
            var expected = stable;
            expected[0,2] += 2*jitter.x/width;
            expected[1,2] += 2*jitter.y/height;
            taa.m_SampleIndex=(taa.m_SampleIndex+1)%8;
            taa.m_HistoryTexture = new RenderTexture { width=width,height=height };
            taa.m_ResetHistory = false;
            return Same(projected, expected);
        }

        void Render(Behaviour behaviour, Matrix4x4 stable, Vector2 jitter, int width, int height, bool verifyProjection = true)
        {
            bool matched = RenderEye(behaviour, stable, jitter, width, height);
            if (verifyProjection) assert(matched, "Scale ordered pixel offsets against each asymmetric eye projection");
        }

        Taa[] Pair(StereoTaaHistory history, Behaviour behaviour, ulong generation, int width, int height,
                   string scenario, Taa[] previous = null, int frames = 1)
        {
            var original = behaviour.m_Taa;
            var eyes = new Taa[2];
            string RenderPair()
            {
                var priorTextures = previous == null ? null : new[] { previous[0].m_HistoryTexture, previous[1].m_HistoryTexture };
                if (!history.BeginPair(behaviour, camera, generation, width, height)) return "owner refused";
                int leftSample = -1;
                for (int eye = 0; eye < 2; eye++)
                {
                    var stable = Projection(eye == 0 ? -.125f : .125f);
                    using (history.BeginEye(eye, stable))
                    {
                        var current = eyes[eye] = behaviour.m_Taa;
                        if (current == original || (eye == 1 && current == eyes[0]))
                            return $"eye {eye} shares a TAA instance";
                        if (previous == null)
                        {
                            if (current.m_HistoryTexture != null) return $"eye {eye} borrowed an existing texture";
                        }
                        else if (current != previous[eye] || priorTextures[eye] == null ||
                                 current.m_HistoryTexture != priorTextures[eye])
                            return $"eye {eye} lost its own committed history";
                        if (eye == 0) leftSample = current.m_SampleIndex;
                        else if (current.m_SampleIndex != leftSample) return "initial sample indices differ";
                        if (!RenderEye(behaviour, stable, offset, width, height)) return $"eye {eye} jitter mismatch";
                        history.VerifyEye();
                    }
                    if (!DesktopRestored(behaviour, original)) return $"eye {eye} left desktop state changed";
                }
                history.CommitPair();
                if (eyes[0].m_SampleIndex != eyes[1].m_SampleIndex) return "committed sample indices differ";
                if (eyes[0].m_HistoryTexture == eyes[1].m_HistoryTexture) return "committed textures alias";
                return null;
            }

            Series.Verify(assert, scenario + " frame", 1, frames + 1, _ => RenderPair());
            return eyes;
        }

        void Released(Taa[] pair, string reason)
        {
            Series.Check(assert, "Release retired eye history once on " + reason, 0, 2,
                         eye => pair[eye].Disables == 1 && pair[eye].m_HistoryTexture == null);
        }

        // Resolve synthetic pixels by the texture selected by the real adapter.
        // Object motion is two pixels per frame, stereo disparity is two pixels.
        int[,] Resolve(int width, int frame, int eye, int[,] prior)
        {
            var pixels = new int[2,width*8];
            int start = 3 + 2*frame + 2*eye;
            for (int y = 2; y < 6; y++)
                for (int x = start; x < start+6; x++)
                    pixels[eye,y*width+x] = 128;
            if (prior != null)
                for (int c = 0; c < 2; c++)
                    for (int i = 0; i < width*8; i++)
                        pixels[c,i] = (pixels[c,i]+prior[c,i])/2;
            return pixels;
        }

        // Analytic coverage and closed-form weights, independent of texture selection.
        (int foreign, int foreignExposed, int mismatch, int exposed, int trails)
            Score(int[,] pixels, int width, int frame, int eye, int first)
        {
            int foreign=0, foreignExposed=0, mismatch=0, exposed=0, trails=0;
            for (int i = 0; i < width*8; i++)
            {
                int x = i%width - (eye == 0 ? 3 : 5), y = i/width;
                bool Covered(int t) => y >= 2 && y <= 5 && x >= t*2 && x <= t*2+5;
                int expected = 0;
                for (int t = first; t <= frame; t++)
                    if (Covered(t)) expected += 128 >> (frame-t+(t == first ? 0 : 1));
                if (pixels[eye,i] != expected) mismatch++;
                bool wrong = pixels[1-eye,i] != 0;
                if (wrong) foreign++;
                if (frame > 0 && Covered(frame-1) && !Covered(frame))
                {
                    exposed++;
                    if (wrong) foreignExposed++;
                    if (pixels[eye,i] != 0) trails++;
                }
            }
            return (foreign,foreignExposed,mismatch,exposed,trails);
        }

        using (var chart = new StereoTaaHistory(typeof(Behaviour)))
        {
            var images = new Dictionary<RenderTexture,int[,]>();
            var lastTexture = new RenderTexture[2];
            int exposed=0, trails=0, totalForeign=0;
            // Explicit first valid sample after generation, resize and right-eye loss.
            int[] first = {0,0,0,3,3,5,5,7,7};
            for (int frame = 0; frame < first.Length; frame++)
            {
                int width = frame < 5 ? 32 : 36;
                if (frame == 7) lastTexture[1].created = false;
                var previous = (RenderTexture[])lastTexture.Clone();
                assert(chart.BeginPair(owner,camera,frame < 3 ? 1UL : 2UL,width,8), "Moving chart opens pair");
                for (int eye = 0; eye < 2; eye++)
                {
                    var stable = Projection(eye == 0 ? -.125f : .125f);
                    using (chart.BeginEye(eye,stable))
                    {
                        var selected = owner.m_Taa.m_HistoryTexture;
                        var pixels = Resolve(width,frame,eye,selected == null ? null : images[selected]);
                        var score = Score(pixels,width,frame,eye,first[frame]);
                        assert(score.foreign == 0 && score.foreignExposed == 0 && score.mismatch == 0,
                               $"Moving chart frame {frame} eye {eye} score {score}");
                        exposed += score.exposed;
                        trails += score.trails;
                        totalForeign += score.foreign;
                        if (frame == 1 && eye == 1)
                        {
                            var swap = Score(Resolve(width,frame,eye,images[previous[0]]),width,frame,eye,0);
                            assert(swap.foreign == 24 && swap.foreignExposed == 8, "Detect swapped history across exposed strip");
                        }
                        if (frame == 3)
                        {
                            var stale = Score(Resolve(width,frame,eye,images[previous[eye]]),width,frame,eye,3);
                            assert(stale.trails == 8 && stale.mismatch > 0, "Detect same-eye trails across generation reset");
                        }
                        Render(owner,stable,offset,width,8);
                        chart.VerifyEye();
                        lastTexture[eye] = owner.m_Taa.m_HistoryTexture;
                        images.Add(lastTexture[eye],pixels);
                    }
                    Restored(owner,game);
                }
                chart.CommitPair();
            }
            assert(exposed == 128 && trails == 80, "Only continuous pairs retain same-eye trails on the exposed strips");
            Console.WriteLine($"Moving TAA chart: exposed={exposed} sameEyeTrails={trails} foreign={totalForeign}");
        }

        var replacement = new Behaviour();
        var otherDesktop = replacement.m_Taa;
        Taa[] last;
        using (var history = new StereoTaaHistory(typeof(Behaviour)))
        {
            var first = Pair(history, owner, 1, 1024, 512, "initial pair");
            var sample = first[0].m_SampleIndex;
            Pair(history, owner, 1, 1024, 512, "reuse", first);
            assert(first[0].m_SampleIndex == sample + 1, "Unchanged pair continues the previous sample sequence");
            Pair(history, owner, 1, 1024, 512, "sample wrap", first, frames: 6);
            assert(first[0].m_SampleIndex==0 && first[1].m_SampleIndex==0,"Both eight-sample cycles wrap together");
            var generation = Pair(history, owner, 2, 1024, 512, "generation change");
            Released(first, "generation change");
            var resized = Pair(history, owner, 2, 512, 1024, "resize");
            Released(generation, "target resize");
            last = Pair(history, replacement, 2, 512, 1024, "owner replacement");
            Released(resized, "behaviour replacement");
        }
        Released(last, "disposal");
        assert(owner.m_Taa == game && game.Disables == 0 && game.m_SampleIndex == 5 &&
               game.m_HistoryTexture == gameTexture && replacement.m_Taa == otherDesktop && otherDesktop.Disables == 0,
               "No stereo operation resets or advances either desktop history");

        var cancelled = new StereoTaaHistory(typeof(Behaviour));
        cancelled.BeginPair(owner, camera, 1, 1024, 512);
        using (cancelled.BeginEye(0, Projection(0)))
        {
            var borrowed=owner.m_Taa;
            camera.nonJitteredProjectionMatrix = Projection(0);
            camera.useJitteredProjectionMatrixForTransparentRendering = false;
            cancelled.Dispose();
            assert(owner.m_Taa==borrowed && borrowed.Disables==0,
                   "Cancellation cannot route a running eye callback to the desktop component");
            Render(owner,Projection(0),offset,1024,512);
            Reject(cancelled.VerifyEye,"an eye cancelled during rendering");
        }
        Restored(owner, game);
        var listeners=Camera.onPreRender;
        foreach(string fault in new[] { "stale", "alias", "duplicate", "missing", "drift", "size", "lost" })
        {
            using var history = new StereoTaaHistory(typeof(Behaviour));
            var first = Pair(history, owner, 1, 1024, 512, "setup before " + fault);
            var old=first[0].m_HistoryTexture;
            history.BeginPair(owner,camera,1,1024,512);
            var eye=Projection(-.125f);
            using(history.BeginEye(0,eye))
            {
                if(fault=="missing" || fault=="drift")
                {
                    camera.nonJitteredProjectionMatrix=eye;
                    camera.projectionMatrix=owner.jitteredMatrixFunc(offset);
                    if(fault=="drift")
                    {
                        camera.projectionMatrix=eye;
                        Camera.onPreRender(camera);
                    }
                    owner.m_Taa.m_SampleIndex++;
                    owner.m_Taa.m_HistoryTexture=new RenderTexture {width=1024,height=512};
                }
                else
                {
                    Render(owner,eye,offset,1024,512);
                    if(fault=="stale") owner.m_Taa.m_HistoryTexture=old;
                    if(fault=="alias") owner.m_Taa.m_HistoryTexture=gameTexture;
                    if(fault=="duplicate") Camera.onPreRender(camera);
                    if(fault=="size") owner.m_Taa.m_HistoryTexture.width++;
                    if(fault=="lost") owner.m_Taa.m_HistoryTexture.created=false;
                }
                Reject(history.VerifyEye,fault+" TAA output");
            }
            Restored(owner,game);
            Released(first,fault);
            assert(Camera.onPreRender==listeners && game.m_HistoryTexture==gameTexture,
                   "Fault cleanup leaves the desktop history and listeners alone");
        }
        Reject(cancelled.CommitPair,"a cancelled pair");

        void Reject(Action action, string reason)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidOperationException) { rejected = true; }
            assert(rejected, "Reject " + reason);
        }

        Func<Vector2,Matrix4x4> foreign = _ => desktop;
        foreach (string fault in new[] { "lost", "reset", "sample", "size", "replacement", "alias" })
        {
            using var history = new StereoTaaHistory(typeof(Behaviour));
            var old = Pair(history, owner, 1, 1024, 512, "setup before " + fault);
            var left = old[0].m_HistoryTexture;
            var right = old[1];
            if (fault == "lost") right.m_HistoryTexture.created = false;
            if (fault == "reset") right.m_ResetHistory = true;
            if (fault == "sample") right.m_SampleIndex++;
            if (fault == "size") right.m_HistoryTexture.height++;
            if (fault == "replacement") right.m_HistoryTexture = new RenderTexture {width=1024,height=512};
            if (fault == "alias") right.m_HistoryTexture = left;
            var fresh = Pair(history, owner, 1, 1024, 512, "recovery after " + fault);
            Released(old, fault + " between frames");
            assert(fresh[0].m_SampleIndex == 1 && fresh[1].m_SampleIndex == 1,
                   "Restart both sample sequences after " + fault);
            assert(old[0].ReleasedTexture == left, "Retire the left texture exactly once");
            if (fault == "replacement" || fault == "alias")
                assert(right.ReleasedTexture == null, "Never release a substituted right texture");
        }

        foreach (string fault in new[] { "before-right", "right-alias", "before-commit", "delegate", "owner" })
        {
            using var history = new StereoTaaHistory(typeof(Behaviour));
            var old = Pair(history, owner, 1, 1024, 512, "setup before " + fault);
            history.BeginPair(owner, camera, 1, 1024, 512);
            for (int eye = 0; eye < 2; ++eye)
            {
                var stable = Projection(eye == 0 ? -.125f : .125f);
                if (eye == 1 && fault == "before-right")
                {
                    old[1].m_HistoryTexture.created = false;
                    Reject(() => history.BeginEye(1, stable), "a lost right history before borrowing");
                    break;
                }
                using (history.BeginEye(eye, stable))
                {
                    Render(owner, stable, offset, 1024, 512);
                    if (eye == 1 && fault == "right-alias")
                    {
                        old[1].m_HistoryTexture = old[0].m_HistoryTexture;
                        Reject(history.VerifyEye, "right render aliasing the verified left texture");
                        break;
                    }
                    history.VerifyEye();
                }
            }
            if (fault == "before-commit") old[0].m_HistoryTexture.created = false;
            if (fault == "delegate") owner.jitteredMatrixFunc = foreign;
            if (fault == "owner") owner.m_Taa = new Taa { m_HistoryTexture = old[0].m_HistoryTexture };
            Reject(history.CommitPair, fault + " at commit");
            Released(old, fault);
            if (fault == "right-alias")
                assert(old[0].ReleasedTexture != null && old[1].ReleasedTexture == null,
                       "Return an aliased eye texture to the pool exactly once");
            if (fault == "owner")
            {
                assert(owner.m_Taa != game && old[0].ReleasedTexture == null,
                       "Preserve a new desktop owner and its adopted texture");
                owner.m_Taa = game;
            }
            if (fault == "delegate")
            {
                assert(owner.jitteredMatrixFunc == foreign, "Preserve the replacement projection delegate");
                owner.jitteredMatrixFunc = null;
            }
            Restored(owner, game);
            Pair(history, owner, 1, 1024, 512, "recovery after " + fault);
        }
        owner.jitteredMatrixFunc = foreign;
        Reject(() =>
        {
            using var history = new StereoTaaHistory(typeof(Behaviour));
            history.BeginPair(owner, camera, 1, 1024, 512);
            using (history.BeginEye(0, Projection(0))) {}
        }, "a pre-existing jitter override");
        assert(owner.jitteredMatrixFunc == foreign && owner.m_Taa == game, "Preserve a foreign jitter delegate");
        owner.jitteredMatrixFunc = null;

        Reject(() =>
        {
            using var history = new StereoTaaHistory(typeof(Behaviour));
            history.BeginPair(owner, camera, 1, 1024, 512);
            for (int eye = 0; eye < 2; eye++)
            {
                var stable = Projection(eye == 0 ? -.125f : .125f);
                using (history.BeginEye(eye, stable))
                {
                    Render(owner, stable, eye == 0 ? offset : new Vector2(offset.x, .125f), 1024, 512, eye == 0);
                    history.VerifyEye();
                }
            }
            history.CommitPair();
        }, "different offsets in one stereo pair");
        Restored(owner, game);
    }
}
