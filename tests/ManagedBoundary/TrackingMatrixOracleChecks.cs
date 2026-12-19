using System;
using Ugevr;

// Independent homogeneous-matrix oracle. Expected values never use the domain
// quaternion conversion, multiplication, rotation or ComposeEye implementation.
static class TrackingMatrixOracleChecks
{
    static double[,] Identity()
    {var m=new double[4,4];for(int i=0;i<4;++i)m[i,i]=1;return m;}
    static double[,] Product(double[,] a,double[,] b)
    {var m=new double[4,4];for(int i=0;i<4;++i)for(int j=0;j<4;++j)for(int k=0;k<4;++k)m[i,j]+=a[i,k]*b[k,j];return m;}
    static double[,] Rotation(int axis,double degrees)
    {
        var m=Identity();double a=degrees*Math.PI/180,c=Math.Cos(a),s=Math.Sin(a);
        int x=(axis+1)%3,y=(axis+2)%3;m[x,x]=m[y,y]=c;m[x,y]=-s;m[y,x]=s;return m;
    }
    static double[,] Pose(double x,double y,double z,double pitch,double yaw,double roll)
    {var m=Product(Rotation(1,yaw),Product(Rotation(0,pitch),Rotation(2,roll)));m[0,3]=x;m[1,3]=y;m[2,3]=z;return m;}
    static double[,] Basis(double[,] raw)
    {var s=Identity();s[2,2]=-1;return Product(s,Product(raw,s));}
    static double[] Raw(double[,] m)
    {var values=new double[12];for(int i=0;i<3;++i)for(int j=0;j<4;++j)values[i*4+j]=m[i,j];return values;}
    static void CheckPose(Action<bool,string> check, RigidPose actual, double[,] expected, string label)
    {
        string mismatch = null;
        void Compare(double value, int row, int column)
        {
            var target = expected[row, column];
            if (!double.IsFinite(value) || !double.IsFinite(target) || Math.Abs(value - target) >= 1e-9)
                mismatch ??= $"{label} [{row},{column}] expected {target:R}, got {value:R}";
        }

        // The translation is column 3. Rotating each basis vector yields columns 0..2.
        for (int column = 0; column < 4; column++)
        {
            var basis = new Position(column == 0 ? 1 : 0, column == 1 ? 1 : 0, column == 2 ? 1 : 0);
            var vector = column == 3 ? actual.Position : actual.Rotation.Rotate(basis);
            Compare(vector.X, 0, column);
            Compare(vector.Y, 1, column);
            Compare(vector.Z, 2, column);
        }
        check(mismatch == null, mismatch ?? label);
    }
    static void RecenterTrajectory(Action<bool,string> check)
    {
        var origin = new TrackingOrigin();
        const double scale = 1.75;
        // Physical points and expected calibration are in the standing frame.
        // The seated reference is at (1.25, 1.20, -.50), facing +X. It is an
        // input convention here, not a request to switch OpenVR tracking space.
        var seatedFromStanding = Product(Rotation(1, -90), Pose(-1.25, -1.20, .50, 0, 0, 0));
        RigidPose Input(double[,] m) => TrackingMath.FromOpenVr(Raw(Basis(m)));

        void Sample(int tick, bool seated, string operation,
                    (double x, double y, double z, double yaw) head,
                    (double x, double y, double z, double yaw) calibrated)
        {
            string label = $"tick {tick} {(seated ? "seated" : "standing")} {operation ?? "move"}";
            double[,] reference = seated ? seatedFromStanding : Identity();
            var physical = Pose(head.x, head.y, head.z, 12, head.yaw, -7);
            var measured = Input(Product(reference, physical));
            if (operation != null) origin.Recenter(operation, measured);

            // The table names the last accepted components explicitly, without
            // simulating the recenter rules or reading them back as expectations.
            var basis = Pose(calibrated.x, calibrated.y, calibrated.z, 0, calibrated.yaw, 0);
            check(origin.Initialized, label + " initialized");
            CheckPose(check, new RigidPose(origin.Center, origin.Yaw),
                      Product(reference, basis), label + " center and heading");
            CheckPose(check, new RigidPose(default, origin.Horizon), Identity(), label + " level");

            // Invert the expected standing calibration directly. Neither the
            // seat offset nor its quarter-turn belongs in the world result.
            var relative = Product(Rotation(1, -calibrated.yaw),
                Pose(head.x - calibrated.x, head.y - calibrated.y, head.z - calibrated.z,
                     12, head.yaw, -7));
            var game = Pose(8 + .13*tick, 2 - .01*tick, -3 + .07*tick, -4, 5*tick, 3);
            foreach (int side in new[] { -1, 1 })
            {
                var eye = Pose(.032*side, .003, .012, 0, 6*side, 0);
                var local = Product(relative, eye);
                for (int axis = 0; axis < 3; ++axis) local[axis, 3] *= scale;
                var actual = TrackingMath.ComposeEye(Input(game), measured, Input(eye), origin, scale, true);
                CheckPose(check, actual, Product(game, local), label + " eye " + side);
            }
        }

        // Both sides of each reference change sample the same instant. Explicit
        // full recenter in each basis must leave the same pitched, rolled eyes.
        var start = (1.30, 1.68, -.40, 20d);
        Sample(0, false, "true", start, start);
        Sample(1, false, null, (1.38, 1.62, -.32, 32), start);
        Sample(2, false, "position", (1.42, 1.55, -.25, 43), (1.42, 1.55, -.25, 20));
        Sample(3, false, "height", (1.45, 1.23, -.20, 61), (1.42, 1.23, -.25, 20));
        Sample(4, false, "yaw", (1.40, 1.21, -.28, 75), (1.42, 1.23, -.25, 75));
        var sit = (1.37, 1.19, -.36, 83d);
        Sample(5, false, "true", sit, sit);
        Sample(5, true, "true", sit, sit);
        Sample(6, true, null, (1.32, 1.25, -.42, 95), sit);
        Sample(7, true, "height", (1.28, 1.29, -.45, 103), (1.37, 1.29, -.36, 83));
        Sample(8, true, "yaw", (1.23, 1.34, -.51, 116), (1.37, 1.29, -.36, 116));
        Sample(9, true, "position", (1.19, 1.52, -.57, 124), (1.19, 1.52, -.57, 116));
        var stand = (1.15, 1.71, -.62, 135d);
        Sample(10, true, "true", stand, stand);
        Sample(10, false, "true", stand, stand);
        Sample(11, false, null, (1.11, 1.73, -.66, 142), stand);
    }

