using System;
using System.Globalization;

namespace Ugevr
{
    // Integer millimeters keep the protocol identical across Unity Mono and .NET.
    public sealed class CameraOffset
    {
        public const string SlotsKey = "UGEVR_CAMERA_PRESETS";
        public const string EnvironmentKey = "UGEVR_CAMERA_OFFSET";
        public static readonly CameraOffset Default = new CameraOffset("0", 0, 0, 0);
        public readonly string Slot;
        public readonly int X, Y, Z;

        CameraOffset(string slot, int x, int y, int z)
        {
            Slot = slot; X = x; Y = y; Z = z;
        }

        public string Millimeters
        {
            get { return String.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", X, Y, Z); }
        }
        public override string ToString() { return Slot + ":" + Millimeters; }

        public static CameraOffset[] ReadSlots(string snapshot)
        {
            string[] parts = snapshot.Split('|');
            if (parts.Length != 3) throw new FormatException("Expected three saved camera presets.");
            return new[] { Default, Parse("1:" + parts[0]), Parse("2:" + parts[1]), Parse("3:" + parts[2]) };
        }

        public CameraOffset Adjust(int dx, int dy)
        {
            long x=(long)X+dx, y=(long)Y+dy;
            if (Math.Abs(x)>10000 || Math.Abs(y)>10000) return this;
            return new CameraOffset("custom",(int)x,(int)y,Z);
        }

        public static string ValidateSlot(string slot)
        {
            if (slot != "0" && slot != "1" && slot != "2" && slot != "3")
                throw new FormatException("Camera preset must be 0 (original) or 1, 2, 3.");
            return slot;
        }

        static int Component(string value)
        {
            int n;
            if (!Int32.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)
                || n < -10000 || n > 10000)
                throw new FormatException("Camera components must be whole millimeters from -10000 to 10000.");
            return n;
        }

        public static CameraOffset Parse(string value)
        {
            string[] pair = value.Split(':');
            if (pair.Length != 2) throw new FormatException("Expected camera slot and offset.");
            string slot = pair[0];
            if (slot != "custom") ValidateSlot(slot);
            string[] xyz = pair[1].Split(',');
            if (xyz.Length != 3) throw new FormatException("Expected camera offset X,Y,Z in millimeters.");
            var offset = new CameraOffset(slot, Component(xyz[0]), Component(xyz[1]), Component(xyz[2]));
            if (slot == "0" && (offset.X != 0 || offset.Y != 0 || offset.Z != 0))
                throw new FormatException("Original viewpoint must have zero offset.");
            return offset;
        }
    }
}
