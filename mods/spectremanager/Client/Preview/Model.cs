using System.Numerics;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

public sealed class Submesh
{
    public string Name = "", Material = "";
    public int First, Count; // into Model.Indices
    public Image? Texture;
    public bool AlphaTest, Additive, Unlit;
}

/// <summary>A monster: all skin meshes merged, plus skeleton.</summary>
public sealed class Model
{
    public List<SkinVertex> Vertices = [];
    public List<int> Indices = [];
    public List<Submesh> Parts = [];
    public AstFile? Skeleton;
    public List<string> Log = [];
    public TextFormats.ObjectFiles Files = new();
    public List<(string Socket, Model Child)> Attached = [];

    public static Model Load(GameFiles gfs, string aoPath, int depth = 0)
    {
        var m = new Model();
        var of = m.Files = TextFormats.ResolveAo(gfs, aoPath);
        m.Log.Add($"ao chain: {string.Join(" -> ", of.Chain)}");
        m.Log.Add($"skeleton: {of.Skeleton}; default_animation={of.DefaultAnimation}; hidden segments: {of.Hidden.Count}");
        if (of.Skeleton != null) m.Skeleton = AstFile.Read(gfs.Read(of.Skeleton), gfs.Oodle);
        var texCache = new Dictionary<string, Image?>(StringComparer.OrdinalIgnoreCase);
        foreach (var skin in of.Skins)
        {
            m.Log.Add($"skin: {skin}");
            var sm = TextFormats.ReadSm(gfs.ReadText(skin));
            var smdBytes = gfs.Read(sm.Smd);
            var smd = SmdMesh.Read(smdBytes);
            m.Log.Add($"  smd {sm.Smd}: v{smd.Version} vfmt={smd.VertexFormat} verts={smd.Vertices.Length} tris={smd.Indices.Length / 3} shapes={smd.Shapes.Count} mats={sm.ShapeMaterials.Count}");
            int baseV = m.Vertices.Count, baseI = m.Indices.Count;
            m.Vertices.AddRange(smd.Vertices);
            m.Indices.AddRange(smd.Indices.Select(i => i + baseV));
            for (int s = 0; s < smd.Shapes.Count; s++)
            {
                var sh = smd.Shapes[s];
                string mat = s < sm.ShapeMaterials.Count ? sm.ShapeMaterials[s] : sm.ShapeMaterials.LastOrDefault() ?? "";
                var part = new Submesh { Name = sh.Name, Material = mat, First = baseI + sh.FirstIndex, Count = sh.IndexCount };
                if (of.Hidden.Contains(sh.Name)) { m.Log.Add($"  shape {sh.Name} hidden (hide_segments)"); continue; }
                if (mat.Length > 0 && gfs.TryReadText(mat) is { } mtxt)
                {
                    var mi = TextFormats.ReadMat(mtxt);
                    bool Has(string s) => mi.Parent.Contains(s, StringComparison.OrdinalIgnoreCase) || mi.BlendMode.Contains(s, StringComparison.OrdinalIgnoreCase);
                    part.Additive = Has("Additive");
                    part.Unlit = Has("DisableLighting");
                    // shortcut: alpha-blended materials are alpha-tested at 0.5 (no sorting); fine for cards.
                    part.AlphaTest = !part.Additive && (Has("AlphaTest") || Has("AlphaBlend") || mi.BlendMode.Length > 0 && !Has("Opaque"));
                    if (mi.Albedo != null)
                    {
                        if (!texCache.TryGetValue(mi.Albedo, out var tex))
                        {
                            try { tex = LoadDds(gfs, mi.Albedo); }
                            catch (Exception e) { m.Log.Add($"  ! texture {mi.Albedo}: {e.Message}"); tex = null; }
                            texCache[mi.Albedo] = tex;
                        }
                        part.Texture = tex;
                    }
                    m.Log.Add($"  shape {sh.Name} [{sh.FirstIndex}+{sh.IndexCount}] mat={mat} blend='{mi.BlendMode}' parent={mi.Parent} albedo={mi.Albedo} {(part.Texture != null ? $"{part.Texture.W}x{part.Texture.H}" : "NO TEX")}");
                }
                else m.Log.Add($"  shape {sh.Name} [{sh.FirstIndex}+{sh.IndexCount}] mat={mat} (missing)");
                m.Parts.Add(part);
            }
        }
        if (depth < 3)
            foreach (var (sock, ao) in of.Attachments)
            {
                m.Log.Add($"attach {ao} @ {sock}");
                try
                {
                    var c = Load(gfs, ao, depth + 1);
                    m.Log.AddRange(c.Log.Select(l => "    " + l));
                    m.Attached.Add((sock, c));
                }
                catch (Exception e) { m.Log.Add($"  ! attachment failed: {e.Message}"); }
            }
        return m;
    }

