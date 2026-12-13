using System.Buffers.Binary;
using System.Text;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

/// <summary>RGBA8 image (top mip only).</summary>
public sealed class Image
{
    public int W, H;
    public byte[] Px = []; // RGBA
    public Image(int w, int h) { W = w; H = h; Px = new byte[w * h * 4]; }
}

/// <summary>Minimal DDS decoder: BC1..BC5, BC7, uncompressed 32-bit. Top mip only.</summary>
public static class Dds
{
    public static Image Decode(byte[] d)
    {
        if (Encoding.ASCII.GetString(d, 0, 4) != "DDS ") throw new InvalidDataException("not DDS");
        int h = I32(d, 12), w = I32(d, 16);
        if (w is <= 0 or > 8192 || h is <= 0 or > 8192 || (long)w * h > 2L * d.Length) throw new InvalidDataException("invalid texture size");
        int pfFlags = I32(d, 80);
        string fourcc = Encoding.ASCII.GetString(d, 84, 4);
        int off = 128;
        string fmt;
        if ((pfFlags & 4) != 0)
        {
            if (fourcc == "DX10")
            {
                int dxgi = I32(d, 128); off = 148;
                fmt = dxgi switch
                {
                    70 or 71 or 72 => "BC1", 73 or 74 or 75 => "BC2", 76 or 77 or 78 => "BC3",
                    79 or 80 or 81 => "BC4", 82 or 83 or 84 => "BC5", 97 or 98 or 99 => "BC7",
                    27 or 28 or 29 => "RGBA", 87 or 91 or 90 => "BGRA", 88 or 93 or 92 => "BGRX",
                    _ => throw new NotSupportedException($"DXGI format {dxgi}")
                };
            }
            else fmt = fourcc switch
            {
                "DXT1" => "BC1", "DXT2" or "DXT3" => "BC2", "DXT4" or "DXT5" => "BC3",
                "ATI1" or "BC4U" => "BC4", "ATI2" or "BC5U" => "BC5",
                _ => throw new NotSupportedException($"fourcc {fourcc}")
            };
        }
        else
        {
            int bits = I32(d, 88); uint rmask = (uint)I32(d, 92);
            if (bits != 32) throw new NotSupportedException($"uncompressed {bits}bpp");
            fmt = rmask == 0xFF ? "RGBA" : "BGRA";
        }
        var img = new Image(w, h);
        if (fmt is "RGBA" or "BGRA" or "BGRX")
        {
            for (int i = 0; i < w * h; i++)
            {
                int s = off + i * 4, t = i * 4;
                if (fmt == "RGBA") { img.Px[t] = d[s]; img.Px[t + 1] = d[s + 1]; img.Px[t + 2] = d[s + 2]; img.Px[t + 3] = d[s + 3]; }
                else { img.Px[t] = d[s + 2]; img.Px[t + 1] = d[s + 1]; img.Px[t + 2] = d[s]; img.Px[t + 3] = fmt == "BGRX" ? (byte)255 : d[s + 3]; }
            }
            return img;
        }
        int bsize = fmt is "BC1" or "BC4" ? 8 : 16;
        int bw = (w + 3) / 4, bh = (h + 3) / 4;
        Span<byte> blk = stackalloc byte[64];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                int s = off + (by * bw + bx) * bsize;
                var src = d.AsSpan(s, bsize);
                switch (fmt)
                {
                    case "BC1": Bc1(src, blk, true); break;
                    case "BC2": Bc1(src[8..], blk, false); for (int i = 0; i < 16; i++) { int a = (src[i / 2] >> (4 * (i & 1))) & 15; blk[i * 4 + 3] = (byte)(a * 17); } break;
                    case "BC3": Bc1(src[8..], blk, false); Bc4(src, blk, 3); break;
                    case "BC4": Bc4(src, blk, 0); for (int i = 0; i < 16; i++) { blk[i * 4 + 1] = blk[i * 4 + 2] = blk[i * 4]; blk[i * 4 + 3] = 255; } break;
                    case "BC5":
                        Bc4(src, blk, 0); Bc4(src[8..], blk, 1);
                        for (int i = 0; i < 16; i++) { blk[i * 4 + 2] = 255; blk[i * 4 + 3] = 255; }
                        break;
                    case "BC7": Bc7.DecodeBlock(src, blk); break;
                }
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x, py = by * 4 + y;
                        if (px >= w || py >= h) continue;
                        blk.Slice((y * 4 + x) * 4, 4).CopyTo(img.Px.AsSpan((py * w + px) * 4));
                    }
            }
        return img;
    }

    static void Bc1(ReadOnlySpan<byte> s, Span<byte> o, bool allowAlpha)
    {
        ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian(s), c1 = BinaryPrimitives.ReadUInt16LittleEndian(s[2..]);
        Span<int> pal = stackalloc int[16];
        Unpack565(c0, pal[0..]); Unpack565(c1, pal[4..]);
        pal[3] = pal[7] = 255;
        if (c0 > c1 || !allowAlpha)
        {
            for (int k = 0; k < 3; k++) { pal[8 + k] = (2 * pal[k] + pal[4 + k]) / 3; pal[12 + k] = (pal[k] + 2 * pal[4 + k]) / 3; }
            pal[11] = pal[15] = 255;
        }
        else
        {
            for (int k = 0; k < 3; k++) { pal[8 + k] = (pal[k] + pal[4 + k]) / 2; pal[12 + k] = 0; }
            pal[11] = 255; pal[15] = 0;
        }
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]);
        for (int i = 0; i < 16; i++)
        {
            int idx = (int)((bits >> (2 * i)) & 3);
            for (int k = 0; k < 4; k++) o[i * 4 + k] = (byte)pal[idx * 4 + k];
        }
    }

    static void Unpack565(ushort c, Span<int> o)
    {
        int r = (c >> 11) & 31, g = (c >> 5) & 63, b = c & 31;
        o[0] = (r << 3) | (r >> 2); o[1] = (g << 2) | (g >> 4); o[2] = (b << 3) | (b >> 2);
    }

    static void Bc4(ReadOnlySpan<byte> s, Span<byte> o, int ch)
    {
        int a0 = s[0], a1 = s[1];
        Span<int> pal = stackalloc int[8];
        pal[0] = a0; pal[1] = a1;
        if (a0 > a1) for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * a0 + i * a1) / 7;
        else { for (int i = 1; i < 5; i++) pal[i + 1] = ((5 - i) * a0 + i * a1) / 5; pal[6] = 0; pal[7] = 255; }
        ulong bits = 0;
        for (int i = 0; i < 6; i++) bits |= (ulong)s[2 + i] << (8 * i);
        for (int i = 0; i < 16; i++) o[i * 4 + ch] = (byte)pal[(int)((bits >> (3 * i)) & 7)];
    }

    static int I32(byte[] d, int p) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p));
}
