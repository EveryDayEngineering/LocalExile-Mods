// The .smd and .ast readers are adapted from poe_data_tools (https://github.com/adamthedash/poe_data_tools, Apache License 2.0, see LICENSE at the repository root): ported to C# and trimmed to what the previews use.
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

public struct SkinVertex
{
    public Vector3 Pos, Normal;
    public Vector2 Uv;
    public byte B0, B1, B2, B3;
    public byte W0, W1, W2, W3;
}

public sealed record SmdShape(string Name, int FirstIndex, int IndexCount);

public sealed class SmdMesh
{
    public int Version, VertexFormat;
    public SkinVertex[] Vertices = [];
    public int[] Indices = [];
    public List<SmdShape> Shapes = [];
    public float[] BBox = new float[6];

    /// <summary>
    /// .smd reader. Layouts after poe_data_tools (adamthedash, Apache-2.0) smd/parser.rs + dolm/parser.rs:
    ///  v1/v2: u8 ver, u32 tris, u32 verts, u8 vfmt, u16 shapes, u32 nameBytes, f32[6] bbox, (v2: u32),
    ///         shapes*(u32 nameLen, u32 firstTriangle), names (UTF-16), indices, vertices.
    ///  v3+:   u8 ver, u8 vfmt, u16 shapes, u32 nameBytes, f32[6] bbox, DOLm, u32 nameLen[shapes], names.
    /// Vertex (v1/v2): pos f32x3, normal i8x4, tangent i8x4, uv f16x2, bones u8x4, weights u8x4,
    ///         +4 if vfmt bit1, +4 (uv1) if vfmt bit0.
    /// </summary>
    public static SmdMesh Read(byte[] d)
    {
        var m = new SmdMesh { Version = d[0] };
        int p = 1;
        if (m.Version < 3)
        {
            int tris = I32(d, p), verts = I32(d, p + 4); p += 8;
            m.VertexFormat = d[p++];
            int nShapes = U16(d, p); p += 2;
            p += 4; // name bytes
            for (int i = 0; i < 6; i++) { m.BBox[i] = F32(d, p); p += 4; }
            if (m.Version == 2) p += 4;
            var ext = new (int nameLen, int firstTri)[nShapes];
            for (int i = 0; i < nShapes; i++) { ext[i] = (I32(d, p), I32(d, p + 4)); p += 8; }
            var names = new string[nShapes];
            for (int i = 0; i < nShapes; i++) { names[i] = Encoding.Unicode.GetString(d, p, ext[i].nameLen); p += ext[i].nameLen; }
            m.Indices = ReadIndices(d, ref p, tris * 3, verts);
            int stride = 32 + (((m.VertexFormat >> 1) & 1) == 1 ? 4 : 0) + ((m.VertexFormat & 1) == 1 ? 4 : 0);
            m.Vertices = new SkinVertex[verts];
            for (int i = 0; i < verts; i++, p += stride) m.Vertices[i] = ReadVertexClassic(d, p);
            for (int i = 0; i < nShapes; i++)
            {
                int first = ext[i].firstTri * 3;
                int end = i + 1 < nShapes ? ext[i + 1].firstTri * 3 : tris * 3;
                m.Shapes.Add(new SmdShape(names[i], first, end - first));
            }
        }
        else
        {
            m.VertexFormat = d[p++];
            int nShapes = U16(d, p); p += 2;
            p += 4;
            for (int i = 0; i < 6; i++) { m.BBox[i] = F32(d, p); p += 4; }
            var (verts, idx, ranges) = Dolm.Read(d, ref p, nShapes);
            m.Vertices = verts; m.Indices = idx;
            var lens = new int[nShapes];
            for (int i = 0; i < nShapes; i++) { lens[i] = I32(d, p); p += 4; }
            for (int i = 0; i < nShapes; i++)
            {
                string n = Encoding.Unicode.GetString(d, p, lens[i]); p += lens[i];
                m.Shapes.Add(new SmdShape(n, ranges[i].first, ranges[i].count));
            }
        }
        return m;
    }

    internal static SkinVertex ReadVertexClassic(byte[] d, int p) => new()
    {
        Pos = new Vector3(F32(d, p), F32(d, p + 4), F32(d, p + 8)),
        Normal = new Vector3((sbyte)d[p + 12] / 127f, (sbyte)d[p + 13] / 127f, (sbyte)d[p + 14] / 127f),
        Uv = new Vector2((float)BitConverter.UInt16BitsToHalf(U16(d, p + 20)), (float)BitConverter.UInt16BitsToHalf(U16(d, p + 22))),
        B0 = d[p + 24], B1 = d[p + 25], B2 = d[p + 26], B3 = d[p + 27],
        W0 = d[p + 28], W1 = d[p + 29], W2 = d[p + 30], W3 = d[p + 31],
    };

