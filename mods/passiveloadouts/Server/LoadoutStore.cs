using System.Text;
using System.Text.Json;

/// <summary>A jewel saved in a passive tree socket (<c>PassiveJewels1</c> cell 0..56) as raw <see cref="CharacterSaves.SavedItem"/> JSON.</summary>
sealed record SavedJewel(byte Slot, string ItemJson);

/// <summary>An equipped item saved in an equipment or flask row as raw <see cref="CharacterSaves.SavedItem"/> JSON.</summary>
sealed record SavedGear(byte Row, byte X, byte Y, string ItemJson);

/// <summary>One saved passive tree: the ordinary nodes with their mastery effects, ascendancy and descendancy nodes
/// with the choice they were allocated under, plus any socketed tree jewels, cluster passives, and equipped gear.</summary>
sealed class Loadout
{
    public string Name = "";
    public List<ushort> Passives = [];
    public Dictionary<ushort, ushort> Masteries = [];
    /// <summary>"Family/Id" of the ascendancy the nodes belong to; empty with none chosen.</summary>
    public string Ascendancy = "";
    public List<ushort> AscendancyNodes = [];
    public byte DescendancyRow;
    public List<ushort> DescendancyNodes = [];
    public List<ushort> ClusterPassives = [];
    public List<SavedJewel> Jewels = [];
    public List<SavedGear> Gear = [];
    public Dictionary<int, string> SkillBar = [];
    public ushort? AttackInPlaceSlots;
    public ushort? SkillBarMask52;
    public Dictionary<string, string> SkillBarMeta = [];

    public int Count => Passives.Count + AscendancyNodes.Count + DescendancyNodes.Count + ClusterPassives.Count;
}

/// <summary>A character's loadouts, kept in its save's module data (one JSON value, written with the passives it changes).
/// Read and written with <see cref="JsonDocument"/> and <see cref="Utf8JsonWriter"/>: no serializer caches this mod's
/// types, so an unloaded version leaves nothing behind.</summary>
sealed class LoadoutStore
{
    public const string Key = "passiveloadouts";

    /// <summary>The loadout the character's own tree is: its stored copy is refreshed from the tree when it is left.</summary>
    public int Active;
    public List<Loadout> Trees = [];

