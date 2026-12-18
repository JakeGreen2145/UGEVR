using System;
using System.Text.Json;
using Ugevr;

// Consume one JSON record per pose. Only inputs cross this boundary. Python
// compares the results with the original engine readbacks independently.
static class TrackingReplay
{
    static object Encode(RigidPose pose)
    {
        var p = pose.Position;
        var q = pose.Rotation;
        return new { position = new[] {p.X,p.Y,p.Z}, rotation = new[] {q.X,q.Y,q.Z,q.W} };
    }

    internal static void Run()
    {
        while (Console.ReadLine() is string line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            var p = row.GetProperty("basePosition");
            var q = row.GetProperty("baseRotation");
            var anchor = new RigidPose(new Position(p[0].GetDouble(),p[1].GetDouble(),p[2].GetDouble()),
                new Orientation(q[0].GetDouble(),q[1].GetDouble(),q[2].GetDouble(),q[3].GetDouble()));
            var head = TrackingMath.FromOpenVr(row.GetProperty("transform").Deserialize<double[]>());
            var origin = new TrackingOrigin { Offset = CameraOffset.Parse(row.GetProperty("offset").GetString()) };
            origin.Recenter("true",TrackingMath.FromOpenVr(row.GetProperty("reset").Deserialize<double[]>()));
            var eyes = new object[2];
            for (int i=0; i<2; ++i)
            {
                var eye = TrackingMath.FromOpenVr(row.GetProperty("eyeToHead")[i].Deserialize<double[]>());
                eyes[i] = Encode(TrackingMath.ComposeEye(anchor,head,eye,origin,
                    row.GetProperty("unitsPerMeter").GetDouble(),row.GetProperty("retainGameTilt").GetBoolean()));
            }
            Console.WriteLine(JsonSerializer.Serialize(new { head=Encode(head), eyes }));
        }
    }
}
