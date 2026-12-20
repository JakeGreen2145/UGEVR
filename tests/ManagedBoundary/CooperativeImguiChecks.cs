using System;
using System.IO;
using System.Linq;
using System.Threading;
using Ugevr;
using UnityEngine;

internal static class CooperativeImguiChecks
{
    internal static void Run(Action<bool,string> check,string evidence=null)
    {
        var ordinary=new RenderTexture {width=16,height=12};
        var destination=new RenderTexture {width=16,height=12,sRGB=true};
        var foreign=new RenderTexture {width=16,height=12};
        var ordinaryCamera=new Camera();
        var previous=RenderTexture.active;
        var current=Camera.current;
        var clear=GL.ClearAction;
        bool srgb=GL.sRGBWrite,invert=GL.invertCulling;
        int matrix=GL.MatrixDepth;
        int calls=0,clears=0;
        var privatePixels=new byte[16*12*4];
        var ordinaryPixels=new byte[16*12*4];
        ordinaryPixels[0]=13;
        ordinaryPixels[1]=37;
        ordinaryPixels[2]=71;
        ordinaryPixels[3]=255;
        var ordinaryBaseline=(byte[])ordinaryPixels.Clone();
        Action callback=null;
        var owned=new CooperativeImguiCapture(destination,actual =>
        {
            calls++;
            check(actual==destination && RenderTexture.active==destination && GL.sRGBWrite &&
                !GL.invertCulling && GL.MatrixDepth==matrix+1,
                "host draw sees the private target, flags and balanced camera-free scope");
            for (int y=4;y<8;y++)
            for (int x=5;x<11;x++)
            {
                int offset=(y*16+x)*4;
                privatePixels[offset+2]=255;
                privatePixels[offset+3]=255;
            }
            callback?.Invoke();
        });

        void Refuse(string reason,Action action)
        {
            try {action();}
            catch(InvalidOperationException error)
            {
                check(error.Message.Contains(reason),"expected refusal: "+reason);
                return;
            }
            check(false,"unexpectedly accepted private draw: "+reason);
        }

        void StateRestored()
        {
            check(RenderTexture.active==ordinary && !GL.sRGBWrite && GL.invertCulling && GL.MatrixDepth==matrix,
                "active target, both graphics flags and matrix stack restore exactly");
            check(ordinaryPixels.SequenceEqual(ordinaryBaseline),"ordinary framebuffer control is unchanged");
        }

        try
        {
            RenderTexture.active=ordinary;
            Camera.current=null;
            GL.sRGBWrite=false;
            GL.invertCulling=true;
            Action<bool,bool,Color> clearPrivate=(depth,color,value) =>
            {
                clears++;
                check(RenderTexture.active==destination && depth && color && value.Equals(Color.clear),
                    "only the private target receives a transparent clear");
                Array.Clear(privatePixels,0,privatePixels.Length);
            };
            GL.ClearAction=clearPrivate;

            check(!owned.Render(false,ordinary) && calls==0 && clears==0,"ordinary pass never calls or clears private draw");
            StateRestored();
            Refuse("live unshared target",() => owned.Render(true,destination));
            Camera.current=ordinaryCamera;
            Refuse("between camera renders",() => owned.Render(true,ordinary));
            check(Camera.current==ordinaryCamera,"foreign camera remains current on refusal");
            Camera.current=null;
            RenderTexture.active=destination;
            Refuse("live unshared target",() => owned.Render(true,ordinary));
            RenderTexture.active=ordinary;
            var uncreated=new CooperativeImguiCapture(new RenderTexture {created=false}, _ => calls++);
            Refuse("live unshared target",() => uncreated.Render(true,ordinary));
            check(calls==0 && clears==0,"all preflight refusals leave the host draw and private clear untouched");

            Exception offThread=null;
            var thread=new Thread(() =>
            {
                try {owned.Render(true,ordinary);}
                catch(Exception error) {offThread=error;}
            });
            thread.Start();
            thread.Join();
            check(offThread is InvalidOperationException && offThread.Message.Contains("owning thread") &&
                calls==0 && clears==0,"different thread cannot enter the capture");

            callback=() =>
            {
                Refuse("non-reentrant",() => owned.Render(true,ordinary));
                check(!owned.Render(false,ordinary),"ordinary routing remains inert inside a private callback");
                GL.sRGBWrite=false;
                GL.invertCulling=true;
            };
            check(owned.Render(true,ordinary) && calls==1 && clears==1,"exactly one guarded draw and clear complete");
            StateRestored();
            int colored=0;
            for (int pixel=0;pixel<16*12;pixel++)
                if (privatePixels[pixel*4+2]==255 && privatePixels[pixel*4+3]==255) colored++;
            check(colored==24 && privatePixels[0]==0 && privatePixels[3]==0,
                "synthetic private image contains only the authored opaque blue patch");

            callback=() =>
            {
                RenderTexture.active=foreign;
                GL.sRGBWrite=true;
                GL.invertCulling=false;
                throw new InvalidOperationException("controlled draw exception");
            };
            Refuse("controlled draw exception",() => owned.Render(true,ordinary));
            StateRestored();
            callback=() => RenderTexture.active=foreign;
            Refuse("Discard the sample",() => owned.Render(true,ordinary));
            StateRestored();

            GL.ClearAction=(depth,color,value) => {throw new InvalidOperationException("controlled clear exception");};
            Refuse("controlled clear exception",() => owned.Render(true,ordinary));
            StateRestored();
            check(calls==3 && clears==3,"failed clear never runs the host routine");
            GL.ClearAction=clearPrivate;
            callback=null;
            check(owned.Render(true,ordinary) && calls==4,"a later valid private capture succeeds");
            StateRestored();
        }
        finally
        {
            RenderTexture.active=previous;
            Camera.current=current;
            GL.sRGBWrite=srgb;
            GL.invertCulling=invert;
            GL.ClearAction=clear;
        }
        if (evidence==null) return;
        if (Directory.Exists(evidence) || File.Exists(evidence))
            throw new InvalidOperationException("Use a fresh cooperative IMGUI evidence directory.");
        Directory.CreateDirectory(evidence);
        File.WriteAllBytes(Path.Combine(evidence,"ordinary-before.rgba"),ordinaryBaseline);
        File.WriteAllBytes(Path.Combine(evidence,"private.rgba"),privatePixels);
        File.WriteAllBytes(Path.Combine(evidence,"ordinary-after.rgba"),ordinaryPixels);
        File.WriteAllText(Path.Combine(evidence,"trace.txt"),
            "managed-stand-in\nordinary-pass-excluded\ndraw-fault-restored\ncontext-change-refused\nclear-fault-restored\nvalid-private-capture\n");
    }
}
