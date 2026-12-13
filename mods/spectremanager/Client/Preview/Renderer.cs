using System.Numerics;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

/// <summary>
/// CPU skinning + orthographic software rasterizer (z-buffer, bilinear albedo, Lambert, alpha test),
/// supersampled SS x SS and box-downsampled.
/// PoE model space: Z is down (up = -Z).
/// </summary>
public sealed class Renderer
{
    public int Size = 256, SS = 3;
    public float ElevationDeg = 38, AzimuthDeg = 0;
    public bool Mirror;
    Vector3 _right, _up, _fwd; // camera basis in model space
    public float Scale; public Vector2 Center;
    // direction TO the light, camera space: x right, y up, z toward camera (key light upper-left-front)
    public Vector3 LightDir = Vector3.Normalize(new Vector3(-0.45f, 0.7f, 0.6f));
    public float Exposure = 1.15f;

    public void SetupCamera()
    {
        float e = ElevationDeg * MathF.PI / 180, a = AzimuthDeg * MathF.PI / 180;
        var worldUp = new Vector3(0, 0, -1);
        var toCam = new Vector3(MathF.Cos(e) * MathF.Cos(a), MathF.Cos(e) * MathF.Sin(a), -MathF.Sin(e));
        _fwd = -toCam;
        _right = Vector3.Normalize(Vector3.Cross(worldUp, toCam));
        if (Mirror) _right = -_right;
        _up = Vector3.Normalize(Vector3.Cross(toCam, Vector3.Normalize(Vector3.Cross(worldUp, toCam))));
    }

    public Vector3 ToCam(Vector3 p) => new(Vector3.Dot(p, _right), Vector3.Dot(p, _up), -Vector3.Dot(p, _fwd));

    public static (Vector3[] pos, Vector3[] nrm) Skin(Model m, Matrix4x4[]? skin)
    {
        int n = m.Vertices.Count;
        var P = new Vector3[n]; var N = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            var v = m.Vertices[i];
            if (skin == null) { P[i] = v.Pos; N[i] = v.Normal; continue; }
            Vector3 p = default, nn = default;
            float wsum = v.W0 + v.W1 + v.W2 + v.W3;
            if (wsum <= 0) { p = v.Pos; nn = v.Normal; }
            else
            {
                Acc(ref p, ref nn, v, v.B0, v.W0, skin); Acc(ref p, ref nn, v, v.B1, v.W1, skin);
                Acc(ref p, ref nn, v, v.B2, v.W2, skin); Acc(ref p, ref nn, v, v.B3, v.W3, skin);
                p /= wsum;
            }
            P[i] = p; N[i] = nn.LengthSquared() > 0 ? Vector3.Normalize(nn) : v.Normal;
        }
        return (P, N);