    internal static int[] ReadIndices(byte[] d, ref int p, int count, int verts)
    {
        if (verts is < 0 or > 500000 || count is < 0 or > 3000000 || count > (d.Length - p) / 2)
            throw new InvalidDataException("invalid mesh size");
        var r = new int[count];
        if (verts < 0x10000) { for (int i = 0; i < count; i++) { r[i] = U16(d, p); p += 2; } }
        else { for (int i = 0; i < count; i++) { r[i] = I32(d, p); p += 4; } }
        return r;
    }

    internal static int I32(byte[] d, int p) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p));
    internal static ushort U16(byte[] d, int p) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p));
    internal static float F32(byte[] d, int p) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(p));
}

/// <summary>DOLm LOD container (SMD v3+, FMT). Reads LOD0 only.</summary>
public static class Dolm
{
    public static (SkinVertex[] verts, int[] idx, (int first, int count)[] ranges) Read(byte[] d, ref int p, int nShapes)
    {
        if (Encoding.ASCII.GetString(d, p, 4) != "DOLm") throw new InvalidDataException($"no DOLm at {p}");
        p += 4;
        int lodVer = SmdMesh.U16(d, p); p += 2;
        int levels = d[p++];
        int lodShapes = SmdMesh.U16(d, p); p += 2;
        uint flags = (uint)SmdMesh.I32(d, p); p += 4;
        var counts = new (int tris, int verts)[levels];
        for (int i = 0; i < levels; i++) { counts[i] = (SmdMesh.I32(d, p), SmdMesh.I32(d, p + 4)); p += 8; }
        SkinVertex[] v0 = []; int[] i0 = []; var r0 = new (int, int)[lodShapes];
        for (int lv = 0; lv < levels; lv++)
        {
            for (int s = 0; s < lodShapes; s++) { if (lv == 0) r0[s] = (SmdMesh.I32(d, p), SmdMesh.I32(d, p + 4)); p += 8; }
            var idx = SmdMesh.ReadIndices(d, ref p, counts[lv].tris * 3, counts[lv].verts);
            int stride = Stride(flags);
            if (lv == 0)
            {
                i0 = idx;
                v0 = new SkinVertex[counts[lv].verts];
                for (int i = 0; i < v0.Length; i++) v0[i] = ReadVertex(d, p + i * stride, flags);
            }
            p += counts[lv].verts * stride;
            if (lodVer > 3)
            {
                int g = SmdMesh.I32(d, p); p += 4;
                p += g * g * (counts[lv].verts < 0x10000 ? 2 : 4);
            }
        }
        return (v0, i0, r0);
    }

    // Vertex layout order per GGPKExplorer research (PoE game code): pos(0x200) normal(0x10) tangent(0x20)
    // uv0(0x08) uv1(0x80) uv2(0x100) bones(0x04) col0(0x01) col1(0x02) col2(0x40)
    static int Stride(uint f)
    {
        int s = 0;
        if ((f & 0x200) != 0 || true) s += 12; // position always present
        if ((f & 0x10) != 0) s += 4;
        if ((f & 0x20) != 0) s += 4;
        if ((f & 0x08) != 0) s += 4;
        if ((f & 0x80) != 0) s += 8;
        if ((f & 0x100) != 0) s += 8;
        if ((f & 0x04) != 0) s += 8;
        if ((f & 0x01) != 0) s += 4;
        if ((f & 0x02) != 0) s += 4;
        if ((f & 0x40) != 0) s += 4;
        return s;
    }

    static SkinVertex ReadVertex(byte[] d, int p, uint f)
    {
        var v = new SkinVertex { Pos = new(SmdMesh.F32(d, p), SmdMesh.F32(d, p + 4), SmdMesh.F32(d, p + 8)), W0 = 255 };
        p += 12;
        if ((f & 0x10) != 0) { v.Normal = new((sbyte)d[p] / 127f, (sbyte)d[p + 1] / 127f, (sbyte)d[p + 2] / 127f); p += 4; }
        if ((f & 0x20) != 0) p += 4;
        if ((f & 0x08) != 0) { v.Uv = new((float)BitConverter.UInt16BitsToHalf(SmdMesh.U16(d, p)), (float)BitConverter.UInt16BitsToHalf(SmdMesh.U16(d, p + 2))); p += 4; }
        if ((f & 0x80) != 0) p += 8;
        if ((f & 0x100) != 0) p += 8;
        if ((f & 0x04) != 0)
        {
            v.B0 = d[p]; v.B1 = d[p + 1]; v.B2 = d[p + 2]; v.B3 = d[p + 3];
            v.W0 = d[p + 4]; v.W1 = d[p + 5]; v.W2 = d[p + 6]; v.W3 = d[p + 7];
        }
        return v;
    }
}

