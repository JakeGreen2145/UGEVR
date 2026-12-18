using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

// Compiled into the HDRP probe only. Inspect the actual texture identities
// independently of the injector's reflection-based RTHandle checks.
public sealed partial class StackProbe
{
    readonly RenderTexture[] lastWrite=new RenderTexture[2];
    readonly RenderTexture[] lastRead=new RenderTexture[2];
    readonly int[] temporalCameraIds=new int[2];
    readonly object[] oldHistory=new object[2];

    partial void EnableTemporal()
    {
        var data=scene.GetComponent<HDAdditionalCameraData>();
        data.customRenderingSettings=true;
        foreach(var flag in new[]{ FrameSettingsField.Postprocess, FrameSettingsField.Antialiasing,
                                   FrameSettingsField.MotionVectors, FrameSettingsField.ObjectMotionVectors,
                                   FrameSettingsField.Bloom, FrameSettingsField.Tonemapping })
        {
            data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)flag]=true;
            data.renderingPathCustomFrameSettings.SetEnabled(flag,
                flag!=FrameSettingsField.Bloom && flag!=FrameSettingsField.Tonemapping);
        }
        data.antialiasing=HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
        data.taaSharpenStrength=.25f;
        for(int eye=0;eye<2;eye++)
        {
            oldHistory[eye]=histories[eye];
            histories[eye]=null;
        }
    }

    static float Halton(int n,int radix)
    {
        float result=0, factor=1;
        for(;n>0;n/=radix)
        {
            factor/=radix;
            result+=factor*(n%radix);
        }
        return result-.5f;
    }

    partial void VerifyTemporal()
    {
        if(injected && temporalCameraIds[0]!=hdEyes[0].GetInstanceID())
        {
            Require(temporalCameraIds[1]!=hdEyes[1].GetInstanceID(),"Only one history camera changed");
            for(int eye=0;eye<2;eye++) temporalCameraIds[eye]=hdEyes[eye].GetInstanceID();
            temporalPairs=0;
        }
        int sample=(temporalPairs+1)%8+1;
        for(int eye=0;eye<2;eye++)
        {
            var hd=(HDCamera)histories[eye];
            Require(!ReferenceEquals(hd,oldHistory[eye]),"Retained history across TAA mode switch");
            Require(Mathf.Abs(hd.taaJitter.x-Halton(sample,2))<1e-5f &&
                    Mathf.Abs(hd.taaJitter.y-Halton(sample,3))<1e-5f,
                    "Unexpected jitter on temporal pair "+temporalPairs+" eye "+eye+" "+hd.taaJitter);
            const int slot=(int)HDCameraFrameHistoryType.TemporalAntialiasing;
            var read=hd.GetPreviousFrameRT(slot).rt;
            var write=hd.GetCurrentFrameRT(slot).rt;
            Require(read && write && read!=write && read.IsCreated() && write.IsCreated() &&
                    (temporalPairs==0 || (lastWrite[eye]==read && lastRead[eye]==write)),
                    "TAA textures did not alternate");
            lastWrite[eye]=write;
            lastRead[eye]=read;
            if(!injected) CheckTemporalPixels(eye,ReadEye(eye));
        }
        Require(lastWrite[0]!=lastWrite[1] && lastRead[0]!=lastRead[1] &&
                lastWrite[0]!=lastRead[1] && lastRead[0]!=lastWrite[1],"TAA textures crossed eyes");
        ++temporalPairs;
        if(injected)
            Debug.Log("STACK_TAA "+gameFrame+" "+temporalPairs+" "+
                      lastRead[0].GetInstanceID()+" "+lastWrite[0].GetInstanceID()+" "+
                      lastRead[1].GetInstanceID()+" "+lastWrite[1].GetInstanceID());
    }

    void CheckTemporalPixels(int eye,Color32[] colors)
    {
        // Both markers project to 16x16. Allow a two-pixel border for the
        // reconstruction filter, while requiring the core and clear exterior.
        float center=eye==0?136:124;
        float eyeX=eye==0?-.032f:.032f;
        for(int channel=0;channel<2;channel++)
        {
            float expected=center+(channel==0?64*(-.625f+temporalPairs/32f-eyeX):256*(.125f-eyeX));
            int count=0,missing=0,leaks=0;
            float sum=0;
            for(int i=0;i<colors.Length;i++)
            {
                float x=i%Size+.5f,y=i/Size+.5f;
                float distance=Mathf.Max(Mathf.Abs(x-expected),Mathf.Abs(y-128));
                bool lit=(channel==0?colors[i].r:colors[i].g)>128;
                if(lit) { count++; sum+=x; }
                if(!lit && distance<6) missing++;
                if((lit && distance>10) || colors[i].b>128) leaks++;
            }
            float error=count==0?Size:Mathf.Abs(sum/count-expected);
            maxTemporalError=Mathf.Max(maxTemporalError,error);
            Require(missing==0 && leaks==0 && error<=1.5f,
                "TAA pair "+temporalPairs+" eye "+eye+" channel "+channel+
                " missing "+missing+" leaked "+leaks+" count "+count+" error "+error);
        }
    }
}