    static Image LoadDds(GameFiles gfs, string path)
    {
        var d = gfs.Read(path);
        // Bundled .dds can be a text link "*Art/....dds" to another texture.
        for (int hop = 0; hop < 4 && d.Length > 0 && d[0] == (byte)'*'; hop++)
            d = gfs.Read(System.Text.Encoding.UTF8.GetString(d, 1, d.Length - 1).Trim('\0', ' ', '\r', '\n'));
        return Dds.Decode(d);
    }
}

/// <summary>Pose sampling: per-channel key interpolation, local = S*R*T (row vectors), world = local*parentWorld.</summary>
public sealed class Animator
{
    readonly AstFile _ast;
    readonly Vector3[] _bS, _bT; readonly Quaternion[] _bR;
    public readonly Matrix4x4[] InvBind;
    public readonly Matrix4x4[] BindWorld;

    public Animator(AstFile ast)
    {
        _ast = ast;
        int n = ast.Bones.Count;
        _bS = new Vector3[n]; _bT = new Vector3[n]; _bR = new Quaternion[n];
        BindWorld = new Matrix4x4[n]; InvBind = new Matrix4x4[n];
        // parent-before-child order (bones are stored as first-child/next-sibling, usually already in order)
        var done = new bool[n];
        while (_order.Count < n)
        {
            int before = _order.Count;
            for (int i = 0; i < n; i++)
                if (!done[i] && (ast.Bones[i].Parent < 0 || done[ast.Bones[i].Parent])) { done[i] = true; _order.Add(i); }
            if (_order.Count == before) throw new InvalidDataException("bone cycle");
        }
        foreach (int i in _order)
        {
            Matrix4x4.Decompose(ast.Bones[i].Local, out _bS[i], out _bR[i], out _bT[i]);
            int p = ast.Bones[i].Parent;
            BindWorld[i] = p >= 0 ? ast.Bones[i].Local * BindWorld[p] : ast.Bones[i].Local;
            Matrix4x4.Invert(BindWorld[i], out InvBind[i]);
        }
    }

    readonly List<int> _order = [];
    /// <summary>Bone world matrices of the last Sample call.</summary>
    public Matrix4x4[] World = [];
    public int BoneIndex(string name) => _ast.Bones.FindIndex(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public (Vector3 S, Quaternion R, Vector3 T) BindLocal(int b) => (_bS[b], _bR[b], _bT[b]);

    public Matrix4x4[] Sample(AstClip? clip, float t)
    {
        int n = _ast.Bones.Count;
        var S = (Vector3[])_bS.Clone(); var R = (Quaternion[])_bR.Clone(); var T = (Vector3[])_bT.Clone();
        if (clip != null)
            foreach (var tr in clip.Tracks)
            {
                if (tr.S.Length > 0) S[tr.Bone] = Lerp(tr.S, t);
                if (tr.R.Length > 0) R[tr.Bone] = Slerp(tr.R, t);
                if (tr.P.Length > 0) T[tr.Bone] = Lerp(tr.P, t);
            }
        var world = new Matrix4x4[n];
        foreach (int i in _order)
        {
            var local = Matrix4x4.CreateScale(S[i]) * Matrix4x4.CreateFromQuaternion(R[i]) * Matrix4x4.CreateTranslation(T[i]);
            int p = _ast.Bones[i].Parent;
            world[i] = p >= 0 ? local * world[p] : local;
        }
        var skin = new Matrix4x4[n];
        for (int i = 0; i < n; i++) skin[i] = InvBind[i] * world[i];
        World = world;
        return skin;
    }

    static Vector3 Lerp(Key3[] k, float t)
    {
        if (k.Length == 1 || t <= k[0].T) return k[0].V;
        if (t >= k[^1].T) return k[^1].V;
        int i = Find(k.Length, j => k[j].T, t);
        float u = (t - k[i].T) / Math.Max(1e-6f, k[i + 1].T - k[i].T);
        return Vector3.Lerp(k[i].V, k[i + 1].V, u);
    }

    static Quaternion Slerp(KeyQ[] k, float t)
    {
        if (k.Length == 1 || t <= k[0].T) return k[0].Q;
        if (t >= k[^1].T) return k[^1].Q;
        int i = Find(k.Length, j => k[j].T, t);
        float u = (t - k[i].T) / Math.Max(1e-6f, k[i + 1].T - k[i].T);
        return Quaternion.Normalize(Quaternion.Slerp(k[i].Q, k[i + 1].Q, u)); // Slerp takes the short path
    }

    static int Find(int n, Func<int, float> time, float t)
    {
        int lo = 0, hi = n - 1;
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (time(mid) <= t) lo = mid; else hi = mid; }
        return lo;
    }
}
