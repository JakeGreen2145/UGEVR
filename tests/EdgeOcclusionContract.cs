using System;
using Sample = EdgeOcclusionOracle.Sample;

static class EdgeOcclusionContract
{
    static byte[] Raster(int rearStart, int frontStart, int frontEnd)
    {
        var row = new byte[256];
        for (int x = rearStart; x < row.Length; ++x) row[x] = 1;
        for (int x = frontStart; x < frontEnd; ++x) row[x] = 2;
        return row;
    }

    static void Reject(int eye, int input, byte[] row)
    {
        try { EdgeOcclusionOracle.CheckRow(eye, input, row); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Incorrect eye raster accepted");
    }

    static void Require(bool passed)
    {
        if (!passed) throw new Exception("Incorrect gameplay verdict");
    }

    static void Main()
    {
        var left = Raster(246, 0, 0);
        var right = Raster(225, 226, 236);
        var moving = Raster(225, 228, 238);
        // The baseline submission marker crosses all three center rows.
        for (int x = 125; x < 151; ++x) left[x] = EdgeOcclusionOracle.Classify(255, 255, 255);
        for (int x = 104; x < 130; ++x) right[x] = EdgeOcclusionOracle.Classify(255, 255, 255);
        for (int input = 0; input < 4; ++input) EdgeOcclusionOracle.CheckRow(0, input, left);
        EdgeOcclusionOracle.CheckRow(1, 0, right);
        EdgeOcclusionOracle.CheckRow(1, 1, moving);
        EdgeOcclusionOracle.CheckRow(1, 2, Raster(225, 229, 239));
        EdgeOcclusionOracle.CheckRow(1, 3, Raster(225, 231, 241));
        Reject(0, 0, right);
        Reject(1, 0, left);
        Reject(0, 0, new byte[256]);         // Desktop-frustum culling
        Reject(1, 0, Raster(225, 0, 0));     // Rear surface overwrites foreground
        Reject(1, 1, right);                 // Stale motion
        var spill = (byte[])left.Clone();
        spill[192] = EdgeOcclusionOracle.Classify(255, 255, 255);
        Reject(0, 0, spill);
        right[219] = 2;
        Reject(1, 0, right);                 // Foreground outside its projected bounds
        Require(EdgeOcclusionOracle.Classify(12, 0, 0) == 1);
        Require(EdgeOcclusionOracle.Classify(0, 12, 0) == 2);
        Require(EdgeOcclusionOracle.Classify(0, 0, 0) == 0);
        Require(EdgeOcclusionOracle.Classify(3, 0, 0) == 3);
        Require(EdgeOcclusionOracle.Classify(12, 12, 0) == 3);

        var first = new Sample(10, 1, 1, 0);
        Require(EdgeOcclusionOracle.SameTick(first, first));
        Require(!EdgeOcclusionOracle.SameTick(first, new Sample(10, 1, 2, 0)));
        Require(!EdgeOcclusionOracle.SameTick(first, new Sample(10, 2, 2, 1)));
        Require(!EdgeOcclusionOracle.SameTick(first, new Sample(11, 1, 1, 0)));
        Require(EdgeOcclusionOracle.Advances(first, new Sample(12, 3, 3, 2)));
        Require(!EdgeOcclusionOracle.Advances(first, new Sample(12, 2, 2, 1)));
        Require(!EdgeOcclusionOracle.Advances(first, new Sample(12, 4, 4, 3)));
        Console.WriteLine("Edge occlusion raster and gameplay controls passed.");
    }
}
