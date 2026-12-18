using System;
using Ugevr;
using UnityEngine;

namespace Ugevr
{
    static class CameraDiagnostics
    {
        public static string Matrix(Matrix4x4 m) { return m[0,3].ToString(System.Globalization.CultureInfo.InvariantCulture); }
    }
}

static class EyePositionChecks
{
    // Quantize local offsets at the float spacing around 256 world units.
    // A different sub-grid phase on each axis models translation cancellation.
    sealed class RoundedEye : Transform
    {
        public int Writes;
        public float Phase;
        public override Vector3 localPosition
        {
            get { return base.localPosition; }
            set { ++Writes; base.localPosition = value; }
        }
        static float Round(float x) { return (float)Math.Round(x * 32768) / 32768; }
        public override Vector3 position
        {
            get { return new Vector3(Round(localPosition.x + Phase), Round(localPosition.y + 12e-6f), 0); }
            set { throw new Exception("Unexpected world write"); }
        }
    }

    // Quarter-turn about z, with local x scaled by two and y by one half.
    sealed class RotatedParent : Transform
    {
        public override Vector3 InverseTransformVector(Vector3 v)
        {
            return new Vector3(.5f * v.y, -2f * v.x, v.z);
        }
    }

    sealed class RotatedEye : Transform
    {
        static float Grid(float value) { return (float)Math.Round(value * 32768) / 32768; }
        public override Vector3 position
        {
            get
            {
                return new Vector3(Grid(-.5f * localPosition.y - 10e-6f),
                                   Grid(2f * localPosition.x + 12e-6f), localPosition.z);
            }
            set { throw new Exception("Unexpected world write"); }
        }
    }

    // Firewatch right eye, fw-oblique71c frame 2247. Isolate the
    // translation tail after the rotated parent has produced its point.
    sealed class FirewatchGrid : Transform
    {
        public override Vector3 position
        {
            get
            {
                Vector3 shift = parent.parent.localPosition;
                return (localPosition - shift) + shift;
            }
            set { throw new Exception("Unexpected world write"); }
        }
    }

    static void Sweep(Action<bool,string> check)
    {
        // Transfer the measured frame 4863 left-eye residual to nearby
        // rounding phases of four recorded hierarchies. These are synthetic
        // targets, not a reconstruction of the missing frame 4863 hierarchy.
        var camp = OuterEyeReplay.Right6332();
        foreach (var eye in new[] {
            new OuterEyeReplay { localPosition = new Vector3(.00700052828f, .8857104f, .09003104f) },
            new OuterEyeReplay(true) { localPosition = new Vector3(.00699086115f, .885760784f, .0900518298f) },
            OuterEyeReplay.Right6279(), camp })
        {
            var origin = eye.localPosition;
            int misses = 0;
            int combined = 0;
            for (int x = -3; x <= 3; ++x)
            for (int y = -3; y <= 3; ++y)
            for (int z = -3; z <= 3; ++z)
            {
                eye.localPosition = origin + new Vector3(x,y,z) * 7e-6f;
                var start = eye.position;
                var goal = new Position(start.x - 1.5644814294835108e-5,
                                        start.y + 4.01419028295269e-8,
                                        start.z + 2.1473722607412427e-5);
                EyePositionRefinement.Apply(eye, goal, .875f, out _, out var axis, out var finish);
                var actual = eye.position;
                if (Math.Abs(actual.x-goal.X) > 2e-5 + 2e-7*Math.Abs(goal.X) ||
                    Math.Abs(actual.y-goal.Y) > 2e-5 + 2e-7*Math.Abs(goal.Y) ||
                    Math.Abs(actual.z-goal.Z) > 2e-5 + 2e-7*Math.Abs(goal.Z))
                    ++misses;
                if (axis.HasValue && finish.HasValue) ++combined;
            }
            check(misses == 0, $"Frame 4863 residual missed {misses} nearby targets");
            if (eye == camp)
                check(combined > 0, "Record both stages when an axis correction leaves a large residual");
        }
    }

