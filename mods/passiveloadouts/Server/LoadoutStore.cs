using System.Text;
using LocalExile.Mods.PassiveLoadouts;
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

/// <summary>A character's loadouts, stored in the file selected by its save.
/// Read and written with <see cref="JsonDocument"/> and <see cref="Utf8JsonWriter"/>: no serializer caches this mod's
/// types, so an unloaded version leaves nothing behind.</summary>
sealed class LoadoutStore
{
    public const string Key = PassiveLoadoutsProtocol.ModId;
    public string? Reference;

    /// <summary>The loadout the character's own tree is: its stored copy is refreshed from the tree when it is left.</summary>
    public int Active;
    public List<Loadout> Trees = [];

    public static LoadoutStore Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        var store = new LoadoutStore { Active = root.GetProperty("active").GetInt32() };
        var trees = root.GetProperty("trees");
        if (trees.GetArrayLength() != PassiveLoadoutsProtocol.Count || (uint)store.Active >= PassiveLoadoutsProtocol.Count)
            throw new InvalidDataException("Invalid loadout slots.");
        foreach (var t in trees.EnumerateArray())
        {
            var tree = new Loadout
            {
                Name = t.GetProperty("name").GetString() ?? "",
                Passives = Nodes(t, "passives"),
                Ascendancy = t.GetProperty("ascendancy").GetString() ?? "",
                AscendancyNodes = Nodes(t, "ascendancyNodes"),
                DescendancyRow = t.GetProperty("descendancyRow").GetByte(),
                DescendancyNodes = Nodes(t, "descendancyNodes"),
                ClusterPassives = Nodes(t, "clusterPassives"),
            };
            if (!PassiveLoadoutsProtocol.ValidName(tree.Name)
                || store.Trees.Any(other => other.Name.Equals(tree.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Invalid loadout name.");
            foreach (var p in t.GetProperty("masteries").EnumerateObject())
                tree.Masteries.Add(ushort.Parse(p.Name), p.Value.GetUInt16());
            foreach (var j in t.GetProperty("jewels").EnumerateArray())
                tree.Jewels.Add(new(j.GetProperty("slot").GetByte(), j.GetProperty("item").GetRawText()));
            foreach (var g in t.GetProperty("gear").EnumerateArray())
                tree.Gear.Add(new(g.GetProperty("row").GetByte(), g.GetProperty("x").GetByte(),
                    g.GetProperty("y").GetByte(), g.GetProperty("item").GetRawText()));
            if (t.TryGetProperty("skillBar", out var sb))
                foreach (var p in sb.EnumerateObject())
                    tree.SkillBar.Add(int.Parse(p.Name), p.Value.GetString() ?? "");
            if (t.TryGetProperty("attackInPlaceSlots", out var aip)) tree.AttackInPlaceSlots = aip.GetUInt16();
            if (t.TryGetProperty("skillBarMask52", out var m52)) tree.SkillBarMask52 = m52.GetUInt16();
            if (t.TryGetProperty("skillBarMeta", out var meta))
                foreach (var p in meta.EnumerateObject())
                    tree.SkillBarMeta.Add(p.Name, p.Value.GetString() ?? "");
            store.Trees.Add(tree);
        }
        return store;
    }

    static List<ushort> Nodes(JsonElement tree, string name)
    {
        var nodes = tree.GetProperty(name).EnumerateArray().Select(e => e.GetUInt16()).ToList();
        if (nodes.Distinct().Count() != nodes.Count) throw new InvalidDataException("Duplicate passive.");
        return nodes;
    }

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
