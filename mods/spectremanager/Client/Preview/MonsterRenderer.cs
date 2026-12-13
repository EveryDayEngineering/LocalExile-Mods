using System.Numerics;

namespace LocalExile.Mods.SpectreManager.Client.Preview;

/// <summary>Renders a monster's idle loop from its .ao file: a few seconds of CPU work, no game state touched.</summary>
public static class MonsterRenderer
{
    public static List<Image> Render(GameFiles gfs, string ao, int size, int frames, List<string> log, CancellationToken stop = default)
    {
        var r = new Renderer { AzimuthDeg = 215, ElevationDeg = 38, Mirror = true, Size = size }; // PoE space is left-handed
        r.SetupCamera();
        var m = Model.Load(gfs, ao);
        log.AddRange(m.Log);
        AstClip? clip = null;
        Animator? anim = null;
        if (m.Skeleton != null)
        {
            anim = new Animator(m.Skeleton);
            clip = PickIdle(m.Skeleton.Clips, WeaponHint(m));
            if (clip != null) m.Skeleton.LoadTracks(clip);
            log.Add($"clip '{clip?.Name}' of {m.Skeleton.Clips.Count}");
        }
        int n = clip == null ? 1 : frames;
        var poses = new List<List<Renderer.Mesh>>();
        var inst = new Instance(m, anim, log, clip?.Name);
        for (int f = 0; f < n; f++)
        {
            stop.ThrowIfCancellationRequested();
            var list = new List<Renderer.Mesh>();
            inst.Pose(clip, clip == null ? 0 : clip.Duration * f / n, Matrix4x4.Identity, list); // [0, duration): frame n == frame 0
            poses.Add(list);
        }
        r.Frame(poses.SelectMany(p => p.Select(x => x.P)));
        return [.. poses.Select(pose => { stop.ThrowIfCancellationRequested(); return r.Render(pose); })];
    }

    /// <summary>A model plus its attached objects (AttachedAnimatedObject), each posed at a parent bone/socket.</summary>
    sealed class Instance
    {
        readonly Model _m; readonly Animator? _anim;
        readonly List<(Instance Child, int Bone, Matrix4x4 Offset)> _children = [];
        readonly AstClip? _ownClip; // children: own clip, chosen once

        public Instance(Model m, Animator? anim, List<string> log, string? parentClip, AstClip? ownClip = null)
        {
            _m = m; _anim = anim; _ownClip = ownClip;
            foreach (var (sock, child) in m.Attached)
            {
                int bone = -1; var off = Matrix4x4.Identity;
                if (anim != null)
                {
                    bone = anim.BoneIndex(sock);
                    if (bone < 0 && m.Files.Sockets.TryGetValue(sock, out var sd))
                    {
                        bone = anim.BoneIndex(sd.Parent); off = Matrix4x4.CreateTranslation(sd.T);
                    }
                }
                if (bone < 0) log.Add($"  ! attachment socket '{sock}' not found; placed at origin");
                Animator? ca = child.Skeleton != null ? new Animator(child.Skeleton) : null;
                AstClip? cc = null;
                if (child.Skeleton != null)
                {
                    var clips = child.Skeleton.Clips;
                    cc = clips.FirstOrDefault(c => c.Name.Equals(parentClip, StringComparison.OrdinalIgnoreCase))
                         ?? clips.FirstOrDefault(c => c.Name.Equals(child.Files.DefaultAnimation, StringComparison.OrdinalIgnoreCase))
                         ?? PickIdle(clips, null, allowAny: false); // e.g. weapons: only Fire/attack clips -> bind pose
                    if (cc != null) child.Skeleton.LoadTracks(cc);
                    log.Add($"  attachment @{sock} (bone {bone}): {child.Skeleton.Clips.Count} clips [{string.Join(",", clips.Take(12).Select(c => c.Name))}] -> '{cc?.Name}' dur {cc?.Duration}");
                }
                _children.Add((new Instance(child, ca, log, parentClip, cc), bone, off));
            }
        }

        public void Pose(AstClip? clip, float t, Matrix4x4 root, List<Renderer.Mesh> outList)
        {
            Matrix4x4[]? skin = null;
            if (_anim != null) skin = _anim.Sample(clip, t);
            var (P, N) = Renderer.Skin(_m, skin);
            if (!root.IsIdentity)
                for (int i = 0; i < P.Length; i++) { P[i] = Vector3.Transform(P[i], root); N[i] = Vector3.Normalize(Vector3.TransformNormal(N[i], root)); }
            outList.Add(new Renderer.Mesh(_m, P, N));
            foreach (var (child, bone, off) in _children)
            {
                var xf = bone >= 0 && _anim != null ? off * _anim.World[bone] * root : root;
                // time-stretch the child clip onto the parent loop so the whole card loops seamlessly
                float ct = child._ownClip is { } cc && cc.Duration > 0 ? (clip is { Duration: > 0 } ? t / clip.Duration * cc.Duration : 0) : 0;
                child.Pose(child._ownClip, ct, xf, outList);
            }
        }
    }

    /// <summary>Player-rig monsters have idle_&lt;weapon&gt; clips; derive the suffix from attached weapon .ao paths.</summary>
    static string? WeaponHint(Model m)
    {
        var w = m.Files.Attachments.Where(a => a.Socket.Contains("Weapon", StringComparison.OrdinalIgnoreCase)).Select(a => a.Ao).ToList();
        if (w.Count == 0) return "unarmed";
        string a0 = w[0];
        (string key, string hint)[] map = [("/Bows/", "bow"), ("TwoHandSwords", "2hsword"), ("OneHandSwords", "sword"), ("Staves", "staff"), ("Staff", "staff"),
            ("Wands", "wand"), ("Claws", "claw"), ("Daggers", "dagger"), ("TwoHandMaces", "maul"), ("TwoHandAxes", "2hsword"), ("Shields", "shield")];
        string? h = map.FirstOrDefault(x => a0.Contains(x.key, StringComparison.OrdinalIgnoreCase)).hint;
        if (h != null && w.Count > 1 && map.FirstOrDefault(x => w[1].Contains(x.key, StringComparison.OrdinalIgnoreCase)).hint is { } h2) h += "_" + h2;
        return h;
    }

    static AstClip? PickIdle(List<AstClip> clips, string? weapon = null, bool allowAny = true)
    {
        if (weapon != null && clips.FirstOrDefault(c => c.Name.Equals("idle_" + weapon, StringComparison.OrdinalIgnoreCase)) is { } wc) return wc;
        string[] prefs = ["idle", "idle_01", "idle01", "idle1"];
        foreach (var p in prefs)
            if (clips.FirstOrDefault(c => c.Name.Equals(p, StringComparison.OrdinalIgnoreCase)) is { } c) return c;
        return clips.Where(c => c.Name.Contains("idle", StringComparison.OrdinalIgnoreCase)
                                && !c.Name.Contains("combat", StringComparison.OrdinalIgnoreCase)
                                && !c.Name.Contains("_to_", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => c.Name.Length).FirstOrDefault()
               ?? clips.FirstOrDefault(c => c.Name.Contains("idle", StringComparison.OrdinalIgnoreCase))
               ?? (allowAny ? clips.FirstOrDefault() : null);
    }

}
