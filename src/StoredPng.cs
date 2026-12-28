using System;
using System.IO;
using System.Text;

namespace Ugevr
{
    // PNG RGB8, filter 0. One stored DEFLATE block per scanline, one continuous
    // zlib stream. Unity RGB24 starts at the bottom, like the native WIC input.
    internal static class StoredPng
    {
        static readonly uint[] Table = CrcTable();
        static uint[] CrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; ++i)
            {
                uint n = i;
                for (int bit = 0; bit < 8; ++bit) n = (n >> 1) ^ ((n & 1) == 0 ? 0 : 0xedb88320u);
                table[i] = n;
            }
            return table;
        }

        static void BigEndian(byte[] target, int index, uint value)
        {
            for (int shift = 24; shift >= 0; shift -= 8) target[index++] = (byte)(value >> shift);
        }

        static void Chunk(Stream output, byte[] type, byte[] bytes, int length)
        {
            var word = new byte[4];
            BigEndian(word, 0, (uint)length);
            output.Write(word, 0, 4);
            output.Write(type, 0, 4);
            output.Write(bytes, 0, length);
            uint crc = 0xffffffff;
            foreach (byte b in type) crc = (crc >> 8) ^ Table[(crc ^ b) & 255];
            for (int i = 0; i < length; i++) crc = (crc >> 8) ^ Table[(crc ^ bytes[i]) & 255];
            BigEndian(word, 0, ~crc);
            output.Write(word, 0, 4);
        }

        internal static void Write(string path, EyeSnapshot image)
        {
            int length = image.Width * 3 + 1;
            if (length > 65535) throw new ArgumentOutOfRangeException("image");
            using (var output = File.Create(path))
            {
                output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                var header = new byte[13];
                BigEndian(header, 0, (uint)image.Width);
                BigEndian(header, 4, (uint)image.Height);
                header[8] = 8;
                header[9] = 2;
                Chunk(output, Encoding.ASCII.GetBytes("IHDR"), header, header.Length);
                var idat = Encoding.ASCII.GetBytes("IDAT");
                Chunk(output, idat, new byte[] { 0x78, 1 }, 2);
                byte[] row = new byte[length + 5];
                row[1] = (byte)length;
                row[2] = (byte)(length >> 8);
                row[3] = (byte)~row[1];
                row[4] = (byte)~row[2];
                uint a = 1, b = 0;
                for (int y = image.Height - 1; y >= 0; --y)
                {
                    row[0] = (byte)(y == 0 ? 1 : 0);
                    Buffer.BlockCopy(image.Pixels, y * (length - 1), row, 6, length - 1);
                    for (int i = 5; i < row.Length; ++i)
                    {
                        a = (a + row[i]) % 65521;
                        b = (b + a) % 65521;
                    }
                    Chunk(output, idat, row, row.Length);
                }
                BigEndian(row, 0, (b << 16) | a);
                Chunk(output, idat, row, 4);
                Chunk(output, Encoding.ASCII.GetBytes("IEND"), row, 0);
            }
        }
    }
}
