using System;
using UnityEngine;

namespace Ugevr
{
    // Preserve Unity's basis (including the camera-space Z flip). Recompute
    // only the translation, rounding once after the double-precision dot product.
    internal sealed class EyeView : IDisposable
    {
        readonly Camera camera;
        readonly Matrix4x4[] observed = new Matrix4x4[2];
        readonly int[] reads = new int[2];
        internal int Eye = -1;

        readonly Camera slice;
        readonly Matrix4x4[] sliceBefore, sliceViews, sliceProjections;
        readonly int[] sliceReads;
        internal int SliceEye = -1;

        readonly bool builtIn;
        readonly Camera.CameraCallback observeCallback;
        internal EyeView(Camera camera, Camera slice = null, bool builtIn = true)
        {
            this.camera = camera;
            this.slice = slice;
            if (slice != null)
            {
                sliceBefore = new Matrix4x4[2];
                sliceViews = new Matrix4x4[2];
                sliceProjections = new Matrix4x4[2];
                sliceReads = new int[2];
            }
            this.builtIn=builtIn;
            if(builtIn)
            {
                observeCallback = Observe;
                Camera.onPreRender += observeCallback;
            }
        }

        internal void Observe(Camera rendering)
        {
            if (SliceEye >= 0 && rendering == slice && slice != null)
            {
                sliceViews[SliceEye] = rendering.worldToCameraMatrix;
                sliceProjections[SliceEye] = rendering.projectionMatrix;
                ++sliceReads[SliceEye];
            }
            if (rendering == camera) RecordEye(rendering);
        }

        internal void RecordEye(Camera rendering)
        {
            if (Eye < 0) return;
            observed[Eye] = rendering.worldToCameraMatrix;
            ++reads[Eye];
        }

        public void Dispose() { if(builtIn) Camera.onPreRender -= observeCallback; }

        internal string Json()
        {
            var json = ",\"eyeViewReads\":[" + reads[0] + "," + reads[1] + "],\"eyeViews\":[" +
                CameraDiagnostics.Matrix(observed[0]) + "," + CameraDiagnostics.Matrix(observed[1]) + "]";
            if (slice == null) return json;
            return json + ",\"sliceViewReads\":[" + sliceReads[0] + "," + sliceReads[1] +
                "],\"sliceBefore\":[" + CameraDiagnostics.Matrix(sliceBefore[0]) + "," +
                CameraDiagnostics.Matrix(sliceBefore[1]) + "],\"sliceViews\":[" +
                CameraDiagnostics.Matrix(sliceViews[0]) + "," + CameraDiagnostics.Matrix(sliceViews[1]) +
                "],\"sliceProjections\":[" + CameraDiagnostics.Matrix(sliceProjections[0]) + "," +
                CameraDiagnostics.Matrix(sliceProjections[1]) + "]";
        }

        internal void RecordSliceBefore(int index)
        {
            sliceBefore[index] = slice.worldToCameraMatrix;
        }

        static double Residual(Matrix4x4 view, int row, Position p)
        {
            return view[row,0]*p.X + view[row,1]*p.Y + view[row,2]*p.Z + view[row,3];
        }

        // Work around the measured center so the float basis error is applied
        // only to a sub-millimeter residual, never the full world translation.
        internal static Position Center(Matrix4x4 view, Position measured, double units)
        {
            if (!(units > 0) || double.IsInfinity(units) || view[3,0] != 0 ||
                view[3,1] != 0 || view[3,2] != 0 || view[3,3] != 1) return measured;
            for (int i = 0; i < 3; ++i)
                for (int j = i; j < 3; ++j)
                {
                    double dot = 0;
                    for (int k = 0; k < 3; ++k) dot += (double)view[i,k] * view[j,k];
                    if (!(Math.Abs(dot - (i == j ? 1 : 0)) < 1e-5)) return measured;
                }
            double x = Residual(view,0,measured), y = Residual(view,1,measured), z = Residual(view,2,measured);
            if (!(x*x+y*y+z*z <= .002 * units * .002 * units)) return measured;
            var center = measured - new Position(
                view[0,0]*x + view[1,0]*y + view[2,0]*z,
                view[0,1]*x + view[1,1]*y + view[2,1]*z,
                view[0,2]*x + view[1,2]*y + view[2,2]*z);
            x = Residual(view,0,center);
            y = Residual(view,1,center);
            z = Residual(view,2,center);
            return x*x+y*y+z*z <= 1e-14 * units * units ? center : measured;
        }

        internal static void Refine(Camera camera, Position target, double units)
        {
            var view = camera.worldToCameraMatrix;
            double before = 0, after = 0;
            for (int row = 0; row < 3; ++row)
            {
                double t = -(view[row,0] * target.X + view[row,1] * target.Y + view[row,2] * target.Z);
                double error = view[row,3] - t;
                before += error * error;
                view[row,3] = (float)t;
                error = view[row,3] - t;
                after += error * error;
            }
            if (after < before && before <= .002 * units * .002 * units)
                camera.worldToCameraMatrix = view;
        }
    }
}
