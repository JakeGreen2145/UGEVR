using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    public sealed partial class SrpHdrpFrameSettingsScanner
    {
        // A borrowed camera alternates between eye poses and the desktop. HDRP
        // interprets the jumps as motion even when the menu is stationary. The
        // override must span the desktop draw, beyond the lifetime of an eye.
        internal sealed class MotionBlurOverride
        {
            readonly SrpHdrpFrameSettingsScanner scanner;
            readonly FieldInfo mask, bits;
            readonly PropertyInfo bit;
            readonly object[] index;
            readonly Action<object, bool> setCustom;
            object owned, originalMask, appliedMask;
            bool originalCustom, originalBlur, originalBit;

            internal MotionBlurOverride(Type dataType, Func<Camera, object> lookup = null)
            {
                scanner = new SrpHdrpFrameSettingsScanner(dataType, lookup);
                if (scanner.motionBlur == null) return;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                mask = dataType.GetField("renderingPathCustomFrameSettingsOverrideMask", flags);
                if (mask == null || mask.IsInitOnly || !mask.FieldType.IsValueType) return;
                bits = mask.FieldType.GetField("mask", flags);
                if (bits == null || bits.IsInitOnly || !bits.FieldType.IsValueType) return;
                bit = bits.FieldType.GetProperty("Item", flags, null, typeof(bool), new[] { typeof(uint) }, null);
                if (bit == null || !bit.CanRead || !bit.CanWrite) return;
                if (!SrpReflection.BindBoolMember(dataType, "customRenderingSettings", out _, out setCustom, compiledOnly: true)) return;
                index = new object[] { (uint)scanner.motionBlur.Index };
            }

            internal static MotionBlurOverride CreateForUnity() =>
                new MotionBlurOverride(Type.GetType(HdrpCameraDataTypeName, false));

            // Reflection and boxed mask copies are confined to camera transitions.
            internal bool Select(Camera camera)
            {
                if (index == null) return false;
                var data = camera ? scanner.cache.Get(camera) : null;
                if (ReferenceEquals(owned, data)) return data != null;
                Release();
                if (data == null) return false;

                originalCustom = scanner.getCustomRenderingSettings(data);
                originalBlur = scanner.motionBlur.GetEnabled(data);
                originalMask = mask.GetValue(data);
                originalBit = ReadBit(originalMask);
                // A disabled custom profile may contain unrelated dormant overrides.
                // Activate only the blur bit until the camera is returned.
                appliedMask = originalCustom ? mask.GetValue(data) : Activator.CreateInstance(mask.FieldType);
                WriteBit(appliedMask, true);
                owned = data;
                try
                {
                    scanner.motionBlur.SetEnabled(data, false);
                    mask.SetValue(data, appliedMask);
                    if (!originalCustom) setCustom(data, true);
                    return true;
                }
                catch { Release(); throw; }
            }

            bool ReadBit(object value) => (bool)bit.GetValue(bits.GetValue(value), index);

            void WriteBit(object value, bool enabled)
            {
                var array = bits.GetValue(value);
                bit.SetValue(array, enabled, index);
                bits.SetValue(value, array);
            }

            internal void Release()
            {
                var data = owned;
                owned = null;
                if (SrpGuardBindings.IsNullOrDestroyed(data)) return;
                var current = mask.GetValue(data);
                if (current.Equals(appliedMask))
                {
                    if (!originalCustom) setCustom(data, false);
                    mask.SetValue(data, originalMask);
                }
                else if (ReadBit(current) && !originalBit)
                {
                    // The game edited the profile while borrowed. Preserve its changes.
                    WriteBit(current, false);
                    mask.SetValue(data, current);
                }
                if (originalBlur && !scanner.motionBlur.GetEnabled(data))
                    scanner.motionBlur.SetEnabled(data, true);
                originalMask = appliedMask = null;
            }
        }
    }
}
