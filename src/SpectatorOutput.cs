using System;
using UnityEngine;

namespace Ugevr
{
    public enum SpectatorEye { Off, Left, Right }
    public enum SpectatorSource { Unspecified, Upright, UpsideDown }
    public enum SpectatorStatus
    {
        Disabled, InvalidSettings, StalePair, IncompletePair, DesktopUnavailable, BlitIssued, Failed
    }

    public struct SpectatorResult
    {
        public SpectatorStatus Status;
        public Exception Failure;
        public Exception TargetRestoreFailure;
        public Exception ColorRestoreFailure;
    }

    // One instance per injector lifetime. Only the Unity end-of-frame owner may call this.
    public sealed class SpectatorOutput
    {
        ulong generation, lastFrame;

        public SpectatorResult Present(ulong activeGeneration, ulong pairGeneration, ulong frame,
            RenderTexture left, RenderTexture right, SpectatorEye eye, SpectatorSource orientation)
        {
            if (activeGeneration > generation)
            {
                generation = activeGeneration;
                lastFrame = 0;
            }
            // Borrowed targets can be overwritten, even while output is disabled.
            bool fresh = generation != 0 && activeGeneration == generation &&
                pairGeneration == generation && frame > lastFrame;
            if (fresh) lastFrame = frame;
            if (eye == SpectatorEye.Off)
                return new SpectatorResult { Status = SpectatorStatus.Disabled };
            if ((eye != SpectatorEye.Left && eye != SpectatorEye.Right) ||
                (orientation != SpectatorSource.Upright && orientation != SpectatorSource.UpsideDown))
                return new SpectatorResult { Status = SpectatorStatus.InvalidSettings };
            if (!fresh)
                return new SpectatorResult { Status = SpectatorStatus.StalePair };

            var result = new SpectatorResult();
            try
            {
                if (!left || !right || left == right || !left.IsCreated() || !right.IsCreated())
                    return new SpectatorResult { Status = SpectatorStatus.IncompletePair };
                int width = left.width, height = left.height;
                if (width <= 0 || height <= 0 || right.width != width || right.height != height)
                    return new SpectatorResult { Status = SpectatorStatus.IncompletePair };

                // Unity can redirect a null blit destination to the main camera's target.
                Camera main = Camera.main;
                int desktopWidth = Screen.width, desktopHeight = Screen.height;
                if ((main && main.targetTexture) || desktopWidth <= 0 || desktopHeight <= 0)
                    return new SpectatorResult { Status = SpectatorStatus.DesktopUnavailable };

                double ratio = (double)desktopWidth * height / ((double)desktopHeight * width);
                float x = (float)Math.Min(1, ratio);
                float y = (float)Math.Min(1, 1 / ratio);
                if (orientation == SpectatorSource.UpsideDown) y = -y;
                var scale = new Vector2(x, y);
                var offset = new Vector2((1 - x) / 2, (1 - y) / 2);
                RenderTexture source = eye == SpectatorEye.Left ? left : right;
                RenderTexture previous = RenderTexture.active;
                bool previousWrite = GL.sRGBWrite;
                try
                {
                    GL.sRGBWrite = source.sRGB;
                    Graphics.Blit(source, null, scale, offset);
                    result.Status = SpectatorStatus.BlitIssued;
                }
                finally
                {
                    try { RenderTexture.active = previous; }
                    catch (Exception error) { result.TargetRestoreFailure = error; }
                    try { GL.sRGBWrite = previousWrite; }
                    catch (Exception error) { result.ColorRestoreFailure = error; }
                }
            }
            catch (Exception error)
            {
                result.Status = SpectatorStatus.Failed;
                result.Failure = error;
            }
            return result;
        }
    }
}
