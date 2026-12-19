using System.Buffers.Binary;
using System.IO.Compression;

namespace Roadworks.Export;

/// <summary>Writes a picture. Small enough to own, so no image library comes along (NoorRoads' one has known security holes).</summary>
public static class Png
{
    /// <param name="rgb">Three bytes per pixel, row by row from the top.</param>
    public static byte[] Write(int width, int height, byte[] rgb)
    {
        using var data = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionLevel.Optimal, true))
            for (int y = 0; y < height; y++) { z.WriteByte(0); z.Write(rgb, y * width * 3, width * 3); }
        using var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        head[8] = 8; head[9] = 2;
        Chunk("IHDR", head); Chunk("IDAT", data.ToArray()); Chunk("IEND", []);
        return o.ToArray();

        void Chunk(string name, byte[] body)
        {
            var all = new byte[4 + body.Length];
            for (int i = 0; i < 4; i++) all[i] = (byte)name[i];
            body.CopyTo(all, 4);
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(n, body.Length);
            o.Write(n); o.Write(all);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in all)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(n, ~crc);
            o.Write(n);
        }
    }
}