public sealed record AstBone(string Name, int Parent, Matrix4x4 Local);
public sealed record Key3(float T, Vector3 V);
public sealed record KeyQ(float T, Quaternion Q);
public sealed record AstTrack(int Bone, Key3[] S, KeyQ[] R, Key3[] P);
public sealed class AstClip
{
    public string Name = "", Parent = "";
    public int Fps, Flags, TrackCount, Offset, Length;
    public List<AstTrack> Tracks = [];
    public float Duration => Tracks.Count == 0 ? 0 : Tracks.Max(t => Math.Max(t.S.LastOrDefault()?.T ?? 0, Math.Max(t.R.LastOrDefault()?.T ?? 0, t.P.LastOrDefault()?.T ?? 0)));
}

public sealed class AstFile
{
    public int Version;
    public List<AstBone> Bones = [];
    public List<AstClip> Clips = [];

    /// <summary>
    /// .ast reader after poe_data_tools (adamthedash, Apache-2.0) ast/parser.rs:
    /// header: u8 ver, u8 bones, u8 unk, u16 anims, u8, u8, u8 lights.
    /// bone: u8 sibling, u8 child, f32[16] local matrix, u8 nameLen, (v8+: u8), name.
    /// light: u8 nameLen, 51 B, (v7+: 4 B), (v9+: 4 B), name.
    /// anim (v8+): u8 tracks, u8, u8 fps, u8, (v10+: u8), u8 nameLen, (v11+: u8 parentLen), u32 off, u32 len, name, (v11+: parent).
    /// then a bundle (Oodle) holding all track data; per anim slice [off, off+len).
    /// track: u8, u32 bone, u32 nS, nR, nP, n2, n3, n4, (v10+: u32), S[16B], R[20B], P[16B], then 16/20/16 B arrays.
    /// </summary>
    public static AstFile Read(byte[] d, OodleDecompress oodle)
    {
        var a = new AstFile { Version = d[0], _oodle = oodle };
        int v = a.Version;
        int nBones = d[1];
        int nAnims = SmdMesh.U16(d, 3);
        int nLights = d[7];
        int p = 8;
        var sib = new int[nBones]; var child = new int[nBones]; var mats = new Matrix4x4[nBones]; var names = new string[nBones];
        for (int b = 0; b < nBones; b++)
        {
            sib[b] = d[p]; child[b] = d[p + 1];
            var f = new float[16];
            for (int i = 0; i < 16; i++) f[i] = SmdMesh.F32(d, p + 2 + i * 4);
            mats[b] = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
            int nl = d[p + 66];
            p += 67 + (v >= 8 ? 1 : 0);
            names[b] = Encoding.ASCII.GetString(d, p, nl); p += nl;
        }
        var parent = new int[nBones]; Array.Fill(parent, -1);
        var seen = new bool[nBones];
        void Walk(int i, int par)
        {
            while (i != 255 && i < nBones && !seen[i])
            {
                seen[i] = true; parent[i] = par;
                if (child[i] != 255) Walk(child[i], i);
                i = sib[i];
            }
        }
        Walk(0, -1);
        for (int b = 0; b < nBones; b++) a.Bones.Add(new AstBone(names[b], parent[b], mats[b]));

        for (int l = 0; l < nLights; l++)
        {
            int nl = d[p];
            p += 1 + 51 + (v >= 7 ? 4 : 0) + (v >= 9 ? 4 : 0) + nl;
        }
        if (v < 8) throw new NotSupportedException($"AST v{v} (inline tracks) not implemented");
        for (int i = 0; i < nAnims; i++)
        {
            var c = new AstClip { TrackCount = d[p], Fps = d[p + 2], Flags = d[p + 3] };
            p += 4;
            if (v >= 10) p++;
            int nl = d[p++];
            int pl = v >= 11 ? d[p++] : 0;
            c.Offset = SmdMesh.I32(d, p); c.Length = SmdMesh.I32(d, p + 4); p += 8;
            c.Name = Encoding.ASCII.GetString(d, p, nl); p += nl;
            c.Parent = Encoding.ASCII.GetString(d, p, pl); p += pl;
            a.Clips.Add(c);
        }
        a._bundle = d.AsSpan(p).ToArray();
        return a;
    }