    public static void Run(Action<bool,string> check)
    {
        RecenterTrajectory(check);
        // All quaternion extraction branches, noncommuting rotations and both
        // canted eyes are covered by raw right-handed OpenVR matrices.
        foreach(var angles in new[]{new[]{17d,31d,-23d},new[]{170d,12d,8d},new[]{4d,174d,11d},new[]{9d,15d,178d}})
        {
            var raw=Pose(1.2,-.7,3.1,angles[0],angles[1],angles[2]);
            CheckPose(check,TrackingMath.FromOpenVr(Raw(raw)),Basis(raw),$"OpenVR full matrix basis ({angles[0]}, {angles[1]}, {angles[2]})");
        }
        double[,] anchor=Basis(Pose(10,3,-7,34,53,-29)),head=Basis(Pose(.8,1.7,-.4,-21,37,16));
        var anchorPose=TrackingMath.FromOpenVr(Raw(Pose(10,3,-7,34,53,-29)));
        var headPose=TrackingMath.FromOpenVr(Raw(Pose(.8,1.7,-.4,-21,37,16)));
        var origin=new TrackingOrigin();origin.RecenterPosition(new Position(.3,1.1,.2));origin.RecenterYaw(Orientation.Yaw(.27));
        foreach(double scale in new[]{.125,1d,100d})foreach(bool tilt in new[]{false,true})foreach(int eye in new[]{-1,1})
        {
            var rawEye=Pose(eye*.032,.003,-.009,eye*3.5,eye*11.0,-eye*2.0);var eyePose=TrackingMath.FromOpenVr(Raw(rawEye));
            double[,] game=anchor;
            if(!tilt)
            {
                double yaw=Math.Atan2(anchor[0,2],anchor[2,2])*180/Math.PI;game=Rotation(1,yaw);
                for(int i=0;i<3;++i)game[i,3]=anchor[i,3];
            }
            var offset=Identity();offset[0,3]=-.3;offset[1,3]=-1.1;offset[2,3]=-.2;
            var metric=Product(offset,Product(head,Basis(rawEye)));
            for(int i=0;i<3;++i)metric[i,3]*=scale;
            var expected=Product(game,Product(Rotation(1,-.27*180/Math.PI),metric));
            var actual=TrackingMath.ComposeEye(anchorPose,headPose,eyePose,origin,scale,tilt);
            CheckPose(check,actual,expected,"Full HMD/cant/anchor scale "+scale+" tilt "+tilt+" eye "+eye);
        }
        foreach(double scale in new[]{0d,-1d,Double.NaN,Double.PositiveInfinity,Double.NegativeInfinity})
        {
            bool rejected=false;try{TrackingMath.ComposeEye(anchorPose,headPose,headPose,origin,scale,false);}catch(ArgumentOutOfRangeException){rejected=true;}
            check(rejected,"Every nonpositive/nonfinite tracking scale is rejected");
        }
    }
}
