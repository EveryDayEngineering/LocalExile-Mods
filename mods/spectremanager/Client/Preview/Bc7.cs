using System.Buffers.Binary;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

/// <summary>BC7 block decoder, ported from bcdec (iOrange, MIT/Unlicense).</summary>
static partial class Bc7
{
    static readonly int[] ColBits = [4, 6, 5, 7, 5, 7, 7, 5];
    static readonly int[] AlphaBits = [0, 0, 0, 0, 6, 8, 7, 5];
    static readonly int[] W2 = [0, 21, 43, 64], W3 = [0, 9, 18, 27, 37, 46, 55, 64], W4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];
    const int ModeHasPBits = 0b11001011;

    ref struct Bits
    {
        ulong lo, hi;
        public Bits(ReadOnlySpan<byte> b) { lo = BinaryPrimitives.ReadUInt64LittleEndian(b); hi = BinaryPrimitives.ReadUInt64LittleEndian(b[8..]); }
        public int Read(int n)
        {
            if (n == 0) return 0;
            ulong mask = (1UL << n) - 1;
            int r = (int)(lo & mask);
            lo = (lo >> n) | ((hi & mask) << (64 - n));
            hi >>= n;
            return r;
        }
    }

    static int Interp(int a, int b, int[] w, int i) => (a * (64 - w[i]) + b * w[i] + 32) >> 6;

    public static void DecodeBlock(ReadOnlySpan<byte> src, Span<byte> o)
    {
        var bs = new Bits(src);
        int mode = 0;
        while (mode < 8 && bs.Read(1) == 0) mode++;
        if (mode >= 8) { o[..64].Clear(); return; }
        int partition = 0, numPartitions = 1, rotation = 0, isb = 0;
        if (mode is 0 or 1 or 2 or 3 or 7)
        {
            numPartitions = mode is 0 or 2 ? 3 : 2;
            partition = bs.Read(mode == 0 ? 4 : 6);
        }
        int numEp = numPartitions * 2;
        if (mode is 4 or 5) { rotation = bs.Read(2); if (mode == 4) isb = bs.Read(1); }
        Span<int> ep = stackalloc int[24]; // [6][4]
        for (int c = 0; c < 3; c++) for (int j = 0; j < numEp; j++) ep[j * 4 + c] = bs.Read(ColBits[mode]);
        if (AlphaBits[mode] > 0) for (int j = 0; j < numEp; j++) ep[j * 4 + 3] = bs.Read(AlphaBits[mode]);
        if (mode is 0 or 1 or 3 or 6 or 7)
        {
            for (int i = 0; i < numEp * 4; i++) ep[i] <<= 1;
            if (mode == 1)
            {
                int i0 = bs.Read(1), j0 = bs.Read(1);
                for (int k = 0; k < 3; k++) { ep[k] |= i0; ep[4 + k] |= i0; ep[8 + k] |= j0; ep[12 + k] |= j0; }
            }
            else
            {
                for (int i = 0; i < numEp; i++) { int pb = bs.Read(1); for (int k = 0; k < 4; k++) ep[i * 4 + k] |= pb; }
            }
        }
        int pbit = (ModeHasPBits >> mode) & 1;
        for (int i = 0; i < numEp; i++)
        {
            int j = ColBits[mode] + pbit;
            for (int k = 0; k < 3; k++) { int v = ep[i * 4 + k] << (8 - j); ep[i * 4 + k] = v | (v >> j); }
            j = AlphaBits[mode] + pbit;
            { int v = ep[i * 4 + 3] << (8 - j); ep[i * 4 + 3] = v | (v >> j); }
        }
        if (AlphaBits[mode] == 0) for (int j = 0; j < numEp; j++) ep[j * 4 + 3] = 255;

        int ib = mode is 0 or 1 ? 3 : mode == 6 ? 4 : 2;
        int ib2 = mode == 4 ? 3 : mode == 5 ? 2 : 0;
        int[] w = ib == 2 ? W2 : ib == 3 ? W3 : W4;
        int[] w2 = ib2 == 2 ? W2 : W3;
        Span<int> idx = stackalloc int[16];
        for (int t = 0; t < 16; t++)
        {
            int ps = numPartitions == 1 ? (t == 0 ? 128 : 0) : (numPartitions == 2 ? P2 : P3)[partition * 16 + t];
            int bits = ib - ((ps & 0x80) != 0 ? 1 : 0);
            idx[t] = bs.Read(bits);
        }
        for (int t = 0; t < 16; t++)
        {
            int ps = numPartitions == 1 ? 0 : (numPartitions == 2 ? P2 : P3)[partition * 16 + t] & 3;
            int e0 = ps * 2 * 4, e1 = e0 + 4;
            int index = idx[t], r, g, b, a;
            if (ib2 == 0)
            {
                r = Interp(ep[e0], ep[e1], w, index); g = Interp(ep[e0 + 1], ep[e1 + 1], w, index);
                b = Interp(ep[e0 + 2], ep[e1 + 2], w, index); a = Interp(ep[e0 + 3], ep[e1 + 3], w, index);
            }
            else
            {
                int index2 = bs.Read(t == 0 ? ib2 - 1 : ib2);
                if (isb == 0)
                {
                    r = Interp(ep[e0], ep[e1], w, index); g = Interp(ep[e0 + 1], ep[e1 + 1], w, index);
                    b = Interp(ep[e0 + 2], ep[e1 + 2], w, index); a = Interp(ep[e0 + 3], ep[e1 + 3], w2, index2);
                }
                else
                {
                    r = Interp(ep[e0], ep[e1], w2, index2); g = Interp(ep[e0 + 1], ep[e1 + 1], w2, index2);
                    b = Interp(ep[e0 + 2], ep[e1 + 2], w2, index2); a = Interp(ep[e0 + 3], ep[e1 + 3], w, index);
                }
            }
            switch (rotation) { case 1: (a, r) = (r, a); break; case 2: (a, g) = (g, a); break; case 3: (a, b) = (b, a); break; }
            o[t * 4] = (byte)r; o[t * 4 + 1] = (byte)g; o[t * 4 + 2] = (byte)b; o[t * 4 + 3] = (byte)a;
        }
    }
}
