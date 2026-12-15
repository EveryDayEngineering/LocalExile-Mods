using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Crucible;

/// <summary>
/// Persists <see cref="WeaponPassiveTreeState"/> in <see cref="Item.ContentData"/> under <see cref="ContentKey"/>
/// and backs LocalExile's generic item hooks (<c>ItemModsWire</c>, <c>ItemExtraMods</c>, <c>GrantedPassives</c>)
/// with a per-item weak cache so hot stat-build and wire paths do zero parsing/allocations after first read.
/// </summary>
public static class CrucibleTreeStorage
{
    public const string ContentKey = "crucible.tree";

    sealed record StoredNode(
        [property: JsonPropertyName("m")] string Mod,
        [property: JsonPropertyName("v")] int[]? Values = null);

    sealed record StoredTree(
        [property: JsonPropertyName("b")] uint BalanceItemLevel,
        [property: JsonPropertyName("e")] uint Experience,
        [property: JsonPropertyName("h")] bool HasTree,
        [property: JsonPropertyName("l")] ushort Layout = 0,
        [property: JsonPropertyName("a")] ushort Allocation = 0,
        [property: JsonPropertyName("lp")] ushort LeftParents = 0,
        [property: JsonPropertyName("rp")] ushort RightParents = 0,
        [property: JsonPropertyName("p")] sbyte[]? Pending = null,
        [property: JsonPropertyName("n")] StoredNode[]? Nodes = null);

    sealed class CachedEntry(
        long modRevision,
        WeaponPassiveTreeState? tree,
        byte[]? revealedWire,
        byte[]? unrevealedWire,
        IReadOnlyList<ItemMod>? allocatedMods)
    {
        public readonly long ModRevision = modRevision;
        public readonly WeaponPassiveTreeState? Tree = tree;
        public readonly byte[]? RevealedWire = revealedWire;
        public readonly byte[]? UnrevealedWire = unrevealedWire;
        public readonly IReadOnlyList<ItemMod>? AllocatedMods = allocatedMods;
    }

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    static readonly ConditionalWeakTable<Item, CachedEntry> Cache = new();

    public static void Clear() => Cache.Clear();

    /// <summary>Returns the item's Crucible tree, or null when absent or unresolvable.</summary>
    public static WeaponPassiveTreeState? GetTree(Item item, ModCatalog? mods = null) =>
        GetEntry(item, mods ?? Program.Items.Mods)?.Tree;

    /// <summary>Returns a copy of <paramref name="item"/> with its Crucible tree set (or removed when null),
    /// preserving all unrelated <see cref="Item.ContentData"/> entries.</summary>
    public static Item WithTree(Item item, WeaponPassiveTreeState? tree, ModCatalog? mods = null)
    {
        if (tree is null)
        {
            if (item.ContentData is null || !item.ContentData.ContainsKey(ContentKey)) return item;
            if (item.ContentData.Count == 1) return item with { ContentData = null };
            var trimmed = new Dictionary<string, string>(item.ContentData, StringComparer.Ordinal);
            trimmed.Remove(ContentKey);
            return item with { ContentData = trimmed };
        }

        string encoded = Encode(tree, mods ?? Program.Items.Mods);
        var next = item.ContentData is { Count: > 0 } existing
            ? new Dictionary<string, string>(existing, StringComparer.Ordinal)
            : new Dictionary<string, string>(1, StringComparer.Ordinal);
        next[ContentKey] = encoded;
        return item with { ContentData = next };
    }

    /// <summary>
    /// <see cref="GameEvents.ItemModsWire"/> handler: supplies the Mods component's bit-7 payload after
    /// <c>ObjectMagicProperties</c>. Per <c>Game.exe</c> <c>0x1421e5fc8</c> → <c>0x1424bd880</c>, an unidentified item
    /// sends only the 9-byte unrevealed header (<c>hasTree = 0</c>) with no bitsets or nodes.
    /// </summary>
    public static ItemModsWireExtension ResolveWire(Item item)
    {
        if (item.ContentData is null || !item.ContentData.ContainsKey(ContentKey)) return default;
        if (GetEntry(item, Program.Items.Mods) is not { Tree: not null } entry) return default;
        byte[]? bytes = item.Identified ? entry.RevealedWire : entry.UnrevealedWire;
        return bytes is { Length: > 0 } ? new ItemModsWireExtension(AfterMagicProperties: bytes) : default;
    }

