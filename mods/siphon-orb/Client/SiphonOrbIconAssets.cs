using System.Buffers.Binary;
using System.IO.Compression;

namespace LocalExile.Mods.SiphonOrb.Client;

/// <summary>
/// Pure-C# Path of Exile 3.29 DX10 RGBA8 <c>.dds</c> + <c>.dds.header</c> builder for the Orb of Siphoning
/// and Charged Orb of Siphoning 78x78 inventory icons. The 78x78 cutout RGBA8 buffers are embedded as
/// Brotli-compressed Base64 constants so no binary <c>.dds</c> assets need to be committed to source control.
/// </summary>
internal static class SiphonOrbIconAssets
{
    public const int IconWidth = 78;
    public const int IconHeight = 78;
    private const int RgbaByteLength = IconWidth * IconHeight * 4;

    private const uint DdsMagic = 0x20534444u;   // "DDS "
    private const uint Dx10FourCc = 0x30315844u; // "DX10"
    private const int LegacyHeaderSize = 128;
    private const int Dx10HeaderSize = 148;
    private const int PoeHeaderPrefixSize = 28;
    private const uint PoeHeaderVersion = 3;
    private const uint DxgiFormatRgba8Unorm = 28u;
    private const uint PoeHeaderFormatRgba8 = 21u;

    public readonly record struct DdsIconPair(byte[] DdsBytes, byte[] HeaderBytes);

    public static DdsIconPair BuildEmptyOrbIcon() =>
        BuildRgba8DdsPair(DecompressRgba78(EmptyOrbBrotliBase64), IconWidth, IconHeight);

    public static DdsIconPair BuildChargedOrbIcon() =>
        BuildRgba8DdsPair(DecompressRgba78(ChargedOrbBrotliBase64), IconWidth, IconHeight);

    private static byte[] DecompressRgba78(string base64)
    {
        byte[] compressed = Convert.FromBase64String(base64);
        using var input = new MemoryStream(compressed, writable: false);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        byte[] rgba = new byte[RgbaByteLength];
        int offset = 0;
        while (offset < rgba.Length)
        {
            int read = brotli.Read(rgba, offset, rgba.Length - offset);
            if (read == 0)
            {
                throw new InvalidDataException($"Unexpected end of Brotli icon stream at {offset}/{rgba.Length} bytes.");
            }

            offset += read;
        }

        return rgba;
    }

    private sealed record MipLevel(int Width, int Height, byte[] Pixels);

    internal static DdsIconPair BuildRgba8DdsPair(byte[] mip0Pixels, int width, int height)
    {
        List<MipLevel> mips = GenerateMipChain(new MipLevel(width, height, mip0Pixels));
        byte[] ddsBytes = BuildDx10Rgba8Dds(mips);
        byte[] headerBytes = BuildPoeDdsHeader(mips, ddsBytes.Length);
        return new DdsIconPair(ddsBytes, headerBytes);
    }

    private static List<MipLevel> GenerateMipChain(MipLevel mip0)
    {
        var mips = new List<MipLevel> { mip0 };
        MipLevel current = mip0;
        while (current.Width > 1 || current.Height > 1)
        {
            current = DownsampleHalf(current);
            mips.Add(current);
        }

        return mips;
    }

