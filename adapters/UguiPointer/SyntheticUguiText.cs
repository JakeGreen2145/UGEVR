using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ugevr
{
    // The host reserves committed text for this field. Do not activate the
    // InputField or use the EventSystem's selected object as a text target.
    public sealed class SyntheticUguiText : IDisposable
    {
        readonly EventSystem system;
        readonly Canvas canvas;
        readonly Camera camera;
        readonly InputField field;
        readonly bool orderedInput;
        long lastSequence;
        object owner;
        bool armed, dispatching, disposed;

        public SyntheticUguiText(EventSystem system, Canvas canvas, InputField field) :
            this(system, canvas, field, false) {}

        public SyntheticUguiText(EventSystem system, Canvas canvas, InputField field, bool orderedInput)
        {
            if (!system || !canvas || !field) throw new ArgumentNullException();
            this.system = system;
            this.canvas = canvas;
            this.field = field;
            this.orderedInput = orderedInput;
            camera = canvas.worldCamera;
            if (!Supported()) throw new ArgumentException("Expected an owned single-line plain-text uGUI field.");
        }

        bool Supported()
        {
            return system && system.isActiveAndEnabled && EventSystem.current == system &&
                canvas && canvas.isActiveAndEnabled && canvas.isRootCanvas &&
                canvas.renderMode == RenderMode.ScreenSpaceCamera && camera && camera.isActiveAndEnabled &&
                canvas.worldCamera == camera && camera.targetTexture == null && camera.targetDisplay == 0 &&
                field && field.isActiveAndEnabled && field.IsInteractable() && !field.readOnly &&
                field.GetComponentInParent<Canvas>() == canvas &&
                field.contentType == InputField.ContentType.Standard && field.inputType == InputField.InputType.Standard &&
                field.lineType == InputField.LineType.SingleLine &&
                field.characterValidation == InputField.CharacterValidation.None && field.onValidateInput == null;
        }

        bool Available()
        {
            return Supported() && system.isFocused && !system.currentSelectedGameObject && !field.isFocused;
        }

        static bool PlainText(string value)
        {
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029') return false;
                if (!char.IsSurrogate(c)) continue;
                if (!char.IsHighSurrogate(c) || i + 1 >= value.Length || !char.IsLowSurrogate(value[++i])) return false;
            }
            return true;
        }

        // A neutral sample (no text or backspace) grants one edit. A changed
        // owner consumes its boundary sample; commit requires a fresh neutral.
        public void Sample(InputField selected, object captureOwner, bool tracked, bool focused, string text, bool backspace)
        {
            if (AcceptSample(null)) Consume(selected, captureOwner, tracked, focused, text, backspace);
        }

        /// <summary>Observe positive, consecutive sequence numbers for the lifetime of the reserved text feed.</summary>
        public void SampleOrdered(long sequence, InputField selected, object captureOwner, bool tracked,
                                  bool focused, string text, bool backspace)
        {
            if (AcceptSample(sequence)) Consume(selected, captureOwner, tracked, focused, text, backspace);
        }

        /// <summary>Replace committed text only if the host's expected value still matches. Empty text clears the field.</summary>
        public void SampleReplacement(InputField selected, object captureOwner, bool tracked, bool focused,
                                      string expected, string replacement, long? sequence = null)
        {
            if (!AcceptSample(sequence) || !ObserveContext(selected, captureOwner, tracked, focused) || !armed) return;
            armed = false;
            var current = field.text;
            if (!string.Equals(current, expected, StringComparison.Ordinal) || replacement == null ||
                !PlainText(current) || !PlainText(replacement) ||
                (field.characterLimit > 0 && replacement.Length > field.characterLimit) ||
                string.Equals(current, replacement, StringComparison.Ordinal)) return;
            Apply(replacement);
        }

        bool AcceptSample(long? sequence)
        {
            if (disposed) throw new ObjectDisposedException("SyntheticUguiText");
            if (dispatching) throw new InvalidOperationException("Recursive text sample.");
            if (!orderedInput) return !sequence.HasValue;
            if (!sequence.HasValue || sequence.Value <= lastSequence) return false;
            if (sequence.Value - lastSequence > 1) armed = false;
            lastSequence = sequence.Value;
            return true;
        }

        bool ObserveContext(InputField selected, object captureOwner, bool tracked, bool focused)
        {
            if (!tracked || !focused || selected != field || captureOwner == null || !Available() ||
                (owner != null && !ReferenceEquals(captureOwner, owner)))
            {
                Cancel();
                return false;
            }
            owner = captureOwner;
            return true;
        }

        void Consume(InputField selected, object captureOwner, bool tracked, bool focused, string text, bool backspace)
        {
            if (!ObserveContext(selected, captureOwner, tracked, focused)) return;
            bool hasText = !string.IsNullOrEmpty(text);
            if (!hasText && !backspace) { armed = true; return; }
            if (!armed) return;
            armed = false;
            if (hasText && (backspace || !PlainText(text))) return;

            var current = field.text;
            if (!PlainText(current) || (backspace && current.Length == 0)) return;
            int limit = field.characterLimit;
            if (limit > 0 && current.Length > limit) return;
            string replacement;
            if (backspace)
                replacement = current.Substring(0, current.Length - (char.IsLowSurrogate(current[current.Length - 1]) ? 2 : 1));
            else
            {
                if (limit > 0 && text.Length > limit - current.Length) return;
                replacement = current + text;
            }
            Apply(replacement);
        }

        void Apply(string replacement)
        {
            dispatching = true;
            try { field.text = replacement; }
            finally
            {
                dispatching = false;
                if (!Available()) Cancel();
            }
        }

        public void Cancel() { armed = false; owner = null; }
        public void Dispose() { disposed = true; Cancel(); }
    }
}