    /// <summary>
    /// <see cref="GameEvents.ItemExtraMods"/> handler: exposes allocated weapon passive nodes as
    /// <see cref="ModSection.Hidden"/> mods so server stats, requirements, local weapon DPS tooltips, and Heist
    /// magnitude scaling include them without duplicating tooltip lines. Unidentified items expose none.
    /// </summary>
    public static IReadOnlyList<ItemMod>? ResolveExtraMods(Item item)
    {
        if (!item.Identified || item.ContentData is null || !item.ContentData.ContainsKey(ContentKey)) return null;
        return GetEntry(item, Program.Items.Mods)?.AllocatedMods;
    }

    /// <summary>
    /// <see cref="GameEvents.GrantedPassives"/> handler: collects passive tree node hashes granted by allocated
    /// Crucible weapon passive nodes (<see cref="Stat.LocalWeaponPassiveTreeGrantedPassiveHash"/>).
    /// </summary>
    public static void CollectGrantedPassives(Player player, IReadOnlyList<Item> worn, ISet<ushort> granted)
    {
        ModCatalog? mods = null;
        for (int i = 0; i < worn.Count; i++)
        {
            var item = worn[i];
            if (!item.Identified || item.ContentData is null || !item.ContentData.ContainsKey(ContentKey)) continue;
            mods ??= ItemsFor(player).Mods;
            if (GetEntry(item, mods)?.AllocatedMods is not { Count: > 0 } allocated) continue;
            for (int m = 0; m < allocated.Count; m++)
            {
                var nodeMod = allocated[m];
                if (mods.ByHash(nodeMod.Hash) is not { } row) continue;
                for (int s = 0; s < row.Stats.Count && s < nodeMod.Values.Count; s++)
                {
                    if (row.Stats[s].Id == Stat.LocalWeaponPassiveTreeGrantedPassiveHash)
                        granted.Add(unchecked((ushort)nodeMod.Values[s]));
                }
            }
        }
    }