    private static MipLevel DownsampleHalf(MipLevel src)
    {
        int nextW = Math.Max(1, src.Width >> 1);
        int nextH = Math.Max(1, src.Height >> 1);
        byte[] dst = new byte[nextW * nextH * 4];
        byte[] pixels = src.Pixels;

        for (int y = 0; y < nextH; y++)
        {
            int sy0 = Math.Min(y * 2, src.Height - 1);
            int sy1 = Math.Min((y * 2) + 1, src.Height - 1);
            for (int x = 0; x < nextW; x++)
            {
                int sx0 = Math.Min(x * 2, src.Width - 1);
                int sx1 = Math.Min((x * 2) + 1, src.Width - 1);

                int p00 = ((sy0 * src.Width) + sx0) * 4;
                int p10 = ((sy0 * src.Width) + sx1) * 4;
                int p01 = ((sy1 * src.Width) + sx0) * 4;
                int p11 = ((sy1 * src.Width) + sx1) * 4;

                int a00 = pixels[p00 + 3];
                int a10 = pixels[p10 + 3];
                int a01 = pixels[p01 + 3];
                int a11 = pixels[p11 + 3];
                int sumA = a00 + a10 + a01 + a11;

                int di = ((y * nextW) + x) * 4;
                if (sumA == 0)
                {
                    dst[di] = 0;
                    dst[di + 1] = 0;
                    dst[di + 2] = 0;
                    dst[di + 3] = 0;
                }
                else if (a00 == 255 && a10 == 255 && a01 == 255 && a11 == 255)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        int sum = pixels[p00 + c] + pixels[p10 + c] + pixels[p01 + c] + pixels[p11 + c];
                        dst[di + c] = (byte)((sum + 2) >> 2);
                    }

                    dst[di + 3] = 255;
                }
                else
                {
                    for (int c = 0; c < 3; c++)
                    {
                        int wSum = (pixels[p00 + c] * a00) + (pixels[p10 + c] * a10) + (pixels[p01 + c] * a01) + (pixels[p11 + c] * a11);
                        dst[di + c] = (byte)Math.Clamp((wSum + (sumA >> 1)) / sumA, 0, 255);
                    }

                    dst[di + 3] = (byte)((sumA + 2) >> 2);
                }
            }
        }

        return new MipLevel(nextW, nextH, dst);
    }

    private static byte[] BuildDx10Rgba8Dds(List<MipLevel> mips)
    {
        MipLevel mip0 = mips[0];
        int totalPayload = 0;
        foreach (MipLevel mip in mips)
        {
            totalPayload += mip.Pixels.Length;
        }

        byte[] output = new byte[Dx10HeaderSize + totalPayload];
        Span<byte> header = output.AsSpan(0, Dx10HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0, 4), DdsMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4, 4), 124u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8, 4), 0x00021007u); // CAPS|HEIGHT|WIDTH|PIXELFORMAT|MIPMAPCOUNT
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), (uint)mip0.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(16, 4), (uint)mip0.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(20, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(24, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(28, 4), (uint)mips.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(76, 4), 32u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(80, 4), 0x4u); // DDPF_FOURCC
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(84, 4), Dx10FourCc);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(108, 4), mips.Count > 1 ? 0x00401008u : 0x00001000u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(128, 4), DxgiFormatRgba8Unorm);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(132, 4), 3u); // D3D10_RESOURCE_DIMENSION_TEXTURE2D
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(136, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(140, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(144, 4), 0u);

        int offset = Dx10HeaderSize;
        foreach (MipLevel mip in mips)
        {
            Buffer.BlockCopy(mip.Pixels, 0, output, offset, mip.Pixels.Length);
            offset += mip.Pixels.Length;
        }

        return output;
    }

    private static byte[] BuildPoeDdsHeader(List<MipLevel> mips, int fullDdsLength)
    {
        int startMip = 0;
        for (int i = 0; i < mips.Count; i++)
        {
            if (Math.Max(mips[i].Width, mips[i].Height) <= 20)
            {
                startMip = i;
                break;
            }

            startMip = i;
        }

        var tailMips = mips.GetRange(startMip, mips.Count - startMip);
        byte[] embeddedDds = BuildLegacyRgba8Dds(tailMips);
        byte[] output = new byte[PoeHeaderPrefixSize + embeddedDds.Length];

        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0, 4), PoeHeaderVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4, 4), (uint)mips[0].Width);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), (uint)mips[0].Height);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), (uint)mips.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16, 4), PoeHeaderFormatRgba8);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20, 4), (uint)embeddedDds.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(24, 4), (uint)fullDdsLength);
        Buffer.BlockCopy(embeddedDds, 0, output, PoeHeaderPrefixSize, embeddedDds.Length);

        return output;
    }

    private static byte[] BuildLegacyRgba8Dds(List<MipLevel> mips)
    {
        MipLevel top = mips[0];
        int totalPayload = 0;
        foreach (MipLevel mip in mips)
        {
            totalPayload += mip.Pixels.Length;
        }

        byte[] output = new byte[LegacyHeaderSize + totalPayload];
        Span<byte> header = output.AsSpan(0, LegacyHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(0, 4), DdsMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4, 4), 124u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8, 4), 0x0002100Fu); // CAPS|HEIGHT|WIDTH|PITCH|PIXELFORMAT|MIPMAPCOUNT
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12, 4), (uint)top.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(16, 4), (uint)top.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(20, 4), (uint)(top.Width * 4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(24, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(28, 4), (uint)mips.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(76, 4), 32u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(80, 4), 0x41u); // DDPF_RGB | DDPF_ALPHAPIXELS
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(88, 4), 32u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(92, 4), 0x000000FFu);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(96, 4), 0x0000FF00u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(100, 4), 0x00FF0000u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(104, 4), 0xFF000000u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(108, 4), mips.Count > 1 ? 0x00401008u : 0x00001000u);

        int offset = LegacyHeaderSize;
        foreach (MipLevel mip in mips)
        {
            Buffer.BlockCopy(mip.Pixels, 0, output, offset, mip.Pixels.Length);
            offset += mip.Pixels.Length;
        }

        return output;
    }

    private const string EmptyOrbBrotliBase64 = """
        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
        /Kg1AID5xzokD7qSfO1KAw==
        """;

    private const string ChargedOrbBrotliBase64 = """
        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
        """;
}