    byte[]? _bundle; byte[]? _blob; OodleDecompress? _oodle;

    public void LoadTracks(AstClip c)
    {
        if (c.Tracks.Count > 0) return;
        _blob ??= Bundle.Decompress(_bundle!, _oodle!);
        var d = _blob;
        int p = c.Offset, end = checked(c.Offset + c.Length);
        if (p < 0 || end > d.Length) throw new InvalidDataException("invalid clip");
        for (int t = 0; t < c.TrackCount && p < end; t++)
        {
            int bone = SmdMesh.I32(d, p + 1);
            int nS = SmdMesh.I32(d, p + 5), nR = SmdMesh.I32(d, p + 9), nP = SmdMesh.I32(d, p + 13);
            int n2 = SmdMesh.I32(d, p + 17), n3 = SmdMesh.I32(d, p + 21), n4 = SmdMesh.I32(d, p + 25);
            p += 29 + (Version >= 10 ? 4 : 0);
            if (nS < 0 || nR < 0 || nP < 0 || 16L * nS + 20L * nR + 16L * nP > end - p)
                throw new InvalidDataException("invalid track size");
            var S = new Key3[nS]; for (int i = 0; i < nS; i++, p += 16) S[i] = new(SmdMesh.F32(d, p), new(SmdMesh.F32(d, p + 4), SmdMesh.F32(d, p + 8), SmdMesh.F32(d, p + 12)));
            var R = new KeyQ[nR]; for (int i = 0; i < nR; i++, p += 20) R[i] = new(SmdMesh.F32(d, p), new(SmdMesh.F32(d, p + 4), SmdMesh.F32(d, p + 8), SmdMesh.F32(d, p + 12), SmdMesh.F32(d, p + 16)));
            var P = new Key3[nP]; for (int i = 0; i < nP; i++, p += 16) P[i] = new(SmdMesh.F32(d, p), new(SmdMesh.F32(d, p + 4), SmdMesh.F32(d, p + 8), SmdMesh.F32(d, p + 12)));
            p += n2 * 16 + n3 * 20 + n4 * 16;
            if (bone < Bones.Count) c.Tracks.Add(new AstTrack(bone, S, R, P));
        }
    }
}

