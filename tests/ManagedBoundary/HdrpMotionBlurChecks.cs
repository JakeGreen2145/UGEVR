using System;
using Ugevr;
using UnityEngine;

static class HdrpMotionBlurChecks
{
    enum Flag { MotionBlur = 17, Other = 3 }
    struct Settings
    {
        public bool Blur, Other;
        public bool IsEnabled(Flag flag) => flag == Flag.MotionBlur ? Blur : Other;
        public void SetEnabled(Flag flag, bool value)
        {
            if (flag == Flag.MotionBlur) Blur = value;
            else Other = value;
        }
    }

    struct Bits
    {
        uint value;
        public bool this[uint index]
        {
            get => (value & (1u << (int)index)) != 0;
            set
            {
                uint bit = 1u << (int)index;
                this.value = value ? this.value | bit : this.value & ~bit;
            }
        }
    }
    struct Mask { public Bits mask; }
    sealed class Data
    {
        public bool customRenderingSettings;
        public Mask renderingPathCustomFrameSettingsOverrideMask;
        Settings m_RenderingPathCustomFrameSettings = new Settings { Blur = true };
        public bool Blur => m_RenderingPathCustomFrameSettings.Blur;
        public bool Other => m_RenderingPathCustomFrameSettings.Other;
        public ref Bits Mask => ref renderingPathCustomFrameSettingsOverrideMask.mask;
        public void Edit() { Mask[3] = true; m_RenderingPathCustomFrameSettings.Other = true; }
    }

    public static void Run(Action<bool, string> check)
    {
        var a = new Camera();
        var b = new Camera();
        var first = new Data();
        var second = new Data { customRenderingSettings = true };
        first.Mask[3] = true;
        var guard = new SrpHdrpFrameSettingsScanner.MotionBlurOverride(typeof(Data), c => c == a ? first : second);
        check(guard.Select(a) && first.customRenderingSettings && !first.Blur && first.Mask[17] && !first.Mask[3],
            "Inherited HDRP settings override blur only without activating dormant options");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i) guard.Select(a);
        check(GC.GetAllocatedBytesForCurrentThread() == before, "Repeated stereo camera selection does not allocate");
        check(guard.Select(b) && first.Blur && !first.customRenderingSettings && first.Mask[3] && !first.Mask[17],
            "Changing cameras restores the original HDRP inheritance and mask");
        second.Edit();
        guard.Release();
        guard.Release();
        check(second.customRenderingSettings && second.Blur && second.Other && !second.Mask[17] && second.Mask[3],
            "Releasing twice preserves unrelated edits made during stereo rendering");
        second.Mask[17] = true;
        guard.Select(b);
        guard.Select(null);
        check(second.Mask[17] && second.Blur, "Camera loss restores a pre-existing motion blur override");
        check(!new SrpHdrpFrameSettingsScanner.MotionBlurOverride(typeof(object)).Select(a),
            "An unsupported camera layout does not modify game settings");
    }
}
