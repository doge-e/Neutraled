using System.IO.Compression;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>Minimal PNG writer (RGBA8 / non-interlaced / filter byte 0 on every row) + a pixel canvas that is good enough.
/// No image library is pulled in: IDAT is produced directly as a zlib stream via <see cref="ZLibStream"/>, and the four chunks are written by hand with CRC32.
/// Purpose: --new-chapter generates the room backdrop that ships with a "blank chapter" — so a new chapter shows something even with no art assets at all.</summary>
public static class PngWrite
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = ((c & 1) != 0) ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++) c = CrcTable[(c ^ data[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void BeUInt(byte[] buf, int off, uint v)
    {
        buf[off] = (byte)(v >> 24); buf[off + 1] = (byte)(v >> 16);
        buf[off + 2] = (byte)(v >> 8); buf[off + 3] = (byte)v;
    }

    private static void WriteChunk(Stream s, string type, byte[] payload)
    {
        var len = new byte[4];
        BeUInt(len, 0, (uint)payload.Length);
        s.Write(len, 0, 4);
        var body = new byte[4 + payload.Length];
        for (int i = 0; i < 4; i++) body[i] = (byte)type[i];
        Buffer.BlockCopy(payload, 0, body, 4, payload.Length);
        s.Write(body, 0, body.Length);
        var crc = new byte[4];
        BeUInt(crc, 0, Crc32(body));
        s.Write(crc, 0, 4);
    }

    /// <summary>Write a PNG. The rgba length must be == w*h*4 (row by row, pixel by pixel R,G,B,A). Returns the number of bytes written.</summary>
    public static long Save(string path, int w, int h, byte[] rgba)
    {
        if (w <= 0 || h <= 0) throw new ArgumentException(L("PNG 尺寸必须为正"));
        if (rgba.Length != w * h * 4) throw new ArgumentException(L("RGBA 缓冲区长度与尺寸不符"));
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Raw scanlines: each row is 1 byte of filter type 0 + w*4 bytes
        var raw = new byte[h * (1 + w * 4)];
        for (int y = 0; y < h; y++)
        {
            int o = y * (1 + w * 4);
            raw[o] = 0;
            Buffer.BlockCopy(rgba, y * w * 4, raw, o + 1, w * 4);
        }
        byte[] zlib;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw, 0, raw.Length);
            zlib = ms.ToArray();
        }

        var ihdr = new byte[13];
        BeUInt(ihdr, 0, (uint)w); BeUInt(ihdr, 4, (uint)h);
        ihdr[8] = 8;    // bit depth
        ihdr[9] = 6;    // color type: RGBA
        ihdr[10] = 0;   // compression
        ihdr[11] = 0;   // filter
        ihdr[12] = 0;   // interlace

        using var fs = File.Create(full);
        fs.Write(Signature, 0, Signature.Length);
        WriteChunk(fs, "IHDR", ihdr);
        WriteChunk(fs, "IDAT", zlib);
        WriteChunk(fs, "IEND", Array.Empty<byte>());
        return fs.Length;
    }

    /// <summary>Row-major RGBA canvas (origin at the top-left corner).</summary>
    public sealed class Canvas
    {
        public readonly int W, H;
        public readonly byte[] Px;

        public Canvas(int w, int h) { W = w; H = h; Px = new byte[w * h * 4]; }

        public void Pixel(int x, int y, int r, int g, int b, int a = 255)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int o = (y * W + x) * 4;
            Px[o] = (byte)r; Px[o + 1] = (byte)g; Px[o + 2] = (byte)b; Px[o + 3] = (byte)a;
        }

        public void Fill(int x, int y, int w, int h, int r, int g, int b, int a = 255)
        {
            for (int yy = y; yy < y + h; yy++)
                for (int xx = x; xx < x + w; xx++) Pixel(xx, yy, r, g, b, a);
        }

        /// <summary>Rectangle outline (line width t, drawn inward).</summary>
        public void Frame(int x, int y, int w, int h, int r, int g, int b, int t = 2, int a = 255)
        {
            Fill(x, y, w, t, r, g, b, a);
            Fill(x, y + h - t, w, t, r, g, b, a);
            Fill(x, y, t, h, r, g, b, a);
            Fill(x + w - t, y, t, h, r, g, b, a);
        }
    }
}