/// <summary>Text-file helpers: .ao/.aoc chain, .sm, .mat.</summary>
public static class TextFormats
{
    public sealed class ObjectFiles
    {
        public string? Skeleton;
        public List<string> Skins = [];
        public HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Socket, string Ao)> Attachments = [];
        public Dictionary<string, (string Parent, Vector3 T)> Sockets = new(StringComparer.OrdinalIgnoreCase);
        public string? DefaultAnimation;
        public List<string> Chain = [];
    }

    /// <summary>Follow .aoc (or the client block of .ao, 3.29 has no .aoc for many monsters) through `extends`.</summary>
    public static ObjectFiles ResolveAo(GameFiles gfs, string aoPath)
    {
        var r = new ObjectFiles();
        string? cur = aoPath;
        while (cur != null && r.Chain.Count < 16)
        {
            string basePath = cur.EndsWith(".ao", StringComparison.OrdinalIgnoreCase) || cur.EndsWith(".aoc", StringComparison.OrdinalIgnoreCase)
                ? cur[..cur.LastIndexOf('.')] : cur;
            string? txt = gfs.TryReadText(basePath + ".aoc") ?? gfs.TryReadText(basePath + ".ao");
            if (txt == null) break;
            r.Chain.Add(basePath);
            r.Skeleton ??= Regex.Match(txt, @"\bskeleton\s*=\s*""([^""]+)""") is { Success: true } m ? m.Groups[1].Value : null;
            if (r.Skins.Count == 0)
                foreach (Match sm in Regex.Matches(txt, @"\bskin\s*=\s*""([^""]+)"""))
                    r.Skins.Add(sm.Groups[1].Value);
            foreach (Match hm in Regex.Matches(txt, @"\bhide_segments\s*=\s*""([^""]*)"""))
                foreach (var s in hm.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) r.Hidden.Add(s);
            foreach (Match am in Regex.Matches(txt, @"\battached_object\s*=\s*""(\S+)\s+([^""]+)"""))
                r.Attachments.Add((am.Groups[1].Value, am.Groups[2].Value.Trim()));
            r.DefaultAnimation ??= Regex.Match(txt, @"\bdefault_animation\s*=\s*""([^""]+)""") is { Success: true } dm ? dm.Groups[1].Value : null;
            foreach (Match so in Regex.Matches(txt, @"\bsocket\s*=\s*""([^""]+)""\s*parent\s*=\s*""([^""]+)""(?:\s*translation\s*=\s*""([^""]+)"")?"))
            {
                var t = so.Groups[3].Success ? so.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : [0f, 0f, 0f];
                r.Sockets.TryAdd(so.Groups[1].Value, (so.Groups[2].Value, new Vector3(t[0], t[1], t[2])));
            }
            var ext = Regex.Match(txt, @"^\s*extends\s+""([^""]+)""", RegexOptions.Multiline);
            cur = ext.Success && ext.Groups[1].Value != "nothing" ? ext.Groups[1].Value : null;
        }
        return r;
    }

    public sealed record SmInfo(string Smd, List<string> ShapeMaterials);

    public static SmInfo ReadSm(string txt)
    {
        var lines = txt.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        string smd = "";
        var mats = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("SkinnedMeshData")) smd = Regex.Match(lines[i], "\"([^\"]+)\"").Groups[1].Value;
            else if (lines[i].StartsWith("Materials"))
            {
                int n = int.Parse(lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
                for (int k = 0; k < n; k++)
                {
                    var m = Regex.Match(lines[++i], "\"([^\"]*)\"\\s+(\\d+)");
                    for (int c = 0; c < int.Parse(m.Groups[2].Value); c++) mats.Add(m.Groups[1].Value);
                }
            }
        }
        return new SmInfo(smd, mats);
    }

    public sealed record MatInfo(string? Albedo, string BlendMode, string Parent);

    /// <summary>.mat v4 JSON: pick the albedo texture from graphinstances custom_parameters (name contains "Albedo"/"Colour"/"Diffuse"), else first texture.</summary>
    public static MatInfo ReadMat(string txt)
    {
        using var doc = JsonDocument.Parse(txt, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        string blend = "";
        if (root.TryGetProperty("defaultgraph", out var dg) && dg.TryGetProperty("overriden_blend_mode", out var bm)) blend = bm.GetString() ?? "";
        string? albedo = null, parent = "";
        if (root.TryGetProperty("graphinstances", out var gis))
            foreach (var gi in gis.EnumerateArray())
            {
                if (gi.TryGetProperty("parent", out var pe)) parent = pe.GetString() ?? "";
                if (!gi.TryGetProperty("custom_parameters", out var cps)) continue;
                foreach (var cp in cps.EnumerateArray())
                {
                    string n = cp.TryGetProperty("name", out var ne) ? ne.GetString() ?? "" : "";
                    if (!(n.Contains("Albedo", StringComparison.OrdinalIgnoreCase) || n.Contains("Colour", StringComparison.OrdinalIgnoreCase) || n.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) || n.Contains("Color", StringComparison.OrdinalIgnoreCase))) continue;
                    if (!cp.TryGetProperty("parameters", out var ps)) continue;
                    foreach (var pp in ps.EnumerateArray())
                        if (pp.ValueKind == JsonValueKind.Object && pp.TryGetProperty("path", out var path) && albedo == null) albedo = path.GetString();
                }
            }
        if (root.TryGetProperty("graphinstances", out var gis2))
            parent = string.Join(";", gis2.EnumerateArray().Select(g => g.TryGetProperty("parent", out var pe2) ? pe2.GetString() : "").Where(s => !string.IsNullOrEmpty(s)));
        if (albedo == null && root.TryGetProperty("graphinstances", out var gis3))
            foreach (var gi in gis3.EnumerateArray()) // e.g. base_color_texture in BasicColour.fxgraph
                if (gi.TryGetProperty("custom_parameters", out var cps))
                    foreach (var cp in cps.EnumerateArray())
                        if (cp.TryGetProperty("parameters", out var ps))
                            foreach (var pp in ps.EnumerateArray())
                                if (albedo == null && pp.ValueKind == JsonValueKind.Object && pp.TryGetProperty("path", out var path)
                                    && path.GetString() is { } s && !s.Contains("normal", StringComparison.OrdinalIgnoreCase)) albedo = s;
        if (albedo == null && root.TryGetProperty("textures", out var texs))
            foreach (var t in texs.EnumerateArray())
            {
                string f = t.TryGetProperty("filename", out var fe) ? fe.GetString() ?? "" : "";
                if (albedo == null && !f.Contains("normal", StringComparison.OrdinalIgnoreCase) && !f.Contains("specular", StringComparison.OrdinalIgnoreCase)) albedo = f;
            }
        return new MatInfo(albedo, blend, parent ?? "");
    }
}
