using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.Mirage;

/// <summary>
/// The Mirage's region, FaridunRules op 0: the captive's point and a bit mask over the area's half-tile grid
/// ((2·tiles wide + 1) × (2·tiles high + 1) points, 11.5 cells apart, LSB first by rows, as an LZ4 block). The client draws
/// the djinn at the point and the region's golden border; in a Mirage (map_is_djinn_recreated_area) it also shades and
/// blocks the ground outside. 3.30 sends one mask on the map and in its Mirage, about a fifth of the grid: whole rooms
/// around the captive, with the map's strongboxes and essences. Here: the points nearest the captive by walking distance,
/// up to a share of the walkable ones, grown by one point with closed holes filled, then joined to each strongbox and
/// essence monolith of the instance.
/// </summary>
static class MirageRegion
{
    const int Tile = 23;
    /// <summary>The share of the walkable points the region takes, and the least it takes.</summary>
    const double Share = 0.4;
    const int Least = 400;

    public sealed class Region
    {
        public required int W, H;
        public required (int X, int Y) Point;
        /// <summary>The points in the region.</summary>
        public required bool[] In;
        /// <summary>Walkable (some ground near the point's cell).</summary>
        public required bool[] Open;
        /// <summary>Walking distance from the captive's point (ortho 2, diagonal 3), or -1 out of reach.</summary>
        public required int[] Dist;
        /// <summary>An Empowered Mirage: every point the captive's point reaches, and no ground closed.</summary>
        public bool Whole;
        public bool Joined;
        public byte[]? Payload;
        /// <summary>The grid cells the client closes in a Mirage (<see cref="Closing"/>), once joined; by rows.</summary>
        public bool[]? Closed;
    }

    static readonly ConditionalWeakTable<InstanceState, Region> Regions = new();

    static int Cell(int i) => i * Tile / 2;

    public static bool Inside(Region region, (int X, int Y) at)
    {
        int i = (int)Math.Round(at.X * 2.0 / Tile), j = (int)Math.Round(at.Y * 2.0 / Tile);
        return (uint)i < (uint)region.W && (uint)j < (uint)region.H && region.In[j * region.W + i];
    }

    /// <summary>The instance's region around the captive's point, made once (null without a walk map).</summary>
    public static Region? Of(Player player, InstanceState instance, (int X, int Y) point)
    {
        lock (Regions)
        {
            if (Regions.TryGetValue(instance, out var made)) return made;
            var layout = player.Layout.Walkable?.Target is Confinement confined ? confined.Raw : player.Layout;
            bool whole = MirageMaps.Empowered(instance.KeptAreaStats ?? (player.Instance == instance ? AreaLeagueStats(player) : null));
            if (Build(layout, point, whole) is not { } region) return null;
            Regions.Add(instance, region);
            return region;
        }
    }

    static Region? Build(AreaLayout layout, (int X, int Y) point, bool whole)
    {
        if (layout.Walkable is not { } walkable || layout.GridW <= 0 || layout.GridH <= 0
            || layout.GridW % Tile != 0 || layout.GridH % Tile != 0) return null;
        int w = 2 * (layout.GridW / Tile) + 1, h = 2 * (layout.GridH / Tile) + 1;
        var open = new bool[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int x = Cell(i), y = Cell(j);
                for (int dy = -4; dy <= 4 && !open[j * w + i]; dy += 4)
                    for (int dx = -4; dx <= 4; dx += 4)
                    {
                        int sx = x + dx, sy = y + dy;
                        if (sx >= 0 && sy >= 0 && sx < layout.GridW && sy < layout.GridH && walkable(sx, sy))
                        {
                            open[j * w + i] = true;
                            break;
                        }
                    }
            }
        int start = Nearest(open, w, h, point);
        if (start < 0) return null;

        // Walking distance over the open points (a diagonal step only where both sides are open).
        var dist = new int[w * h];
        Array.Fill(dist, -1);
        var order = new List<int>();
        var queue = new PriorityQueue<int, int>();
        var best = new int[w * h];
        Array.Fill(best, int.MaxValue);
        best[start] = 0;
        queue.Enqueue(start, 0);
        while (queue.TryDequeue(out int c, out int d))
        {
            if (dist[c] >= 0 || d != best[c]) continue;
            dist[c] = d;
            order.Add(c);
            int ci = c % w, cj = c / w;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    if (di == 0 && dj == 0) continue;
                    int ni = ci + di, nj = cj + dj;
                    if ((uint)ni >= (uint)w || (uint)nj >= (uint)h) continue;
                    int n = nj * w + ni;
                    if (!open[n] || dist[n] >= 0) continue;
                    if (di != 0 && dj != 0 && (!open[cj * w + ni] || !open[nj * w + ci])) continue;
                    int nd = d + (di != 0 && dj != 0 ? 3 : 2);
                    if (nd >= best[n]) continue;
                    best[n] = nd;
                    queue.Enqueue(n, nd);
                }
        }

