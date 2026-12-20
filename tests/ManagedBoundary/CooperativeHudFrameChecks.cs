using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ugevr;
using UnityEngine;

internal static class CooperativeHudFrameChecks
{
    internal static void Run(Action<bool,string> check,string evidence=null)
    {
        var first=new RenderTexture {width=16,height=12};
        var second=new RenderTexture {width=16,height=12};
        var ordinary=new RenderTexture {width=16,height=12};
        var alternate=new RenderTexture {width=16,height=12};
        var source=new object();
        var replacement=new object();
        var pixels=new Dictionary<RenderTexture,byte[]> {
            {first,new byte[16*12*4]}, {second,new byte[16*12*4]},
            {ordinary,new byte[16*12*4]}, {alternate,new byte[16*12*4]}
        };
        var ordinaryPixels=pixels[ordinary];
        ordinaryPixels[0]=13;
        ordinaryPixels[1]=37;
        ordinaryPixels[2]=71;
        ordinaryPixels[3]=255;
        var ordinaryBefore=(byte[])ordinaryPixels.Clone();
        int draws=0;
        bool injectFailure=false,blue=true;
        var previous=RenderTexture.active;
        var priorCamera=Camera.current;
        var priorClear=GL.ClearAction;
        bool priorSrgb=GL.sRGBWrite,priorInvert=GL.invertCulling;
        int initialStack=GL.MatrixDepth;
        Action insideDraw=null;
        byte[] firstFrame,heldFrame,recoveredFrame;
        var session=new CooperativeHudFrames(first,second,target =>
        {
            draws++;
            check(target==RenderTexture.active && target!=ordinary && target!=alternate,
                "host draw sees only an owned private target");
            var image=pixels[target];
            for (int y=4;y<(injectFailure?5:8);y++)
            for (int x=5;x<11;x++)
            {
                int offset=(y*16+x)*4;
                image[offset+(blue?2:1)]=255;
                image[offset+3]=255;
            }
            insideDraw?.Invoke();
            if (injectFailure) throw new InvalidOperationException("fixture draw interrupted");
        });

        void Refuse(Action action,string message)
        {
            try { action(); }
            catch (InvalidOperationException error)
            {
                check(error.Message.Contains(message),"expected HUD refusal: "+message);
                return;
            }
            check(false,"unexpected HUD frame admission: "+message);
        }

        byte[] Snapshot(RenderTexture target) => (byte[])pixels[target].Clone();

        try
        {
            RenderTexture.active=ordinary;
            Camera.current=null;
            GL.sRGBWrite=false;
            GL.invertCulling=true;
            GL.ClearAction=(depth,color,value) => Array.Clear(pixels[RenderTexture.active],0,16*12*4);
            check(!session.Render(false,source,ordinary) && session.Current(source,ordinary)==null && draws==0,
                "initial ordinary pass does not publish, clear or draw");
            insideDraw=() => check(session.Current(source,ordinary)==null,"first draw is private until complete");
            check(session.Render(true,source,ordinary) && session.Current(source,ordinary)==first,
                "successful first draw publishes the first private buffer");
            firstFrame=Snapshot(first);
            insideDraw=() =>
            {
                check(session.Current(source,ordinary)==first,"partially drawn buffer is never visible");
                Refuse(() => session.Reset(),"cannot be reentrant");
            };
            injectFailure=true;
            blue=false;
            Refuse(() => session.Render(true,source,ordinary),"fixture draw interrupted");
            check(session.Current(source,ordinary)==first && !Snapshot(second).SequenceEqual(firstFrame),
                "same-route failure leaves the preceding complete target visible");
            check(RenderTexture.active==ordinary && !GL.sRGBWrite && GL.invertCulling && GL.MatrixDepth==initialStack,
                "failed draw restores caller target and graphics state");
            heldFrame=Snapshot(session.Current(source,ordinary));
            check(heldFrame.SequenceEqual(firstFrame),"visible image is byte-identical during failed replacement");

            insideDraw=null;
            injectFailure=false;
            check(session.Render(true,source,ordinary) && session.Current(source,ordinary)==second,
                "successful recovery atomically replaces the visible target");
            recoveredFrame=Snapshot(second);
            check(!recoveredFrame.SequenceEqual(firstFrame),"recovered image is distinct");
            check(session.Current(replacement,ordinary)==null && session.Current(source,alternate)==null,
                "a different source or ordinary target cannot read the current image");

            int before=draws;
            check(!session.Render(false,replacement,ordinary) && session.Current(source,ordinary)==null &&
                session.Current(replacement,ordinary)==null && draws==before,
                "source transition revokes the prior image without drawing");
            injectFailure=true;
            Refuse(() => session.Render(true,replacement,ordinary),"fixture draw interrupted");
            check(session.Current(replacement,ordinary)==null,"a failed first draw on replacement cannot expose the old image");
            injectFailure=false;
            check(session.Render(true,replacement,ordinary),"replacement source can publish a fresh draw");
            check(!session.Render(false,replacement,alternate) && session.Current(replacement,ordinary)==null &&
                session.Current(replacement,alternate)==null,"ordinary target transition revokes the last result");

            RenderTexture.active=alternate;
            check(session.Render(true,replacement,alternate),"new ordinary target can capture");
            second.created=false;
            check(session.Current(replacement,alternate)==null,"loss of either private target revokes visibility");
            second.created=true;
            check(session.Current(replacement,alternate)==null,"target recreation cannot resurrect a revoked image");
            check(session.Render(true,replacement,alternate),"valid targets can capture again");
            Refuse(() => session.Render(true,replacement,first),"lost its source or target");
            check(session.Current(replacement,alternate)==null,"target alias revokes instead of presenting stale pixels");
            check(session.Render(true,replacement,alternate),"recovery after a rejected route succeeds");
            insideDraw=() =>
            {
                first.created=false;
                check(session.CurrentPresentation(replacement,alternate)==null,
                    "observed resource loss retires the front during the draw");
                first.created=true;
            };
            Refuse(() => session.Render(true,replacement,alternate),"changed during rendering");
            check(session.Current(replacement,alternate)==null &&
                RenderTexture.active==alternate && !GL.sRGBWrite && GL.invertCulling && GL.MatrixDepth==initialStack,
                "restoring the resource inside the callback cannot publish from the interrupted draw");
            insideDraw=null;
            check(session.Render(true,replacement,alternate) && session.Current(replacement,alternate)!=null,
                "a separate complete draw recovers after observed in-flight loss");
            session.Reset();
            check(session.Current(replacement,alternate)==null && !session.Render(false,replacement,alternate) &&
                session.Current(replacement,alternate)==null,"reset requires a fresh successful private draw");
            check(ordinaryPixels.SequenceEqual(ordinaryBefore),"ordinary image remains untouched across all transitions");
        }
        finally
        {
            RenderTexture.active=previous;
            Camera.current=priorCamera;
            GL.ClearAction=priorClear;
            GL.sRGBWrite=priorSrgb;
            GL.invertCulling=priorInvert;
        }

        if (evidence==null) return;
        if (Directory.Exists(evidence) || File.Exists(evidence))
            throw new InvalidOperationException("Use a fresh cooperative HUD recovery evidence directory.");
        Directory.CreateDirectory(evidence);
        File.WriteAllBytes(Path.Combine(evidence,"ordinary-before.rgba"),ordinaryBefore);
        File.WriteAllBytes(Path.Combine(evidence,"first.rgba"),firstFrame);
        File.WriteAllBytes(Path.Combine(evidence,"after-failure.rgba"),heldFrame);
        File.WriteAllBytes(Path.Combine(evidence,"recovered.rgba"),recoveredFrame);
        File.WriteAllBytes(Path.Combine(evidence,"ordinary-after.rgba"),ordinaryPixels);
        File.WriteAllText(Path.Combine(evidence,"trace.txt"),
            "managed-recovery\nfirst-published\nfailed-draw-kept-front\nrecovery-promoted-back\nsource-revoked\nordinary-target-revoked\nresource-loss-revoked\nreset-revoked\n");
    }
}