    /// <summary>Encodes a tree to compact JSON, storing node mods by <c>Mod.Id</c> so saves survive game-data hash changes.</summary>
    public static string Encode(WeaponPassiveTreeState tree, ModCatalog? mods)
    {
        if (tree.HasTree)
        {
            if ((tree.Layout & ~WeaponPassiveTreeState.ValidSlotMask) != 0)
                throw new InvalidDataException($"WeaponPassiveTree Layout bit 15 must be 0 when HasTree is set (got 0x{tree.Layout:x4}).");
            int expectedNodes = BitOperations.PopCount(tree.Layout);
            if (tree.Nodes.Count != expectedNodes)
                throw new InvalidDataException($"WeaponPassiveTree Layout 0x{tree.Layout:x4} has {expectedNodes} bit(s), but {tree.Nodes.Count} node mod(s) were supplied.");
        }

        StoredTree dto = tree.HasTree
            ? new(
                BalanceItemLevel: tree.BalanceItemLevel,
                Experience: tree.Experience,
                HasTree: true,
                Layout: tree.Layout,
                Allocation: (ushort)(tree.Allocation & tree.Layout),
                LeftParents: (ushort)(tree.LeftParentConnections & WeaponPassiveTreeState.ValidSlotMask),
                RightParents: (ushort)(tree.RightParentConnections & WeaponPassiveTreeState.ValidSlotMask),
                Pending: HasPending(tree)
                    ? [tree.PendingCol0, tree.PendingCol1, tree.PendingCol2, tree.PendingCol3, tree.PendingCol4]
                    : null,
                Nodes: [.. tree.Nodes.Select(n => new StoredNode(
                    mods?.ByHash(n.ModHash)?.Id ?? $"#{n.ModHash:x4}",
                    n.Values.Count > 0 ? [.. n.Values] : null))])
            : new(tree.BalanceItemLevel, tree.Experience, HasTree: false);
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    /// <summary>Decodes a tree from compact JSON stored in <see cref="Item.ContentData"/>.</summary>
    public static WeaponPassiveTreeState? Decode(string json, ModCatalog? mods)
    {
        StoredTree? dto;
        try { dto = JsonSerializer.Deserialize<StoredTree>(json, JsonOptions); }
        catch (JsonException) { return null; }
        if (dto is null) return null;

        if (!dto.HasTree)
            return new WeaponPassiveTreeState(dto.BalanceItemLevel, dto.Experience, HasTree: false);

        if ((dto.Layout & ~WeaponPassiveTreeState.ValidSlotMask) != 0) return null;
        int expectedNodes = BitOperations.PopCount(dto.Layout);
        var storedNodes = dto.Nodes ?? [];
        if (storedNodes.Length != expectedNodes) return null;

        var nodes = new WeaponPassiveTreeNode[storedNodes.Length];
        for (int i = 0; i < storedNodes.Length; i++)
        {
            if (!TryResolveHash(storedNodes[i].Mod, mods, out ushort hash)) return null;
            nodes[i] = new WeaponPassiveTreeNode(hash, storedNodes[i].Values ?? []);
        }

        var p = dto.Pending;
        return new WeaponPassiveTreeState(
            BalanceItemLevel: dto.BalanceItemLevel,
            Experience: dto.Experience,
            HasTree: true,
            Layout: dto.Layout,
            Allocation: (ushort)(dto.Allocation & dto.Layout),
            LeftParentConnections: (ushort)(dto.LeftParents & WeaponPassiveTreeState.ValidSlotMask),
            RightParentConnections: (ushort)(dto.RightParents & WeaponPassiveTreeState.ValidSlotMask),
            PendingCol0: p is { Length: > 0 } ? p[0] : (sbyte)-1,
            PendingCol1: p is { Length: > 1 } ? p[1] : (sbyte)-1,
            PendingCol2: p is { Length: > 2 } ? p[2] : (sbyte)-1,
            PendingCol3: p is { Length: > 3 } ? p[3] : (sbyte)-1,
            PendingCol4: p is { Length: > 4 } ? p[4] : (sbyte)-1,
            Nodes: nodes);
    }

    static bool HasPending(WeaponPassiveTreeState tree) =>
        tree.PendingCol0 >= 0 || tree.PendingCol1 >= 0 || tree.PendingCol2 >= 0 || tree.PendingCol3 >= 0 || tree.PendingCol4 >= 0;

    static bool TryResolveHash(string modKey, ModCatalog? mods, out ushort hash)
    {
        if (string.IsNullOrEmpty(modKey)) { hash = 0; return false; }
        if (modKey[0] == '#' && ushort.TryParse(modKey.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hash))
            return true;
        if (mods?.ById(modKey) is { } mod)
        {
            hash = mod.Hash;
            return true;
        }
        hash = 0;
        return false;
    }

    static CachedEntry? GetEntry(Item item, ModCatalog mods)
    {
        if (item.ContentData is null || !item.ContentData.TryGetValue(ContentKey, out string? raw))
            return null;

        long rev = mods.Revision;
        if (Cache.TryGetValue(item, out var cached) && cached.ModRevision == rev)
            return cached;

        var entry = BuildEntry(raw, mods, rev);
        Cache.AddOrUpdate(item, entry);
        return entry;
    }

    static CachedEntry BuildEntry(string raw, ModCatalog mods, long rev)
    {
        var tree = Decode(raw, mods);
        if (tree is null) return new(rev, null, null, null, null);

        byte[] revealedWire = tree.ToWireBytes(revealed: true);
        byte[] unrevealedWire = tree.HasTree ? tree.ToWireBytes(revealed: false) : revealedWire;

        IReadOnlyList<ItemMod>? allocated = null;
        if (tree.HasTree && tree.Allocation != 0 && tree.Nodes.Count > 0)
        {
            var list = new List<ItemMod>(WeaponPassiveTreeState.ColumnCount);
            foreach (var node in tree.AllocatedNodes())
                list.Add(new ItemMod(ModSection.Hidden, node.ModHash, node.Values));
            if (list.Count > 0) allocated = list;
        }

        return new(rev, tree, revealedWire, unrevealedWire, allocated);
    }
}