    public static LoadoutStore? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var store = new LoadoutStore { Active = root.TryGetProperty("active", out var a) ? a.GetInt32() : 0 };
            if (root.TryGetProperty("trees", out var trees))
                foreach (var t in trees.EnumerateArray())
                {
                    var tree = new Loadout
                    {
                        Name = t.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Passives = Nodes(t, "passives"),
                        Ascendancy = t.TryGetProperty("ascendancy", out var asc) ? asc.GetString() ?? "" : "",
                        AscendancyNodes = Nodes(t, "ascendancyNodes"),
                        DescendancyRow = t.TryGetProperty("descendancyRow", out var row) ? row.GetByte() : (byte)0,
                        DescendancyNodes = Nodes(t, "descendancyNodes"),
                        ClusterPassives = Nodes(t, "clusterPassives"),
                    };
                    if (t.TryGetProperty("masteries", out var m))
                        foreach (var p in m.EnumerateObject())
                            if (ushort.TryParse(p.Name, out ushort node)) tree.Masteries[node] = p.Value.GetUInt16();
                    if (t.TryGetProperty("jewels", out var jewels))
                        foreach (var j in jewels.EnumerateArray())
                            if (j.TryGetProperty("slot", out var slot) && j.TryGetProperty("item", out var item))
                                tree.Jewels.Add(new SavedJewel(slot.GetByte(), item.GetRawText()));
                    if (t.TryGetProperty("gear", out var gear))
                        foreach (var g in gear.EnumerateArray())
                            if (g.TryGetProperty("row", out var gr) && g.TryGetProperty("x", out var gx)
                                && g.TryGetProperty("y", out var gy) && g.TryGetProperty("item", out var gi))
                                tree.Gear.Add(new SavedGear(gr.GetByte(), gx.GetByte(), gy.GetByte(), gi.GetRawText()));
                    if (t.TryGetProperty("skillBar", out var sb))
                        foreach (var p in sb.EnumerateObject())
                            if (int.TryParse(p.Name, out int slot)) tree.SkillBar[slot] = p.Value.GetString() ?? "";
                    if (t.TryGetProperty("attackInPlaceSlots", out var aip) && aip.ValueKind == JsonValueKind.Number)
                        tree.AttackInPlaceSlots = aip.GetUInt16();
                    if (t.TryGetProperty("skillBarMask52", out var m52) && m52.ValueKind == JsonValueKind.Number)
                        tree.SkillBarMask52 = m52.GetUInt16();
                    if (t.TryGetProperty("skillBarMeta", out var meta))
                        foreach (var p in meta.EnumerateObject())
                            if (p.Value.GetString() is { } mv) tree.SkillBarMeta[p.Name] = mv;
                    store.Trees.Add(tree);
                }
            if (store.Trees.Count == 0) return null;
            store.Active = Math.Clamp(store.Active, 0, store.Trees.Count - 1);
            return store;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    static List<ushort> Nodes(JsonElement tree, string name) =>
        tree.TryGetProperty(name, out var list) ? [.. list.EnumerateArray().Select(e => e.GetUInt16())] : [];

    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("active", Active);
            w.WriteStartArray("trees");
            foreach (var t in Trees)
            {
                w.WriteStartObject();
                w.WriteString("name", t.Name);
                WriteNodes(w, "passives", t.Passives);
                w.WriteStartObject("masteries");
                foreach (var (node, effect) in t.Masteries.OrderBy(kv => kv.Key)) w.WriteNumber(node.ToString(), effect);
                w.WriteEndObject();
                w.WriteString("ascendancy", t.Ascendancy);
                WriteNodes(w, "ascendancyNodes", t.AscendancyNodes);
                w.WriteNumber("descendancyRow", t.DescendancyRow);
                WriteNodes(w, "descendancyNodes", t.DescendancyNodes);
                WriteNodes(w, "clusterPassives", t.ClusterPassives);
                w.WriteStartArray("jewels");
                foreach (var j in t.Jewels.OrderBy(j => j.Slot))
                {
                    w.WriteStartObject();
                    w.WriteNumber("slot", j.Slot);
                    w.WritePropertyName("item");
                    w.WriteRawValue(j.ItemJson);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("gear");
                foreach (var g in t.Gear.OrderBy(g => g.Row).ThenBy(g => g.X).ThenBy(g => g.Y))
                {
                    w.WriteStartObject();
                    w.WriteNumber("row", g.Row);
                    w.WriteNumber("x", g.X);
                    w.WriteNumber("y", g.Y);
                    w.WritePropertyName("item");
                    w.WriteRawValue(g.ItemJson);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                if (t.SkillBar.Count > 0)
                {
                    w.WriteStartObject("skillBar");
                    foreach (var (slot, entry) in t.SkillBar.OrderBy(kv => kv.Key)) w.WriteString(slot.ToString(), entry);
                    w.WriteEndObject();
                }
                if (t.AttackInPlaceSlots is ushort aipVal) w.WriteNumber("attackInPlaceSlots", aipVal);
                if (t.SkillBarMask52 is ushort m52Val) w.WriteNumber("skillBarMask52", m52Val);
                if (t.SkillBarMeta.Count > 0)
                {
                    w.WriteStartObject("skillBarMeta");
                    foreach (var (k, v) in t.SkillBarMeta.OrderBy(kv => kv.Key, StringComparer.Ordinal)) w.WriteString(k, v);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static void WriteNodes(Utf8JsonWriter w, string name, IEnumerable<ushort> nodes)
    {
        w.WriteStartArray(name);
        foreach (ushort n in nodes.Order()) w.WriteNumberValue(n);
        w.WriteEndArray();
    }
}