        static void Acc(ref Vector3 p, ref Vector3 n, in SkinVertex v, byte b, byte w, Matrix4x4[] s)
        {
            if (w == 0 || b >= s.Length) return;
            p += Vector3.Transform(v.Pos, s[b]) * w;
            n += Vector3.TransformNormal(v.Normal, s[b]) * w;
        }
    }

    /// <summary>Fit framing to the union of all given poses (projected).</summary>
    public void Frame(IEnumerable<Vector3[]> poses, float margin = 0.06f)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var P in poses)
            foreach (var p in P)
            {
                var c = ToCam(p);
                minX = MathF.Min(minX, c.X); maxX = MathF.Max(maxX, c.X);
                minY = MathF.Min(minY, c.Y); maxY = MathF.Max(maxY, c.Y);
            }
        float ext = MathF.Max(maxX - minX, maxY - minY);
        Scale = Size * (1 - 2 * margin) / ext;
        Center = new((minX + maxX) / 2, (minY + maxY) / 2);
    }
    public sealed record Mesh(Model M, Vector3[] P, Vector3[] N);

    public Image Render(IReadOnlyList<Mesh> meshes)
    {
        int W = Size * SS;
        var color = new float[W * W * 4];
        var depth = new float[W * W];
        Array.Fill(depth, float.NegativeInfinity);
        for (int pass = 0; pass < 2; pass++) // 0 = opaque/alpha-test, 1 = additive (depth test, no write)
            foreach (var mesh in meshes)
                Draw(mesh, pass == 1, W, color, depth);
        return Resolve(W, color);
    }

    void Draw(Mesh mesh, bool additivePass, int W, float[] color, float[] depth)
    {
        var (m, P, N) = (mesh.M, mesh.P, mesh.N);
        int nv = P.Length;
        var sx = new float[nv]; var sy = new float[nv]; var sz = new float[nv]; var cn = new Vector3[nv];
        float s = Scale * SS;
        for (int i = 0; i < nv; i++)
        {
            var c = ToCam(P[i]);
            sx[i] = (c.X - Center.X) * s + W / 2f;
            sy[i] = W / 2f - (c.Y - Center.Y) * s;
            sz[i] = c.Z;
            cn[i] = ToCam(N[i]);
        }
        foreach (var part in m.Parts)
        {
            if (part.Additive != additivePass) continue;
            var tex = part.Texture;
            for (int t = part.First; t + 2 < part.First + part.Count; t += 3)
            {
                int i0 = m.Indices[t], i1 = m.Indices[t + 1], i2 = m.Indices[t + 2];
                float x0 = sx[i0], y0 = sy[i0], x1 = sx[i1], y1 = sy[i1], x2 = sx[i2], y2 = sy[i2];
                float area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (MathF.Abs(area) < 1e-8f) continue;
                int bx0 = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
                int bx1 = Math.Min(W - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
                int by0 = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
                int by1 = Math.Min(W - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
                var uv0 = m.Vertices[i0].Uv; var uv1 = m.Vertices[i1].Uv; var uv2 = m.Vertices[i2].Uv;
                float inv = 1 / area;
                for (int y = by0; y <= by1; y++)
                    for (int x = bx0; x <= bx1; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float w0 = ((x1 - px) * (y2 - py) - (x2 - px) * (y1 - py)) * inv;
                        float w1 = ((x2 - px) * (y0 - py) - (x0 - px) * (y2 - py)) * inv;
                        float w2 = 1 - w0 - w1;
                        if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                        float z = w0 * sz[i0] + w1 * sz[i1] + w2 * sz[i2];
                        int pi = y * W + x;
                        if (z <= depth[pi]) continue;
                        Vector4 albedo = new(0.7f, 0.7f, 0.7f, 1);
                        if (tex != null) albedo = Sample(tex, uv0 * w0 + uv1 * w1 + uv2 * w2);
                        if (additivePass)
                        {
                            float a0 = color[pi * 4 + 3];
                            var add = new Vector3(albedo.X, albedo.Y, albedo.Z) * albedo.W;
                            if (a0 <= 0) { color[pi * 4] = add.X; color[pi * 4 + 1] = add.Y; color[pi * 4 + 2] = add.Z; color[pi * 4 + 3] = Math.Min(1, MathF.Max(add.X, MathF.Max(add.Y, add.Z))); }
                            else { color[pi * 4] += add.X; color[pi * 4 + 1] += add.Y; color[pi * 4 + 2] += add.Z; }
                            continue;
                        }
                        if (part.AlphaTest && albedo.W < 0.5f) continue;
                        float l = 1;
                        if (!part.Unlit)
                        {
                            var n = Vector3.Normalize(cn[i0] * w0 + cn[i1] * w1 + cn[i2] * w2);
                            if (n.Z < 0) n = -n; // two-sided lighting
                            float lam = MathF.Max(0, Vector3.Dot(n, LightDir));
                            float rim = MathF.Pow(1 - MathF.Max(0, n.Z), 3) * 0.25f;
                            l = Exposure * (0.55f + 0.95f * lam + rim);
                        }
                        depth[pi] = z;
                        color[pi * 4] = albedo.X * l; color[pi * 4 + 1] = albedo.Y * l; color[pi * 4 + 2] = albedo.Z * l; color[pi * 4 + 3] = 1;
                    }
            }
        }
    }

    Image Resolve(int W, float[] color)
    {
        // box downsample
        var img = new Image(Size, Size);
        float k = 1f / (SS * SS);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int j = 0; j < SS; j++)
                    for (int i = 0; i < SS; i++)
                    {
                        int pi = ((y * SS + j) * W + x * SS + i) * 4;
                        r += color[pi]; g += color[pi + 1]; b += color[pi + 2]; a += color[pi + 3];
                    }
                int o = (y * Size + x) * 4;
                if (a > 0) { r /= a; g /= a; b /= a; } // un-premultiply (color stored only where covered)
                img.Px[o] = To8(r); img.Px[o + 1] = To8(g); img.Px[o + 2] = To8(b); img.Px[o + 3] = To8(a * k);
            }
        return img;
    }

    static byte To8(float v) => (byte)Math.Clamp((int)(v * 255 + 0.5f), 0, 255);

    static Vector4 Sample(Image t, Vector2 uv)
    {
        float u = uv.X - MathF.Floor(uv.X), v = uv.Y - MathF.Floor(uv.Y);
        float fx = u * t.W - 0.5f, fy = v * t.H - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float ax = fx - x0, ay = fy - y0;
        Vector4 c00 = Px(t, x0, y0), c10 = Px(t, x0 + 1, y0), c01 = Px(t, x0, y0 + 1), c11 = Px(t, x0 + 1, y0 + 1);
        return Vector4.Lerp(Vector4.Lerp(c00, c10, ax), Vector4.Lerp(c01, c11, ax), ay);
    }

    static Vector4 Px(Image t, int x, int y)
    {
        x = ((x % t.W) + t.W) % t.W; y = ((y % t.H) + t.H) % t.H;
        int o = (y * t.W + x) * 4;
        return new Vector4(t.Px[o], t.Px[o + 1], t.Px[o + 2], t.Px[o + 3]) / 255f;
    }
}