    public static void Replay(Action<bool,string> check)
    {
        Sweep(check);
        var outer = new OuterEyeReplay { localPosition = new Vector3(.00700052828f, .8857104f, .09003104f) };
        var recorded = new Vector3(-5.4423065185546875f, -.4944801330566406f, -1.1512069702148438f);
        check(outer.position.Equals(recorded), "Reproduce frame 7078 exactly");
        var goal = new Position(-5.442285080818312, -.49447976229277396, -1.151209733882395);
        // Synthetic starting points that reach the recorded world position
        // after a half step and after three full steps respectively.
        foreach (var start in new[] { new Vector3(.00700704055f, .885703683f, .090031274f),
                                      new Vector3(.00702997018f, .885671258f, .090056643f) })
        {
            outer.localPosition = start;
            EyePositionRefinement.Apply(outer, goal, .875f, out bool unused, out var axis, out var prior);
            check(!axis.HasValue && prior.HasValue && prior.Value.Equals(recorded),
                  "Report the prior pose only for the attempted final correction");
            check(outer.PreviousRead.HasValue && outer.PreviousRead.Value.Equals(recorded),
                  "Reach frame 7078 before the final half step");
            var actual = outer.position;
            check(Math.Abs(actual.x-goal.X) < 2e-5 && Math.Abs(actual.y-goal.Y) < 2e-5 &&
                  Math.Abs(actual.z-goal.Z) < 2e-5, "Resolve residual after a successful bounded search");
        }
        var plateau = new OuterEyeReplay(true) {
            localPosition = new Vector3(.00699086115f, .885760784f, .0900518298f)
        };
        var initial = new Vector3(-4.3486480712890625f, -.4051704406738281f, -.08162689208984375f);
        check(plateau.position.Equals(initial), "Reproduce frame 6391 exactly");
        var expected = new Position(-4.348622208945647, -.4051714044503186, -.08162238143457462);
        EyePositionRefinement.Apply(plateau, expected, .875f, out var limited, out var axisPrior);
        check(!limited && axisPrior.HasValue && axisPrior.Value.Equals(initial), "Reproduce isolated-axis plateau");
        var corrected = plateau.position;
        check(Math.Abs(corrected.x-expected.X) < 2e-5 && Math.Abs(corrected.y-expected.Y) < 2e-5 &&
              Math.Abs(corrected.z-expected.Z) < 2e-5, "Avoid coupled X and Z rounding in frame 6391");
        var right = OuterEyeReplay.Right6279();
        var missed = new Vector3(-4.3696136474609375f, -.5422935485839844f, .0584564208984375f);
        check(right.position.Equals(missed), "Reproduce the right eye of frame 6279 exactly");
        var desiredRight = new Position(-4.369635643982293, -.5422931243374196, .058463966799096434);
        EyePositionRefinement.Apply(right, desiredRight, .875f, out _, out var rightStart);
        var result = right.position;
        double dx = result.x - desiredRight.X, dy = result.y - desiredRight.Y, dz = result.z - desiredRight.Z;
        check(rightStart.HasValue && rightStart.Value.Equals(missed) && dx*dx + dy*dy + dz*dz < 1.44e-10,
              "Correct frame 6279 when every dominant axis step worsens the total error");
        var camp = OuterEyeReplay.Right6332();
        var campRecorded = new Vector3(-4.0142059326171875f, -.5724411010742188f, .2961578369140625f);
        check(camp.position.Equals(campRecorded), "Reproduce the right eye of frame 6332 exactly");
        var campTarget = new Position(-4.014215622552612, -.5724428490970155, .2961792101973921);
        EyePositionRefinement.Apply(camp, campTarget, .875f, out _, out var campStart);
        var correctedCamp = camp.position;
        check(campStart.HasValue && campStart.Value.Equals(campRecorded) &&
              Math.Abs(correctedCamp.x - campTarget.X) < 1e-5 && Math.Abs(correctedCamp.y - campTarget.Y) < 1e-5 &&
              Math.Abs(correctedCamp.z - campTarget.Z) < 1e-5, "Avoid overshooting the residual in frame 6332");
    }

