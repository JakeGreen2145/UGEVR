using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

// Offline pixel model. There is no injector switch for this experiment.
static class BinocularGridChecks
{
    const int Width = 64, Height = 48;
    readonly record struct Window(Matrix4x4 Lens, int W, int H, int X, int Y);

    static Window Plan(Matrix4x4 lens, bool symmetric = false)
    {
        if (!symmetric) return new(lens,Width,Height,0,0);
        // The managed matrix stand-in shares backing storage on assignment.
        var centered = new Matrix4x4();
        for (int r=0; r<4; r++)
            for (int c=0; c<4; c++) centered[r,c] = lens[r,c];
        // Enlarge only the short side on each axis at unchanged pixel pitch.
        (int size, int origin) Center(int axis, int extent)
        {
            double shift = lens[axis,2]*extent;
            if (!double.IsFinite(shift) || Math.Abs(shift) >= extent ||
                Math.Abs(shift-Math.Round(shift)) > .00001)
                throw new ArgumentException("Fixture requires a whole-pixel crop and an interior optical axis");
            int extra = (int)Math.Round(shift);
            int size = extent+Math.Abs(extra);
            centered[axis,axis] *= (float)extent/size;
            centered[axis,2] = 0;
            return (size,Math.Max(0,extra));
        }
        var x = Center(0,Width);
        var y = Center(1,Height);
        return new(centered,x.size,y.size,x.origin,y.origin);
    }

    // Model a full-screen effect that reconstructs rays using only the
    // diagonal of the lens. Each 32 mm square on the plane has a unique ID.
    static (int u,int v)[,] Draw(Window window, double eyeX, bool centeredOnly)
    {
        var source = new (int,int)[window.W,window.H];
        int Cell(int pixel, int extent, int axis, double origin)
        {
            double ndc = (2*pixel+1.0)/extent-1;
            double ray = (ndc+(centeredOnly ? 0 : window.Lens[axis,2]))/window.Lens[axis,axis];
            return (int)Math.Floor((origin+1.024*ray)/.032);
        }
        for (int y=0; y<window.H; y++)
            for (int x=0; x<window.W; x++)
                source[x,y] = (Cell(x,window.W,0,eyeX),Cell(y,window.H,1,0));
        var output = new (int,int)[Width,Height];
        for (int y=0; y<Height; y++)
            for (int x=0; x<Width; x++)
                output[x,y] = source[x+window.X,y+window.Y];
        return output;
    }

    public static void Run(Action<bool,string> check)
    {
        var grids = new (int u,int v)[2][,];
        for (int i=0; i<2; i++)
        {
            bool left = i == 0;
            var pose = new HmdMatrix34_t { m0=1,m5=1,m10=1,m3=left ? -.032f : .032f };
            var eye = left ? new StereoOptics.Eye(-1.25f,.75f,-.625f,.875f,pose)
                           : new StereoOptics.Eye(-.75f,1.25f,-.875f,.625f,pose);
            var lens = EyeCameraProjection.Projection(eye,.25f,64);
            var original = Plan(lens);
            var crop = Plan(lens,true);
            check(original.W == Width && original.H == Height && original.X == 0 && original.Y == 0 &&
                  lens[0,2] == (left ? -.25f : .25f) && Math.Abs(lens[1,2]-(left ? 1f : -1f)/6) < 1e-6,
                  "The default asymmetric lens survives opt-in planning");
            check(crop.W == 80 && crop.H == 56 && crop.X == (left ? 0 : 16) &&
                  crop.Y == (left ? 8 : 0) && crop.Lens[0,2] == 0 && crop.Lens[1,2] == 0 &&
                  crop.Lens[2,2] == lens[2,2] && crop.Lens[2,3] == lens[2,3],
                  "Center both axes without changing the depth mapping");
            double eyeX = eye.EyeToHead.Position.X;
            var baseline = Draw(original,eyeX,false);
            var broken = Draw(original,eyeX,true);
            var restored = grids[i] = Draw(crop,eyeX,true);
            var displaced = Draw(crop with { X = left ? 1 : 15 },eyeX,true);
            int errors=0, brokenEdges=0, displacedEdges=0;
            for (int y=0; y<Height; y++)
            for (int x=0; x<Width; x++)
            {
                // Fixed bottom-left cell IDs include one cell of eye
                // translation. No projection or window data enters the oracle.
                var target = (x-(left ? 41 : 23),y-(left ? 20 : 28));
                if (baseline[x,y] != target || restored[x,y] != target) errors++;
                if (x!=0 && x!=Width-1 && y!=0 && y!=Height-1) continue;
                if (broken[x,y] != target) brokenEdges++;
                if (displaced[x,y] != target) displacedEdges++;
            }
            check(errors==0 && brokenEdges==220 && displacedEdges==220,
                  $"Eye {i} grid errors {errors}, wrong edges uncorrected {brokenEdges}, shifted {displacedEdges}");
        }
        int aligned=0;
        for (int y=0; y<40; y++)
            for (int x=0; x<46; x++)
                if (grids[0][x+18,y] == grids[1][x,y+8]) aligned++;
        check(aligned==1840,"Both cropped eyes identify every shared world cell");
        var fractional = Matrix4x4.Frustum(-1,1,-1,1,.25f,64);
        fractional[0,2] = .01f;
        bool refused = false;
        try { Plan(fractional,true); } catch (ArgumentException) { refused=true; }
        check(refused,"Never silently round a fractional crop");
        Console.WriteLine($"Symmetric grid: 220 boundary pixels per eye, {aligned} shared cells aligned");
    }
}
