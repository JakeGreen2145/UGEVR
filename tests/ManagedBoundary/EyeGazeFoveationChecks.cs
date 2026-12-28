using System;
using System.Runtime.InteropServices;
using Ugevr;

static class EyeGazeFoveationChecks
{
    const long Time = 100000000;
    static readonly EyeFrustum Symmetric = new EyeFrustum(-1, 1, -1, 1, 1, 2);
    static OpenXrGazeSample Ray(float x, float y = 0)
    {
        return new OpenXrGazeSample {
            X = x, Y = y, Z = -1, Valid = 1, SampleTime = Time - 5000000,
            Generation = 1, Number = 2, DisplayTime = Time
        };
    }

    static void Update(ref EyeGazeFoveation eye, OpenXrGazeSample sample, bool enabled = true)
    {
        eye.Update(enabled, sample, 1, 2, Time, Symmetric, Orientation.Identity);
    }

    static bool Near(float a, float b) { return Math.Abs(a - b) < 0.00001f; }

    internal static void Run(Action<bool, string> check)
    {
        check(Marshal.SizeOf<OpenXrGazeSample>() == 48 &&
            Marshal.OffsetOf<OpenXrGazeSample>("Valid").ToInt32() == 44, "Blittable gaze ABI");
        var left = new EyeGazeFoveation();
        var right = new EyeGazeFoveation();
        var ray = Ray(0.25f, 0.5f);
        left.Update(true, ray, 1, 2, Time, new EyeFrustum(-3, 1, -1, 3, 2, 20), Orientation.Identity);
        right.Update(true, ray, 1, 2, Time, new EyeFrustum(-1, 3, -1, 3, 2, 20), Orientation.Identity);
        check(left.X == 0.875f && right.X == 0.375f && left.Y == 0.5f && right.Y == 0.5f,
            "Asymmetric eye frusta at non-unit near distance");
        float u, v;
        check(EyeGazeFoveation.Project(Ray(1), Symmetric, Orientation.Yaw(Math.PI / 4), out u, out v) &&
            Near(u, 0.5f), "Undo eye cant");
        Update(ref left, Ray(3, 4));
        check(left.X == 1 && left.Y == 0, "Top-right D3D UV clamp");
        Update(ref left, Ray(0));
        Update(ref left, Ray(0.002f));
        check(left.X == 0.5f, "Micro-jitter stays in deadband");
        Update(ref left, Ray(0.1f));
        check(left.X > 0.5f && left.X < 0.55f, "EMA smooths small motion");
        Update(ref left, Ray(-0.8f));
        check(Near(left.X, 0.1f), "Saccade reaches its target immediately");
        for (int i = 0; i < 9; ++i)
        {
            var invalid = Ray(0.8f);
            Update(ref left, invalid);
            switch (i)
            {
                case 0: invalid.Valid = 0; break;
                case 1: invalid.SampleTime = Time - 50000001; break;
                case 2: invalid.SampleTime = Time + 1; break;
                case 3: invalid.Number++; break;
                case 4: invalid.Generation++; break;
                case 5: invalid.DisplayTime++; break;
                case 6: invalid.X = float.NaN; break;
                case 7: invalid.Z = 1; break;
            }
            Update(ref left, invalid, i != 8);
            check(!left.Tracking && left.X > 0.5f && left.X < 0.9f, "Smooth fallback on tracking loss");
            for (int frame = 0; frame < 16; ++frame) Update(ref left, invalid, i != 8);
            check(left.X == 0.5f && left.Y == 0.5f, "FFR settles exactly at texture midpoint");
        }
        check(FoveatedRenderingConfig.Threshold(float.NaN) == 0.005f &&
            FoveatedRenderingConfig.Threshold(0) == 0, "Dirty threshold default and override");
        var fake = new D3D11NvapiVrsChecks.Fake();
        using (var host = D3D11NvapiVrsRuntimeHost.TryStart(FoveatedRenderingPreset.Balanced, true, null, fake))
        {
            var packet = new D3D11VrsEye { Width = 1024, Height = 1024 };
            var d12 = new D3D12VrsPrepareEyeInput();
            int ticket;
            host.SetEyeCenters(left, right, 0.02f);
            check(host.QueueEye(new IntPtr(1), ref packet, out ticket) && fake.Input.Version == 2 &&
                fake.Input.GazeValid == 0 && fake.Input.X == 0.5f, "Left FFR packet");
            packet.Eye = 1;
            check(host.TryApplyTier(SrpFoveationTier.Subtle, 0, 0) &&
                host.QueueEye(IntPtr.Zero, ref packet, out ticket) && fake.Input.GazeValid == 1 &&
                fake.Input.X == right.X && fake.Input.Z == 0.02f && fake.Input.Preset == 1,
                "Policy tier transition preserves right gaze and threshold");
            var policy = SrpVrsFoveationPolicyBridge.CreateForSink(new SrpVrsPolicyBridgeConfig(true), host);
            check(policy.ReadDiagnostics().EyeTrackingActive, "Tracking remains visible to the adaptive policy");
            right.Apply(ref d12, 0.02f);
            check(d12.AbiVersion == 2 && d12.GazeValid == 1 && d12.GazeOriX == right.X &&
                d12.GazeOriY == right.Y && d12.GazeOriZ == 0.02f, "D3D12 normalized center packet");
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; ++i)
            {
                Update(ref left, ray, (i & 1) == 0);
                Update(ref right, ray);
                right.Apply(ref d12, 0.02f);
                host.SetEyeCenters(left, right, 0.02f);
                if (!host.QueueEye(IntPtr.Zero, ref packet, out ticket)) throw new Exception();
            }
            check(GC.GetAllocatedBytesForCurrentThread() == before, "Zero allocation projection, filtering and queue");
            fake.Legacy = true;
            check(host.QueueEye(IntPtr.Zero, ref packet, out ticket) && fake.Input.Version == 1 &&
                fake.Input.GazeValid == 0 && !host.EyeTrackingActive, "Legacy NVAPI DLL keeps fixed shading");
        }
        Console.WriteLine("OpenXR gaze projection, smoothing, fallback and VRS passed (0 B per 10,000 stereo updates)");
    }
}