        int budget = whole ? order.Count : Math.Min(order.Count, Math.Max(Least, (int)(order.Count * Share)));
        var inside = new bool[w * h];
        int last = -1;
        for (int k = 0; k < order.Count; k++)
        {
            int c = order[k];
            if (k >= budget && dist[c] != last) break;
            inside[c] = true;
            last = dist[c];
        }
        var region = new Region { W = w, H = h, Point = point, In = Grow(inside, w, h), Open = open, Dist = dist, Whole = whole };
        Fill(region.In, w, h);
        return region;
    }

    /// <summary>The open point nearest the wanted cell (a ring search), or -1.</summary>
    static int Nearest(bool[] open, int w, int h, (int X, int Y) at)
    {
        int ci = (int)Math.Round(at.X * 2.0 / Tile), cj = (int)Math.Round(at.Y * 2.0 / Tile);
        for (int r = 0; r <= 8; r++)
        {
            int found = -1;
            long bestD = long.MaxValue;
            for (int j = cj - r; j <= cj + r; j++)
                for (int i = ci - r; i <= ci + r; i++)
                {
                    if (Math.Max(Math.Abs(i - ci), Math.Abs(j - cj)) != r || (uint)i >= (uint)w || (uint)j >= (uint)h) continue;
                    if (!open[j * w + i]) continue;
                    long dx = Cell(i) - at.X, dy = Cell(j) - at.Y, d = dx * dx + dy * dy;
                    if (d < bestD) (bestD, found) = (d, j * w + i);
                }
            if (found >= 0) return found;
        }
        return -1;
    }

    /// <summary>The points and their 8 neighbours.</summary>
    static bool[] Grow(bool[] set, int w, int h)
    {
        var grown = (bool[])set.Clone();
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                if (!set[j * w + i]) continue;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ni = i + di, nj = j + dj;
                        if ((uint)ni < (uint)w && (uint)nj < (uint)h) grown[nj * w + ni] = true;
                    }
            }
        return grown;
    }

    /// <summary>Fills the holes the region closes in (points outside it that the grid's edge cannot reach).</summary>
    static void Fill(bool[] set, int w, int h)
    {
        var outside = new bool[w * h];
        var stack = new Stack<int>();
        for (int i = 0; i < w; i++) { Seed(i, 0); Seed(i, h - 1); }
        for (int j = 0; j < h; j++) { Seed(0, j); Seed(w - 1, j); }
        while (stack.TryPop(out int c))
        {
            int ci = c % w, cj = c / w;
            if (ci > 0) Seed(ci - 1, cj);
            if (ci < w - 1) Seed(ci + 1, cj);
            if (cj > 0) Seed(ci, cj - 1);
            if (cj < h - 1) Seed(ci, cj + 1);
        }
        for (int c = 0; c < set.Length; c++)
            if (!outside[c]) set[c] = true;

        void Seed(int i, int j)
        {
            int c = j * w + i;
            if (set[c] || outside[c]) return;
            outside[c] = true;
            stack.Push(c);
        }
    }

    /// <summary>Joins each point to the region: the walk to it from the region's edge, and the points around it.</summary>
    static void Join(Region region, IEnumerable<(int X, int Y)> points)
    {
        int w = region.W, h = region.H;
        bool changed = false;
        foreach (var at in points)
        {
            if (Inside(region, at) && Surrounded(region, at)) continue;
            int target = Nearest(region.Open, w, h, at);
            var path = new bool[w * h];
            if (target >= 0 && !region.In[target])
            {
                // Breadth first from every point in the region, over the open points, to the target.
                var from = new int[w * h];
                Array.Fill(from, -2);
                var queue = new Queue<int>();
                for (int c = 0; c < w * h; c++)
                    if (region.In[c]) { from[c] = -1; queue.Enqueue(c); }
                while (queue.TryDequeue(out int c) && c != target)
                {
                    int ci = c % w, cj = c / w;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ni = ci + di, nj = cj + dj;
                            if ((di == 0 && dj == 0) || (uint)ni >= (uint)w || (uint)nj >= (uint)h) continue;
                            int n = nj * w + ni;
                            if (from[n] != -2 || !region.Open[n]) continue;
                            from[n] = c;
                            queue.Enqueue(n);
                        }
                }
                if (from[target] != -2)
                    for (int c = target; c >= 0 && !region.In[c]; c = from[c]) path[c] = true;
            }
            int ti = (int)Math.Round(at.X * 2.0 / Tile), tj = (int)Math.Round(at.Y * 2.0 / Tile);
            for (int dj = -2; dj <= 2; dj++)
                for (int di = -2; di <= 2; di++)
                {
                    int ni = ti + di, nj = tj + dj;
                    if ((uint)ni < (uint)w && (uint)nj < (uint)h) path[nj * w + ni] = true;
                }
            var grown = Grow(path, w, h);
            for (int c = 0; c < grown.Length; c++)
                if (grown[c]) region.In[c] = true;
            changed = true;
        }
        if (changed) Fill(region.In, w, h);
    }

    static bool Surrounded(Region region, (int X, int Y) at)
    {
        int ti = (int)Math.Round(at.X * 2.0 / Tile), tj = (int)Math.Round(at.Y * 2.0 / Tile);
        for (int dj = -1; dj <= 1; dj++)
            for (int di = -1; di <= 1; di++)
            {
                int ni = ti + di, nj = tj + dj;
                if ((uint)ni >= (uint)region.W || (uint)nj >= (uint)region.H || !region.In[nj * region.W + ni]) return false;
            }
        return true;
    }

    /// <summary>
    /// Where the instance's league encounters stand, as their modules keep them (grid cells), each with up to its share of
    /// points: every strongbox and essence (3.30 joins them all), the first few of the others. The ones a Mirage leaves
    /// out are not here: the Delirium mirror stands at the map's start and Beyond comes on kills; side areas are refused
    /// (<see cref="MirageRealm.Refusal"/>).
    /// </summary>
    static readonly (string Key, int Most)[] EncounterKeys =
    [
        ("Ambush/boxes", 64), ("Essence/monoliths", 64), ("Legion", 3), ("Breach.Encounter", 3), ("Abyss.Pits", 16),
        ("Incursion.encounter.v1", 2), ("Betrayal.encounter.v1", 3), ("Bestiary/Altar", 1), ("Bestiary/Mission", 1),
        ("Ultimatum/Trial", 1), ("HeistCache.Boxes", 3), ("Harbinger/encounters", 3), ("Torment/spirits", 3),
        ("Mercenary.Encounter", 1), ("Deepwater/encounters", 2), ("Expedition.encounter.v1", 1), ("Blight", 1),
        ("Ritual/altars", 4),
    ];

    static IEnumerable<(string Key, (int X, int Y) At)> Encounters(InstanceState instance)
    {
        foreach (var (key, most) in EncounterKeys)
        {
            if (instance.ContentState.GetValueOrDefault(key) is not { Length: > 0 } saved) continue;
            var found = new List<(int X, int Y)>();
            if (saved[0] is '[' or '{')
                try
                {
                    using var json = JsonDocument.Parse(saved);
                    Points(json.RootElement, found, 0);
                }
                catch (JsonException) { }
            else
                // Heist caches: "id,x,y,level,stage;…".
                foreach (string box in saved.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    if (box.Split(',') is { Length: >= 3 } parts && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int y))
                        found.Add((x, y));
            foreach (var at in found.Where(p => p.X > 0 && p.Y > 0).Distinct().Take(most)) yield return (key, at);
        }
    }

    /// <summary>The points in a module's saved state: each object with X and Y (or a tuple's Item1 and Item2), not
    /// looking inside it (a breach's chests), found in arrays and objects a few levels down.</summary>
    static void Points(JsonElement e, List<(int X, int Y)> found, int depth)
    {
        if (depth > 3) return;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in e.EnumerateArray()) Points(item, found, depth + 1);
            return;
        }
        if (e.ValueKind != JsonValueKind.Object) return;
        foreach (var (xName, yName) in new[] { ("X", "Y"), ("Item1", "Item2") })
            if (e.TryGetProperty(xName, out var x) && e.TryGetProperty(yName, out var y)
                && x.ValueKind == JsonValueKind.Number && y.ValueKind == JsonValueKind.Number
                && x.TryGetInt32(out int xv) && y.TryGetInt32(out int yv))
            {
                found.Add((xv, yv));
                return;
            }
        foreach (var property in e.EnumerateObject())
            if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Points(property.Value, found, depth + 1);
    }

    /// <summary>
    /// The sub-areas a league module builds inside the map's grid and reaches through a transition, not on foot: a Hive
    /// Fortress (Breach.Fortress). Each is put whole in the region, so the client does not close it off; its entrance on
    /// the map side (the stalk) is returned as a point to join.
    /// </summary>
    static List<(int X, int Y)> SubAreas(InstanceState instance, Region region)
    {
        var entrances = new List<(int X, int Y)>();
        if (instance.ContentState.GetValueOrDefault("Breach.Fortress") is not { Length: > 0 } saved) return entrances;
        try
        {
            using var json = JsonDocument.Parse(saved);
            var fortress = json.RootElement;
            int Get(string name) =>
                fortress.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
            if (fortress.TryGetProperty("WholeArea", out var whole) && whole.ValueKind == JsonValueKind.True) return entrances;
            int i0 = Math.Max(0, Get("SubX0") * 2 / Tile), j0 = Math.Max(0, Get("SubY0") * 2 / Tile);
            int i1 = Math.Min(region.W - 1, (Get("SubX1") * 2 + Tile - 1) / Tile);
            int j1 = Math.Min(region.H - 1, (Get("SubY1") * 2 + Tile - 1) / Tile);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    region.In[j * region.W + i] = true;
            if (Get("StalkX") > 0 && Get("StalkY") > 0) entrances.Add((Get("StalkX"), Get("StalkY")));
        }
        catch (JsonException) { }
        return entrances;
    }

    /// <summary>The op 0 message for the instance: its region joined to the encounters it holds now (once).</summary>
    public static byte[]? Message(Player player, InstanceState instance, (int X, int Y) point, IEnumerable<(int X, int Y)> also)
    {
        if (Of(player, instance, point) is not { } region) return null;
        lock (region)
        {
            if (!region.Joined)
            {
                var encounters = Encounters(instance).ToList();
                var entrances = SubAreas(instance, region);
                var points = encounters.Select(e => e.At).Concat(entrances).Concat(also).ToList();
                Join(region, points);
                region.Joined = true;
                int count = region.In.Count(b => b);
                string kinds = string.Join(", ", encounters.GroupBy(e => e.Key).Select(g => $"{g.Key} {g.Count()}"));
                MirageMod.Log($"{CharacterName(player)}: the {(region.Whole ? "Empowered " : "")}Mirage's region in {player.Layout.Id} around ({point.X}, {point.Y}): "
                    + $"{count} of {region.W}×{region.H} points ({count * 100 / region.In.Length}%), {points.Count} point(s) joined"
                    + (kinds.Length > 0 ? $" ({kinds})" : ""));
            }
            if (region.Payload is null)
            {
                var bits = new byte[(region.W * region.H + 7) / 8];
                for (int c = 0; c < region.In.Length; c++)
                    if (region.In[c]) bits[c >> 3] |= (byte)(1 << (c & 7));
                var packed = InstanceShop.CompressLz4RawBlock(bits);
                if (packed.Length > ushort.MaxValue) return null;
                var payload = new byte[1 + 4 + 4 + 2 + packed.Length];
                payload[0] = MirageData.OpRegion;
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(1), point.X);
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(5), point.Y);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(9), (ushort)packed.Length);
                packed.CopyTo(payload, 11);
                region.Payload = payload;
            }
            return InstanceRulesets.Data(MirageData.RulesetRow, region.Payload);
        }
    }

    /// <summary>
    /// Spots well inside the region, on ground that holds an object: the first far along the walk from the captive (the
    /// chain), the rest spread out and away from the arrival.
    /// </summary>
    public static List<(int X, int Y)> Spots(Player player, Region region, int count, Random rng)
    {
        var layout = player.Layout;
        int w = region.W, h = region.H;
        var core = new List<int>();
        for (int j = 1; j < h - 1; j++)
            for (int i = 1; i < w - 1; i++)
            {
                int c = j * w + i;
                if (!region.Open[c] || region.Dist[c] < 0 || !Surrounded(region, (Cell(i), Cell(j)))) continue;
                if (!layout.WalkableFor(Cell(i), Cell(j), 3)) continue;
                core.Add(c);
            }
        var spots = new List<(int X, int Y)>();
        if (count <= 0 || core.Count == 0) return spots;
        int far = core.Max(c => region.Dist[c]);
        var chain = core.Where(c => region.Dist[c] >= far * 6 / 10).ToList();
        int pick = chain[rng.Next(chain.Count)];
        spots.Add((Cell(pick % w), Cell(pick / w)));
        var rest = core.OrderBy(_ => rng.Next()).ToList();
        for (double spacing = 70; spots.Count < count && spacing >= 12; spacing *= 0.75)
            foreach (int c in rest)
            {
                if (spots.Count >= count) break;
                (int X, int Y) at = (Cell(c % w), Cell(c / w));
                if (MirageObjects.Distance(at, region.Point) < Math.Max(40, spacing)) continue;
                if (spots.Any(s => MirageObjects.Distance(s, at) < spacing)) continue;
                spots.Add(at);
            }
        return spots;
    }

    /// <summary>
    /// The cells the client closes in a Mirage once op 0 arrives (map_is_djinn_recreated_area set, map_is_overrun_by_faridun
    /// not; client 0x141eb0470 "Blocking terrain outside mirage area"): a field over the mask's points, 5 − the distance to
    /// the nearest point in the region (8 neighbours, diagonals √2; 0x141eafc90), blurred twice by a 3×3 box over the
    /// inner points (0x141fb7a40), read bilinearly at every cell (0x141fb7cd0, points past the field's end read 0); a cell
    /// under 3 has both walk layers cleared. The client then walks only inside, so the server's walk must as well: a
    /// lockstep client follows the server's path, and through the border without this. Null when the region is empty.
    /// </summary>
    static bool[]? Closing(Region region, int gridW, int gridH)
    {
        int w = region.W, h = region.H, n = w * h;
        var dist = new float[n];
        Array.Fill(dist, float.PositiveInfinity);
        var queue = new PriorityQueue<int, float>();
        for (int c = 0; c < n; c++)
            if (region.In[c]) { dist[c] = 0f; queue.Enqueue(c, 0f); }
        if (queue.Count == 0) return null;
        const float Diagonal = 1.4142135f;
        while (queue.TryDequeue(out int c, out float d))
        {
            if (d > dist[c]) continue;
            int ci = c % w, cj = c / w;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int ni = ci + di, nj = cj + dj;
                    if ((di == 0 && dj == 0) || (uint)ni >= (uint)w || (uint)nj >= (uint)h) continue;
                    float nd = d + (di != 0 && dj != 0 ? Diagonal : 1f);
                    int m = nj * w + ni;
                    if (nd >= dist[m]) continue;
                    dist[m] = nd;
                    queue.Enqueue(m, nd);
                }
        }
        var field = new float[n];
        for (int c = 0; c < n; c++) field[c] = 5f - dist[c];
        for (int pass = 0; pass < 2; pass++)
        {
            var old = (float[])field.Clone();
            for (int j = 1; j < h - 1; j++)
                for (int i = 1; i < w - 1; i++)
                {
                    float sum = 0f;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                            sum += old[(j + dj) * w + i + di];
                    field[j * w + i] = sum / 9f;
                }
        }
        float At(int c) => (uint)c < (uint)n ? field[c] : 0f;
        var closed = new bool[gridW * gridH];
        for (int y = 0; y < gridH; y++)
        {
            int j = y * 2 / Tile;
            float ty = (y - Cell(j)) / (Tile / 2f);
            for (int x = 0; x < gridW; x++)
            {
                int i = x * 2 / Tile;
                float tx = (x - Cell(i)) / (Tile / 2f);
                int c = j * w + i;
                float top = At(c) + (At(c + 1) - At(c)) * tx, bottom = At(c + w) + (At(c + w + 1) - At(c + w)) * tx;
                closed[y * gridW + x] = top + (bottom - top) * ty < 3f;
            }
        }
        return closed;
    }

    /// <summary>The player's walk (and the projectile and ground lines it reads) confined to what the client leaves open in
    /// a Mirage (<see cref="Closing"/>), from the region sent to it. Once per arrival, before the player moves.</summary>
    public static void Confine(Player player, InstanceState instance)
    {
        var layout = player.Layout;
        if (layout.Walkable is null || layout.Walkable.Target is Confinement) return;
        Region? region;
        lock (Regions) Regions.TryGetValue(instance, out region);
        // An Empowered Mirage: the client closes nothing (map_is_overrun_by_faridun), so neither does the walk.
        if (region is null || region.Whole) return;
        bool[]? closed;
        lock (region)
        {
            if (!region.Joined) return;
            closed = region.Closed ??= Closing(region, layout.GridW, layout.GridH);
        }
        if (closed is null || closed.Length != layout.GridW * layout.GridH) return;
        var confined = new Confinement(layout, closed);
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            var at = player.Walk.Position(now);
            if (confined.Closed(at.X, at.Y))
            {
                MirageMod.Log($"{CharacterName(player)}: stands at ({at.X}, {at.Y}) outside the Mirage's region; the walk is left open");
                return;
            }
            player.Use(confined.Layout);
            if (player.Walk.Position(now) != at) player.Walk.Place(at.X, at.Y, now);
        }
        MirageMod.Log($"{CharacterName(player)}: the walk in {layout.Id} kept inside the Mirage's border "
            + $"({closed.Count(b => b) * 100 / closed.Length}% of the cells closed)");
    }

    /// <summary>A layout's walk, ground, projectile and clearance lines with the closed cells shut.</summary>
    sealed class Confinement
    {
        readonly int _w, _h;
        readonly bool[] _closed;
        readonly Func<int, int, bool> _walk;
        readonly Func<int, int, int, bool>? _clearance;
        readonly Func<int, int, int>? _ground, _sight;

        public Confinement(AreaLayout raw, bool[] closed)
        {
            (_w, _h, _closed, _walk, _clearance, _ground, _sight) = (raw.GridW, raw.GridH, closed, raw.Walkable!, raw.Clearance, raw.Ground, raw.Sight);
            Raw = raw;
            Layout = raw with
            {
                Walkable = Walkable,
                Clearance = _clearance is null ? null : Clearance,
                Ground = _ground is null ? null : Ground,
                Sight = _sight is null ? null : Sight,
            };
        }

        public AreaLayout Layout { get; }
        public AreaLayout Raw { get; }
        public bool Closed(int x, int y) => (uint)x < (uint)_w && (uint)y < (uint)_h && _closed[y * _w + x];
        bool Walkable(int x, int y) => !Closed(x, y) && _walk(x, y);
        bool Clearance(int x, int y, int size) => !Closed(x, y) && _clearance!(x, y, size);
        int Ground(int x, int y) => Closed(x, y) ? 0 : _ground!(x, y);
        int Sight(int x, int y) => Closed(x, y) ? 0 : _sight!(x, y);
    }

    /// <summary>Unwraps every live player's confined layout on its area frame and drops cached regions on unload.</summary>
    public static void Clear()
    {
        foreach (var instance in global::Program.Instances.Snapshot())
        {
            var world = instance.World.Frames.Area;
            void UnconfineAll()
            {
                var players = instance.InGamePlayers();
                if (world is not null) players = players.Concat(instance.World.Frames.Players());
                foreach (var player in players.Distinct())
                {
                    if (player.Closed || player.Layout.Walkable?.Target is not Confinement confined) continue;
                    try
                    {
                        using (ProjectileMutation(player))
                        {
                            double now = ProjectileWorldTime(player);
                            var at = player.Walk.Position(now);
                            player.Use(confined.Raw);
                            if (player.Walk.Position(now) != at) player.Walk.Place(at.X, at.Y, now);
                        }
                    }
                    catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
                }
            }
            if (world is not null && world.Driven && !world.Owned) world.Defer(_ => UnconfineAll());
            else UnconfineAll();
        }
        lock (Regions) Regions.Clear();
    }
}
