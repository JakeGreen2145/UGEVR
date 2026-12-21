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
        readonly string millimeters, text;

        CameraOffset(string slot, int x, int y, int z)
        {
            Slot = slot; X = x; Y = y; Z = z;
            millimeters = x.ToString(CultureInfo.InvariantCulture) + "," +
                y.ToString(CultureInfo.InvariantCulture) + "," +
                z.ToString(CultureInfo.InvariantCulture);
            text = slot + ":" + millimeters;
        }

        public string Millimeters { get { return millimeters; } }
        public override string ToString() { return text; }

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
            int colon = value.IndexOf(':');
            if (colon < 0 || value.IndexOf(':', colon + 1) >= 0)
                throw new FormatException("Expected camera slot and offset.");
            string slot = value.Substring(0, colon);
            if (slot != "custom") ValidateSlot(slot);
            int start = colon + 1;
            int c1 = value.IndexOf(',', start);
            int c2 = c1 >= 0 ? value.IndexOf(',', c1 + 1) : -1;
            if (c1 < 0 || c2 < 0 || value.IndexOf(',', c2 + 1) >= 0)
                throw new FormatException("Expected camera offset X,Y,Z in millimeters.");
            int x = Component(value.Substring(start, c1 - start));
            int y = Component(value.Substring(c1 + 1, c2 - c1 - 1));
            int z = Component(value.Substring(c2 + 1));
            var offset = new CameraOffset(slot, x, y, z);
            if (slot == "0" && (offset.X != 0 || offset.Y != 0 || offset.Z != 0))
                throw new FormatException("Original viewpoint must have zero offset.");
            return offset;
        }
    }
}
