using UnityEngine;

// Replay the recorded binary32 parent
// transforms in child-to-root order, omitting identity transforms.
sealed class OuterEyeReplay : Transform
{
    readonly float[][] Chain;
    // ow-matrix123a frame 6279, right eye. The three middle parents
    // are shared with frame 6391.
    sealed class RightBasis : Transform
    {
        public override Vector3 InverseTransformVector(Vector3 v)
        {
            return new Vector3(
                .31660906f*v.x - .70125645f*v.y + .63874867f*v.z,
                .74841689f*v.x - .22904181f*v.y - .62242408f*v.z,
                .58277872f*v.x + .67511528f*v.y + .45231528f*v.z);
        }
    }

    // ow-matrix128d frame 6332. Inverse of the recorded parent linear transform.
    sealed class CampBasis : Transform
    {
        public override Vector3 InverseTransformVector(Vector3 v)
        {
            return new Vector3(
                .35355875f*v.x - .69944264f*v.y + .62110865f*v.z,
                .71248519f*v.x - .22887208f*v.y - .66331099f*v.z,
                .6061024f*v.x + .67705037f*v.y + .4174227f*v.z);
        }
    }

    public static OuterEyeReplay Right6332()
    {
        return new OuterEyeReplay(new CampBasis(), new float[][] {
            new float[] { 1.84657621f, 1.000001f, .7682188f, -.00126157131f, -.83184576f, -.00309226429f, .5549969f, .9999996f, 1.00000024f, .99999994f },
            Coupled[1], Coupled[2], Coupled[3],
            new float[] { -141.4896f, 43.4791031f, 127.976288f, 0f, .894075453f, 0f, .4479164f, 1.00000024f, 1f, 1.00000024f }
        }) { localPosition = new Vector3(.06299488f, .885723054f, .0900272354f) };
    }

    public static OuterEyeReplay Right6279()
    {
        return new OuterEyeReplay(new RightBasis(), new float[][] {
            new float[] { 1.8486203f, 1.000001f, .763287067f, -.00135401532f, -.8311039f, -.003204172f, .556106269f, .999999344f, 1f, .9999998f },
            Coupled[1], Coupled[2], Coupled[3],
            new float[] { -148.794f, 43.5059471f, 119.823257f, 0f, .8811456f, 0f, .4728451f, 1.00000024f, 1f, 1.00000024f }
        }) { localPosition = new Vector3(.0629928f, .8857708f, .09004497f) };
    }

    OuterEyeReplay(Transform basis, float[][] chain)
    {
        parent = basis;
        Chain = chain;
    }
    // ow-shadow83c frame 6391
    static readonly float[][] Coupled = {
        new float[] { 1.84435487f, 1.000001f, 0.773537159f, -0.0015787438f, -0.832644641f, -0.00357211521f, 0.553793848f, 0.9999998f, 1.00000012f, 0.99999994f },
        new float[] { 0.103093982f, -1.82932234f, 11.9366322f, -0.0196010936f, 0.8220436f, 0.0271437112f, -0.5684394f, 1f, 1f, 1f },
        new float[] { 42.5354843f, 8.024124f, -5.80822563f, -0.110731989f, -0.9935187f, 0.01919505f, -0.0170489252f, 1f, 1f, 1f },
        new float[] { 0.8000159f, 0.09999984f, 179.410049f, -0.49999994f, 0.49999994f, 0.50000006f, -0.50000006f, 1f, 1f, 1f },
        new float[] { -150.617325f, 43.6117477f, 117.435463f, 0f, 0.8774146f, 0f, 0.479732841f, 1.00000024f, 1f, 1.00000024f },
    };

    // ow-ui79b frame 7078
    static readonly float[][] Original = {
        new float[] { 1.81402969f, 1.0000006f, 0.8421986f, -0.00126000342f, -0.8428887f, -0.00328006363f, 0.5380765f, 0.9999997f, 0.99999994f, 0.999999762f },
        new float[] { 0.103093982f, -1.82932234f, 11.9366322f, -0.0196010936f, 0.8220436f, 0.0271437112f, -0.5684394f, 1f, 1f, 1f },
        new float[] { 42.5354843f, 8.024124f, -5.80822563f, -0.110731989f, -0.9935187f, 0.01919505f, -0.0170489252f, 1f, 1f, 1f },
        new float[] { 0.8000159f, 0.09999984f, 179.410049f, -0.49999994f, 0.49999994f, 0.50000006f, -0.50000006f, 1f, 1f, 1f },
        new float[] { -170.3271f, 43.57102f, 88.36701f, 0f, 0.8309774f, 0f, 0.5563062f, 1.00000024f, 1f, 1.00000024f },
    };

    sealed class CoupledBasis : Transform
    {
        public override Vector3 InverseTransformVector(Vector3 v)
        {
            return new Vector3(
                .30971790f*v.x - .69748080f*v.y + .64621594f*v.z,
                .75759943f*v.x - .22966076f*v.y - .61098157f*v.z,
                .57455841f*v.x + .67880497f*v.y + .45728097f*v.z);
        }
    }

    sealed class ParentBasis : Transform
    {
        // Inverse linear part of the composed parent transforms.
        public override Vector3 InverseTransformVector(Vector3 v)
        {
            return new Vector3(
                .20730055f*v.x - .67144191f*v.y + .71147160f*v.z,
                .85483949f*v.x - .22930470f*v.y - .46547666f*v.z,
                .47568433f*v.x + .70468778f*v.y + .52643998f*v.z);
        }
    }

    public OuterEyeReplay(bool coupled = false)
    {
        parent = coupled ? (Transform)new CoupledBasis() : new ParentBasis();
        Chain = coupled ? Coupled : Original;
    }
    public Vector3? PreviousRead;
    public Vector3? LastRead;
    public override Vector3 position
    {
        get
        {
            Vector3 v = localPosition;
            foreach (float[] t in Chain)
            {
                float x = t[3], y = t[4], z = t[5], w = t[6];
                v = new Vector3(t[7]*v.x, t[8]*v.y, t[9]*v.z);
                // Group additions explicitly to preserve the engine's rounding.
                var a = new Vector3(-2*(y*y+z*z), 2*(x*y+z*w), 2*(x*z-y*w)) * v.x;
                var b = new Vector3(2*(x*y-z*w), -2*(x*x+z*z), 2*(y*z+x*w)) * v.y;
                var c = new Vector3(2*(x*z+y*w), 2*(y*z-x*w), -2*(x*x+y*y)) * v.z;
                v = new Vector3(t[0], t[1], t[2]) + ((a+v)+(b+c));
            }
            PreviousRead = LastRead;
            LastRead = v;
            return v;
        }
        set { throw new System.Exception("Unexpected world write"); }
    }
}
