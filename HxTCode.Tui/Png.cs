using System.Buffers.Binary;
using System.IO.Compression;

namespace HxTCode;

// The clipboard's pictures come as DIBs (a bitmap header and its pixels); models want PNG.
public static class Png
{
    public static byte[] FromDib(byte[] dib) => TryFromDib(dib) ?? throw new InvalidDataException("Not a bitmap this can read.");

    // The PNG for a 24 or 32-bit uncompressed DIB (or bitfields in the usual BGRA order); null for any other.
    public static byte[]? TryFromDib(byte[] dib)
    {
        if (dib.Length < 40)
            return null;
        var span = dib.AsSpan();
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(span);
        int width = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(span[8..]);
        int bits = BinaryPrimitives.ReadInt16LittleEndian(span[14..]);
        int compression = BinaryPrimitives.ReadInt32LittleEndian(span[16..]);
        // BI_RGB, or BI_BITFIELDS (whose 3 masks follow a plain 40-byte header).
        if (headerSize < 40 || width <= 0 || height == 0 || bits is not (24 or 32) || compression is not (0 or 3))
            return null;
        int pixels = headerSize + (compression == 3 && headerSize == 40 ? 12 : 0);
        bool bottomUp = height > 0;
        height = Math.Abs(height);
        int stride = (width * bits / 8 + 3) & ~3;
        if ((long)pixels + (long)stride * height > dib.Length)
            return null;

        // 32-bit pictures often leave the alpha byte at 0: then they're opaque.
        bool alpha = false;
        if (bits == 32)
            for (int y = 0; y < height && !alpha; ++y)
                for (int x = 0; x < width && !alpha; ++x)
                    alpha = dib[pixels + y * stride + x * 4 + 3] != 0;

        var raw = new byte[height * (width * 4 + 1)];
        for (int y = 0; y < height; ++y) {
            int from = pixels + (bottomUp ? height - 1 - y : y) * stride;
            int to = y * (width * 4 + 1) + 1;
            for (int x = 0; x < width; ++x) {
                int p = from + x * bits / 8;
                raw[to + x * 4] = dib[p + 2];
                raw[to + x * 4 + 1] = dib[p + 1];
                raw[to + x * 4 + 2] = dib[p];
                raw[to + x * 4 + 3] = bits == 32 && alpha ? dib[p + 3] : (byte)255;
            }
        }

        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        // 8 bits, RGBA, the usual compression, filter and no interlace.
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);
        var data = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(raw);
        Chunk(png, "IDAT", data.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        byte[] typed = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        png.Write(number);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n => {
        uint c = (uint)n;
        for (int k = 0; k < 8; ++k)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] bytes)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in bytes)
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