    public static void Run(Action<bool,string> check)
    {
        var view = new Matrix4x4();
        view[0,2] = view[1,1] = view[2,0] = view[3,3] = 1;
        view[0,3] = 5.647583f;
        view[1,3] = -502;
        view[2,3] = -16.398804f;
        var camera = new Camera { worldToCameraMatrix = view };
        using (new CameraState(camera))
        {
            EyeView.Refine(camera, new Position(16.398828, 502, -5.647593), 1.25);
            var adjusted = camera.worldToCameraMatrix;
            check(adjusted[0,3] == 5.647593f && adjusted[2,3] == -16.398828f, "Repair rounded eye translation");
            for (int i = 0; i < 12; ++i) check(adjusted[i] == view[i], "Keep the engine view basis");
            EyeView.Refine(camera, new Position(16.4, 502, -5.66), 1.25);
            check(camera.worldToCameraMatrix[0,3] == adjusted[0,3], "Reject large view corrections");
            EyeView.Refine(camera, new Position(double.NaN, 502, -5.64758), 1);
            check(camera.worldToCameraMatrix[0,3] == adjusted[0,3], "Reject invalid view corrections");
            var measured = new Position(16.398804,502,-5.647583);
            var center = EyeView.Center(adjusted, measured, 1.25);
            check(center.X == -adjusted[2,3] && center.Z == -adjusted[0,3], "Recover reflected view center");
            check(EyeView.Center(adjusted, measured, .001).X == measured.X, "Reject remote center");
            var invalid = adjusted;
            invalid[0,0] = float.NaN;
            check(EyeView.Center(invalid, measured, 1).X == measured.X, "Reject malformed basis");
            var slice = new Camera();
            using (var sample = new EyeView(camera, slice))
            {
                Camera.onPreRender(camera);
                sample.RecordSliceBefore(0);
                sample.SliceEye = 0;
                Camera.onPreRender(slice);
                sample.SliceEye = -1;
                Camera.onPreRender(slice);
                check(sample.Json().Contains("\"sliceViewReads\":[1,0]"), "Isolate UI render callbacks");
                sample.Eye = 0;
                Camera.onPreRender(new Camera());
                Camera.onPreRender(camera);
                sample.Eye = 1;
                Camera.onPreRender(camera);
                check(sample.Json().Contains("[1,1]"), "Observe only the selected game camera");
            }
            check(Camera.onPreRender == null, "Release render callback");
        }
        check(camera.worldToCameraMatrix[0,3] == view[0,3] && !camera.AutomaticView, "Restore custom desktop view");

        // Use the two recorded residual magnitudes, without assuming the original parent matrix.
        foreach (float magnitude in new[] {20.609817f, 21.440194f})
        {
            var eye = new RoundedEye {parent = new Transform(), Phase = -10e-6f};
            var target = new Vector3(magnitude * 1e-6f, 0, 0);
            EyePositionRefinement.Apply(eye, target, .875f);
            check(eye.Writes == 5 && Math.Abs(eye.position.x - target.x) < 11e-6f,
                "Larger step crosses a rounding plateau");
        }
        Replay(check);
        var joint = new RoundedEye {parent = new Transform(), Phase = 8e-6f};
        EyePositionRefinement.Apply(joint, new Vector3(21e-6f, 5e-6f, 0), 1);
        check(joint.Writes == 3 && joint.position.x > 0 && joint.position.y == 0,
            "Half step avoids overshoot on the second axis");
        // A 1.5x step crosses the x grid boundary but also makes y worse.
        // Neither full nor half steps reach x. Only an isolated step improves.
        var coupled = new RoundedEye {parent = new Transform(), Phase = -10e-6f};
        Vector3? beforeAxis;
        bool atLimit;
        EyePositionRefinement.Apply(coupled, new Position(21e-6, 6e-6, 0), 1, out atLimit, out beforeAxis);
        check(!atLimit && beforeAxis.HasValue && beforeAxis.Value.sqrMagnitude == 0,
            "Record the measured pose before an isolated correction");
        check(coupled.position.x > 0 && coupled.position.y == 0 && coupled.Writes == 11,
            "Escape coupled rounding without displacing the second world axis");
        var rotated = new RotatedEye {parent = new RotatedParent()};
        EyePositionRefinement.Apply(rotated, new Position(21e-6, 6e-6, 0), 1, out atLimit, out beforeAxis);
        check(beforeAxis.HasValue && rotated.position.x > 0 && rotated.position.y == 0 &&
              rotated.localPosition.x == 0 && rotated.localPosition.y < 0,
              "Isolate the world axis before applying the inverse rotation and scale");
        var blocked = new RoundedEye {parent = new Transform(), Phase = -10e-6f};
        EyePositionRefinement.Apply(blocked, new Vector3(15e-6f, 6e-6f, 0), 1);
        check(blocked.Writes == 12 && blocked.localPosition.sqrMagnitude == 0,
            "Bound all coupled probes and restore the original pose when none improves");
        var unreachable = new RoundedEye {parent = new Transform()};
        EyePositionRefinement.Apply(unreachable, new Vector3(0, 1e-6f, 23e-6f), 1);
        check(unreachable.Writes == 16 && unreachable.localPosition.sqrMagnitude == 0,
            "A failed secondary correction restores the pose and ends the search");
        var residual = new RoundedEye {parent = new Transform()};
        EyePositionRefinement.Apply(residual, new Vector3(11e-6f, 0, 23e-6f), 1);
        check(residual.Writes == 18 && residual.localPosition.sqrMagnitude == 0,
            "Bound the residual retry and restore the pose when neither scale improves it");
        var root = new Transform {localPosition=new Vector3(0,500,0), localRotation=new Quaternion(0,0,0,1), localScale=new Vector3(1,1,1)};
        var shift = new Transform {parent=root, localPosition=new Vector3(855.4876f,169.0653f,1202.25525f),
            localRotation=root.localRotation, localScale=root.localScale};
        var grid = new RoundedEye {parent=new Transform {parent=shift}};
        grid.localPosition = new Vector3(16.3988037109375f,0,0);
        grid.Writes = 0;
        bool limit;
        var desired = new Vector3(16.398828f,0,0);
        EyePositionRefinement.Apply(grid,desired,1.25f,out limit);
        check(limit && grid.Writes==0,"Avoid writes at nearest cancelling translation");
        root.localPosition = new Vector3(1,500,0);
        EyePositionRefinement.Apply(grid,desired,1.25f,out limit);
        check(!limit && grid.Writes>0,"Later translations on affected axes keep the measured search");
        root.localPosition = new Vector3(0,500,0);
        shift.localRotation = new Quaternion(0,1e-7f,0,1);
        grid.localPosition = new Vector3(16.3988037109375f,0,0);
        EyePositionRefinement.Apply(grid,desired,1.25f,out limit);
        check(!limit,"Even tiny rotations invalidate translation-only bounds");
        shift.localRotation = root.localRotation;
        shift.localScale = new Vector3(1,1,1.001f);
        grid.localPosition = new Vector3(16.3988037109375f,0,0);
        EyePositionRefinement.Apply(grid,desired,1.25f,out limit);
        check(!limit,"Scaled hierarchy keeps measured corrections");
        shift.localScale = root.localScale;
        grid.localPosition = new Vector3(16.3988037109375f,0,0);
        EyePositionRefinement.Apply(grid,new Vector3(16.39887f,0,0),1.25f,out limit);
        check(!limit && grid.position.x>16.39881f,"A closer reachable grid point must not be skipped");
        var replay = new FirewatchGrid {parent=grid.parent,
            localPosition=new Vector3(16.41070556640625f,0,-5.598876953125f)};
        var exact = new Position(16.410736659593347,0,-5.5988448946751);
        check(replay.position.x == 16.41070556640625f, "Reproduce the recorded rounding phase");
        EyePositionRefinement.Apply(replay, exact, 1.25f, out limit);
        check(limit && replay.position.x == 16.4107666015625f && replay.position.z == -5.598876953125f,
            "Select the nearer world point when a float setter would round to the midpoint");
        var stuck = new RoundedEye {parent = new Transform()};
        EyePositionRefinement.Apply(stuck, new Vector3(0, 0, 23e-6f), 1);
        check(stuck.localPosition.sqrMagnitude == 0 && stuck.Writes == 6,
            "Unreachable position restores the original local pose within the retry bound");
        foreach (float x in new[] {0, .003f, float.NaN, float.PositiveInfinity})
        {
            var guarded = new RoundedEye {parent = new Transform()};
            EyePositionRefinement.Apply(guarded, new Vector3(x, 0, 0), 1);
            check(guarded.Writes == 0, "No writes for invalid, excessive or zero residual");
        }
    }
}
