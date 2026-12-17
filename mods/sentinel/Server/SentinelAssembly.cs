using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// The Sentinel Assembly (3.18.0): right-clicking a Power Core opens it, and the player picks two Sentinels of one
/// type to combine into a fully charged Sentinel; a Recombinator does the same for two armour, weapon (or quiver) or
/// jewellery items of one class. With the client half the choice is a window (<see cref="SentinelBridge"/>), without
/// it a numbered list in chat and <c>/assemble a b</c>.
///
/// The result takes one input's base at random and a share of both inputs' modifiers: per side (prefixes, suffixes)
/// the count comes from the number on offer, as the 3.18.0 recombinators' measured table (u/TheDiabeetusKing and
/// u/Butsicles, "The Complete Guide to Recombinators", which 3.25 kept), families stay unique. Item level: a Power
/// Core's Sentinel has the inputs' average + 2 up to the higher one (<see cref="CoreLevel"/>), a Recombinator's item
/// the plain average (<see cref="RecombinedLevel"/>). "Sometimes, the resultant item is modified unpredictably": a Power Core may
/// make a special base (Cryptic, Primeval or Ancient), raise a modifier's tier or add a modifier, each likelier with the
/// Transforming, Amplifying and Augmenting core. A Recombinator may move a modifier a tier up or down and may add a
/// recombinator-only modifier (wiki, List of recombinator-only modifiers). GGG never published these chances; ours
/// are <see cref="PowerCoreOutcome"/> and <see cref="RecombinatorOutcome"/>.
/// </summary>
internal static class SentinelAssembly
{
    enum Kind { Basic, Mutate, UpgradeMod, AddMod, Armour, Weapon, Jewellery }

    static readonly Dictionary<string, Kind> Cores = new(StringComparer.Ordinal)
    {
        ["Metadata/Items/Currency/SentinelCurrencyBasic"] = Kind.Basic,
        ["Metadata/Items/Currency/SentinelCurrencyMutate"] = Kind.Mutate,
        ["Metadata/Items/Currency/SentinelCurrencyUpgradeMod"] = Kind.UpgradeMod,
        ["Metadata/Items/Currency/SentinelCurrencyAddMod"] = Kind.AddMod,
        ["Metadata/Items/Currency/SentinelCurrencyArmour"] = Kind.Armour,
        ["Metadata/Items/Currency/SentinelCurrencyWeapon"] = Kind.Weapon,
        ["Metadata/Items/Currency/SentinelCurrencyJewellery"] = Kind.Jewellery,
    };

    static bool ForSentinels(Kind kind) => kind <= Kind.AddMod;

    /// <summary>Ours: a Power Core's chances (percent) of a special base, a tier upgrade and an added modifier; a
    /// specialised core makes its own outcome much likelier (3.18 published no numbers).</summary>
    static (int Base, int Tier, int Add) PowerCoreOutcome(Kind kind) => kind switch
    {
        Kind.Mutate => (40, 5, 5),
        Kind.UpgradeMod => (5, 40, 5),
        Kind.AddMod => (5, 5, 40),
        _ => (5, 5, 5),
    };

    /// <summary>A Recombinator's chances (percent) of moving one modifier a tier (ours) and of a recombinator-only modifier
    /// when the result has room for it (the wiki's estimate, about 2%).</summary>
    static readonly (int Tier, int Special) RecombinatorOutcome = (10, 2);

    /// <summary>The number of modifiers kept from a side offering N (0..6): 3.18.0 measurements.</summary>
    static readonly double[][] CountChances =
    [
        [1.00],
        [0.41, 0.59],
        [0.00, 0.67, 0.33],
        [0.00, 0.39, 0.51, 0.10],
        [0.00, 0.11, 0.58, 0.31],
        [0.00, 0.00, 0.43, 0.57],
        [0.00, 0.00, 0.28, 0.72],
    ];

    static readonly string[] ArmourClasses = ["Body Armour", "Helmet", "Gloves", "Boots", "Shield"];
    static readonly string[] WeaponClasses = ["Claw", "Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe",
        "One Hand Mace", "Bow", "Staff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Sceptre", "Rune Dagger", "Warstaff", "Quiver"];
    static readonly string[] JewelleryClasses = ["Amulet", "Ring", "Belt"];

    sealed record Candidate(int Index, uint ItemId, Item Item, int Group);

    sealed class Session
    {
        public required string Token;
        public required Kind Kind;
        public required uint CoreId;
        public required uint CoreHash;
        public required List<Candidate> Candidates;
        public bool Window;
        public long Opened;
    }

    static readonly ConditionalWeakTable<Player, Session> Sessions = new();
    static readonly ConditionalWeakTable<Player, SemaphoreSlim> Gates = new();
    static Dictionary<string, SentinelTables318.Affix>? affixes;

    static IReadOnlyDictionary<string, SentinelTables318.Affix> Affixes =>
        affixes ??= SentinelTables318.Affixes.ToDictionary(a => a.Id, StringComparer.Ordinal);

    internal static void Clear()
    {
        affixes = null;
        var open = Sessions.ToList();
        Sessions.Clear();
        foreach (var (player, session) in open)
            if (session.Window && !player.Closed)
                _ = SendResult(player, session.Token, false, "", close: true, whileLeaving: true);
    }

    internal static void Register(string id)
    {
        GameEvents.Packet(InstanceItems.UseItemId).Add(id, Use);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, (player, message) => SentinelBridge.Receive(player, message, Window));
        GameEvents.PlayerLeaving.Add(id, async (player, _) =>
        {
            if (Sessions.TryGetValue(player, out var session))
            {
                Sessions.Remove(player);
                if (session.Window) await SendResult(player, session.Token, false, "", close: true, whileLeaving: true);
            }
            if (player.Closed) SentinelBridge.Forget(player);
        });
        GameEvents.Command(id, "assemble", "/assemble <a> <b> | /assemble cancel (Sentinel Assembly: combine two listed items)",
            async (player, args) =>
            {
                if (args.Length > 0 && args[0].Equals("cancel", StringComparison.OrdinalIgnoreCase))
                {
                    if (Sessions.TryGetValue(player, out var open)) await Cancel(player, open.Token);
                    else await Tell(player, "Sentinel Assembly: nothing to cancel.");
                    return;
                }
                if (args.Length < 2 || !int.TryParse(args[0], out int a) || !int.TryParse(args[1], out int b))
                {
                    await Tell(player, "Sentinel Assembly: right-click a Power Core or a Recombinator, then /assemble <a> <b> with two numbers from its list.");
                    return;
                }
                if (!Sessions.TryGetValue(player, out var session))
                {
                    await Tell(player, "Sentinel Assembly: right-click a Power Core or a Recombinator first.");
                    return;
                }
                await Assemble(player, session.Token, a, b);
            });
    }

    static bool CanAct(Player player) => player.PlayerLife > 0 && !player.Closed && !player.LeavingArea;

    /// <summary>Thrown inside the save transaction to roll an incomplete assembly back.</summary>
    sealed class Incomplete : Exception;

    static Task Tell(Player player, string text) => player.Closed ? Task.CompletedTask : Program.PlayerOf(player).Tell(text);

    /// <summary>C→S 0x58 for a Power Core or a Recombinator (other items go on to the core's handlers).</summary>
    static async Task<bool> Use(Player player, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemLength) return false;
        var request = InstanceItems.ReadUseItem(message);
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        if (PlayerInventories.Row(request.InventoryId) is not { } row
            || items.Items(row).FirstOrDefault(i => i.Id == request.ItemId) is not { } core
            || catalog.ByHash(core.Item.TypeHash) is not { } type || !Cores.TryGetValue(type.Id, out var kind))
            return false;
        // Contraband is refused as every other use of it is (the core's own use handler).
        if (core.Item.Stolen) return false;
        if (!CanAct(player)) return true;
        // The client repeats the use while the item stays under the cursor: one window per core.
        if (Sessions.TryGetValue(player, out var open) && open.CoreId == core.Id && Environment.TickCount64 - open.Opened < 1500) return true;
        if (row != PlayerInventories.MainInventory)
        {
            await Refuse(player, core, row, $"{type.Name}: use it from your inventory.");
            return true;
        }

        var candidates = Candidates(player, kind);
        var groups = candidates.GroupBy(c => c.Group).Where(g => g.Count() >= 2).Select(g => g.Key).ToHashSet();
        if (groups.Count == 0)
        {
            await Refuse(player, core, row, $"{type.Name}: {Needs(kind)}");
            return true;
        }
        var session = new Session
        {
            Token = Guid.NewGuid().ToString("N"), Kind = kind, CoreId = core.Id, CoreHash = core.Item.TypeHash,
            Candidates = candidates, Window = SentinelBridge.HasWindow(player), Opened = Environment.TickCount64,
        };
        Sessions.AddOrUpdate(player, session);
        var (description, directions) = Texts(type.Row);
        if (session.Window)
        {
            bool sent = await SentinelBridge.Send(player, nameof(SentinelAssemblyOpen), w =>
            {
                w.WriteString("sessionToken", session.Token);
                // 3.18's own window over a Power Core was "Sentinel Assembly"; a Recombinator's keeps its name.
                w.WriteString("title", ForSentinels(kind) ? "Sentinel Assembly" : type.Name);
                w.WriteString("description", description);
                // The item's own directions ("Right click this item...") are done once the window is open.
                w.WriteString("prompt", ForSentinels(kind)
                    ? $"Choose two Sentinels of the same kind to combine with the {type.Name}."
                    : $"Choose two items of the same kind to combine with the {type.Name}.");
                w.WriteStartArray("candidates");
                foreach (var c in candidates)
                {
                    w.WriteStartObject();
                    w.WriteNumber("index", c.Index);
                    w.WriteString("name", NameOf(player, c.Item));
                    w.WriteString("baseType", catalog.ByHash(c.Item.TypeHash)?.Name ?? "");
                    w.WriteNumber("rarity", (int)c.Item.Rarity);
                    w.WriteNumber("group", c.Group);
                    w.WriteString("detail", Detail(catalog, c.Item));
                    w.WriteStartArray("mods");
                    foreach (string line in SentinelModText.Lines(c.Item, catalog.Mods)) w.WriteStringValue(line);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            if (sent) return true;
            session.Window = false;
        }
        await ListInChat(player, type, candidates);
        return true;
    }

    static async Task ListInChat(Player player, ItemCatalog.BaseType type, IReadOnlyList<Candidate> candidates)
    {
        var catalog = ItemsFor(player);
        var (_, directions) = Texts(type.Row);
        await Tell(player, $"{type.Name}: {directions}");
        foreach (var c in candidates)
            await Tell(player, $"  {c.Index}. {NameOf(player, c.Item)} ({catalog.ByHash(c.Item.TypeHash)?.Name}, {Detail(catalog, c.Item)})"
                + (SentinelModText.Lines(c.Item, catalog.Mods) is { Count: > 0 } lines ? ": " + string.Join("; ", lines) : ""));
        await Tell(player, "Type /assemble <a> <b> with two numbers of the same kind, or /assemble cancel.");
    }

    static string Needs(Kind kind) => kind switch
    {
        Kind.Armour => "needs two identified, non-unique armour items of the same class in your inventory.",
        Kind.Weapon => "needs two identified, non-unique weapons (or quivers) of the same class in your inventory.",
        Kind.Jewellery => "needs two identified, non-unique jewellery items of the same class in your inventory.",
        _ => "needs two identified, non-unique Sentinels of the same type in your inventory.",
    };

    static async Task Refuse(Player player, InventoryItem core, byte row, string text)
    {
        await Program.Send(player, InstanceItems.ItemUsed(core.Item.TypeHash, PlayerInventories.InventoryId(row),
            core.Id, result: 1), "0x0263 sentinel assembly refused");
        await Tell(player, text);
    }

    /// <summary>The CurrencyItems Description and Directions of the core.</summary>
    static (string Description, string Directions) Texts(int baseRow)
    {
        foreach (var row in ClientTables.TableOrEmpty("CurrencyItems"))
            if (row.IntOrNull("BaseItemTypesKey") == baseRow)
                return (row.Text("Description") ?? "", row.Text("Directions") ?? "");
        return ("", "");
    }

    static string Detail(ItemCatalog catalog, Item item)
    {
        string level = string.Create(CultureInfo.InvariantCulture, $"Item Level {item.ItemLevel}");
        if (SentinelItems.DroneOf(catalog, item) is not { } drone) return level;
        int max = SentinelItems.MaxCharges(item, catalog.Mods, drone);
        return string.Create(CultureInfo.InvariantCulture, $"{level}, Charges {SentinelItems.ChargesLeft(item, catalog.Mods, drone)}/{max}");
    }

    /// <summary>The name the client shows: magic affix names around the base, a rare item's two name words.</summary>
    static string NameOf(Player player, Item item)
    {
        var catalog = ItemsFor(player);
        string baseName = catalog.ByHash(item.TypeHash)?.Name ?? "Item";
        if (!item.Identified) return baseName;
        if (!string.IsNullOrWhiteSpace(item.CustomName)) return item.CustomName;
        if (item.Rarity == ItemRarity.Magic)
        {
            var defs = SentinelItems.ModsOf(item, catalog.Mods).Where(m => m.Section == ModSection.Explicit).Select(m => catalog.Mods.ByHash(m.Hash)).ToList();
            string? prefix = defs.FirstOrDefault(d => d?.GenerationType == 1 && !string.IsNullOrWhiteSpace(d.Name))?.Name;
            string? suffix = defs.FirstOrDefault(d => d?.GenerationType == 2 && !string.IsNullOrWhiteSpace(d.Name))?.Name;
            return string.Join(' ', new[] { prefix, baseName, suffix }.Where(w => !string.IsNullOrWhiteSpace(w)));
        }
        if (item.Rarity == ItemRarity.Rare && item.NameWords.Count > 0)
        {
            var words = RollsFor(player).Words;
            var parts = item.NameWords.Select(k => words.FirstOrDefault(w => w.Key == k)?.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            if (parts.Count > 0) return string.Join(' ', parts!);
        }
        return baseName;
    }

    /// <summary>The main inventory's items this core takes, numbered from 1, grouped by what may combine.</summary>
    static List<Candidate> Candidates(Player player, Kind kind)
    {
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        var result = new List<Candidate>();
        var classGroups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var slot in items.Items(PlayerInventories.MainInventory).OrderBy(i => i.X).ThenBy(i => i.Y))
        {
            if (Refusal(player, kind, slot) is not null || catalog.ByHash(slot.Item.TypeHash) is not { } type) continue;
            int group = ForSentinels(kind)
                ? SentinelItems.DroneOf(catalog, slot.Item)!.Type
                : classGroups.TryGetValue(ClassGroup(type.Class), out int known) ? known : classGroups[ClassGroup(type.Class)] = classGroups.Count;
            result.Add(new(result.Count + 1, slot.Id, slot.Item, group));
        }
        return result;
    }

    /// <summary>Why this item cannot go in, or null.</summary>
    static string? Refusal(Player player, Kind kind, InventoryItem slot)
    {
        var catalog = ItemsFor(player);
        var item = slot.Item;
        if (catalog.ByHash(item.TypeHash) is not { } type) return "unknown item";
        bool fits = kind switch
        {
            Kind.Armour => ArmourClasses.Contains(type.Class),
            Kind.Weapon => WeaponClasses.Contains(type.Class),
            Kind.Jewellery => JewelleryClasses.Contains(type.Class),
            _ => SentinelItems.DroneOf(catalog, item) is not null,
        };
        if (!fits) return "not the right kind of item";
        if (!item.Identified) return "unidentified";
        if (item.Rarity == ItemRarity.Unique) return "unique";
        // 3.18 Recombinators took corrupted and mirrored items (barred in 3.19 and 3.26); Sentinels are never either.
        if (ForSentinels(kind) && item.Corrupted) return "corrupted";
        if (ForSentinels(kind) && item.Mirrored) return "mirrored";
        if (item.MercenaryLocked || item.Reservation is not null) return "reserved";
        if (item.Stolen) return "contraband";
        if (ItemsOf(player).IsOffered(slot.Id)) return "offered in a trade";
        if (item.Sockets.Any(s => s.Gem is not null)) return "has socketed gems";
        if (item.Mods.Any(m => m.Section == ModSection.Explicit && catalog.Mods.ByHash(m.Hash) is { } d
            && d.Stats.Any(s => s.Id == Stat.VeiledModType))) return "veiled";
        return null;
    }

    static string ClassGroup(string itemClass) => itemClass switch
    {
        "Thrusting One Hand Sword" => "One Hand Sword",
        "Rune Dagger" => "Dagger",
        "Warstaff" => "Staff",
        _ => itemClass,
    };

    static async Task Window(Player player, string type, JsonElement body)
    {
        string token = Text(body, "sessionToken");
        if (type == nameof(SentinelAssemblyRequest))
        {
            // A window left from an ended session (after a death, an area change or a reload) is told so, or it would
            // wait on "Assembling..." for good.
            if (Sessions.TryGetValue(player, out var session) && session.Token == token)
                await Assemble(player, token, Number(body, "first"), Number(body, "second"));
            else await SendResult(player, token, false, "Sentinel Assembly: this window has expired; use the core again. Nothing was spent.", close: true);
        }
        else if (type == nameof(SentinelAssemblyCancel)) await Cancel(player, token);
        else if (type == nameof(SentinelAssemblyUnavailable))
        {
            if (Sessions.TryGetValue(player, out var session) && session.Token == token)
            {
                session.Window = false;
                if (ItemsFor(player).ByHash(session.CoreHash) is { } coreType)
                    await ListInChat(player, coreType, session.Candidates);
            }
        }
    }

    static string Text(JsonElement body, string name)
    {
        foreach (var p in body.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String) return p.Value.GetString() ?? "";
        return "";
    }

    static int Number(JsonElement body, string name)
    {
        foreach (var p in body.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int n)) return n;
        return 0;
    }

    static async Task Cancel(Player player, string token)
    {
        if (!Sessions.TryGetValue(player, out var session) || session.Token != token) return;
        Sessions.Remove(player);
        if (!session.Window) await Tell(player, "Sentinel Assembly: cancelled. Nothing was spent.");
    }

    static Task<bool> SendResult(Player player, string token, bool success, string text, bool close, bool whileLeaving = false) =>
        SentinelBridge.Send(player, nameof(SentinelAssemblyResult), w =>
        {
            w.WriteString("sessionToken", token);
            w.WriteBoolean("success", success);
            w.WriteString("message", text);
            w.WriteBoolean("close", close);
        }, whileLeaving);

    static async Task Answer(Player player, Session session, bool success, string text, bool close)
    {
        if (session.Window) await SendResult(player, session.Token, success, text, close);
        await Tell(player, text);
    }

    static async Task Assemble(Player player, string token, int first, int second)
    {
        if (!Sessions.TryGetValue(player, out var session) || session.Token != token) return;
        var gate = Gates.GetValue(player, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try { await AssembleLocked(player, session, first, second); }
        finally { gate.Release(); }
    }

    static async Task AssembleLocked(Player player, Session session, int first, int second)
    {
        if (!Sessions.TryGetValue(player, out var current) || current != session) return;
        if (!CanAct(player))
        {
            await Answer(player, session, false, "Sentinel Assembly: not while dead or leaving the area.", close: false);
            return;
        }
        var catalog = ItemsFor(player);
        var items = ItemsOf(player);
        const byte main = PlayerInventories.MainInventory;
        var a = session.Candidates.FirstOrDefault(c => c.Index == first);
        var b = session.Candidates.FirstOrDefault(c => c.Index == second);
        if (a is null || b is null || a == b)
        {
            await Answer(player, session, false, "Sentinel Assembly: choose two different items from the list.", close: false);
            return;
        }
        if (a.Group != b.Group)
        {
            await Answer(player, session, false, ForSentinels(session.Kind)
                ? "Sentinel Assembly: both Sentinels must be of the same type." : "Recombinator: both items must be of the same item class.", close: false);
            return;
        }
        var now = items.Items(main);
        var core = now.FirstOrDefault(i => i.Id == session.CoreId);
        var slotA = now.FirstOrDefault(i => i.Id == a.ItemId);
        var slotB = now.FirstOrDefault(i => i.Id == b.ItemId);
        if (core is null || core.Item.TypeHash != session.CoreHash || core.Item.StackSize < 1 || core.Item.Stolen)
        {
            Sessions.Remove(player);
            await Answer(player, session, false, "Sentinel Assembly: the core is no longer in your inventory. Nothing was spent.", close: true);
            return;
        }
        if (slotA is null || slotB is null || !ReferenceEquals(slotA.Item, a.Item) || !ReferenceEquals(slotB.Item, b.Item)
            || Refusal(player, session.Kind, slotA) is not null || Refusal(player, session.Kind, slotB) is not null || items.IsOffered(core.Id))
        {
            Sessions.Remove(player);
            await Answer(player, session, false, "Sentinel Assembly: an item moved or changed; use the core again. Nothing was spent.", close: true);
            return;
        }

        var rng = Random.Shared;
        var (made, keepA, note) = ForSentinels(session.Kind)
            ? CombineSentinels(player, session.Kind, a.Item, b.Item, rng)
            : CombineItems(player, a.Item, b.Item, rng);
        if (made is null)
        {
            await Answer(player, session, false, "Sentinel Assembly: these items cannot be combined.", close: false);
            return;
        }
        _ = made.Payload();
        var keep = keepA ? slotA : slotB;
        var drop = keepA ? slotB : slotA;
        InventoryItem? changed = null;
        PlayerInventories.Consumption? used = null;
        // Saves.Atomically commits on any return: a step that fails throws, which rolls the others back with it.
        bool done;
        try
        {
            done = Saves.Atomically(() =>
            {
                if (items.Remove(main, drop.Id) is null) throw new Incomplete();
                changed = items.Change(main, keep.Id, _ => made) ?? throw new Incomplete();
                used = items.ConsumeOne(main, core.Id) ?? throw new Incomplete();
                return true;
            });
        }
        catch (Incomplete) { done = false; }
        if (!done || changed is null || used is null)
        {
            Sessions.Remove(player);
            await Answer(player, session, false, "Sentinel Assembly: the inventory changed during the assembly.", close: true);
            return;
        }
        Sessions.Remove(player);
        List<uint> removed = [drop.Id, keep.Id, core.Id];
        List<InventoryItem> added = [changed];
        if (used.Left is { } left) added.Add(left);
        await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(main), items.NextRevision(main), removed, added),
            "sentinel assembly");
        await Program.Send(player, InstanceItems.ItemUsed(core.Item.TypeHash, PlayerInventories.InventoryId(main), core.Id),
            "0x0263 sentinel assembly used");
        string name = NameOf(player, made);
        string? baseName = catalog.ByHash(made.TypeHash)?.Name;
        string named = baseName is null || baseName == name ? name : $"{name} ({baseName})";
        string text = $"Sentinel Assembly: created {named}{(note is null ? "" : " — " + note)}.";
        await Answer(player, session, true, text, close: true);
    }

    /// <summary>Two Sentinels of one type into one: a random input's base (or a special base), the 3.18.0 affix rules,
    /// fully charged.</summary>
    static (Item? Made, bool KeepA, string? Note) CombineSentinels(Player player, Kind kind, Item a, Item b, Random rng)
    {
        var catalog = ItemsFor(player);
        bool keepA = rng.Next(2) == 0;
        var chosen = keepA ? a : b;
        if (catalog.ByHash(chosen.TypeHash) is not { } baseType || SentinelItems.DroneOf(catalog, chosen) is not { } drone) return (null, keepA, null);
        byte level = CoreLevel(a.ItemLevel, b.ItemLevel);
        var (baseChance, tierChance, addChance) = PowerCoreOutcome(kind);
        string? note = null;

        // A special base: a Cryptic, Primeval or Ancient Sentinel of the same type the item level allows.
        Item shell = chosen;
        if (rng.Next(100) < baseChance)
        {
            var specials = SentinelItems.Drones.Values.Where(d => d.Crafted && d.Type == drone.Type && d.BaseId != baseType.Id
                && SentinelTables318.Bases.FirstOrDefault(x => x.Id == d.BaseId) is { } b318 && b318.DropLevel <= level
                && catalog.Find(d.BaseId) is { Supported: true }).ToList();
            if (specials.Count > 0)
            {
                var special = specials[rng.Next(specials.Count)];
                var specialType = catalog.Find(special.BaseId)!;
                shell = ItemCatalog.Create(specialType, random: rng) with { Quality = chosen.Quality };
                baseType = specialType;
                drone = special;
                note = "a special base";
            }
        }
        string[] tags = SentinelItems.TagsOf(baseType.Id) ?? ["default"];

        var prefixes = new List<(ItemMod Mod, ModCatalog.Mod Def, SentinelTables318.Affix Affix)>();
        var suffixes = new List<(ItemMod Mod, ModCatalog.Mod Def, SentinelTables318.Affix Affix)>();
        foreach (var item in new[] { a, b })
            foreach (var m in SentinelItems.ModsOf(item, catalog.Mods))
            {
                if (m.Section != ModSection.Explicit || catalog.Mods.ByHash(m.Hash) is not { } def || !Affixes.TryGetValue(def.Id, out var affix)) continue;
                if (SentinelItems.WeightFor(affix, tags) <= 0 && Special(affix) <= 0) continue;
                (affix.Prefix ? prefixes : suffixes).Add((m, def, affix));
            }

        var families = new HashSet<int>();
        var chosenMods = new List<(ItemMod Mod, bool Prefix)>();
        void Pick(List<(ItemMod Mod, ModCatalog.Mod Def, SentinelTables318.Affix Affix)> pool, bool prefix)
        {
            int count = Math.Min(3, Count(pool.Count, rng));
            Shuffle(pool, rng);
            int picked = 0;
            foreach (var (mod, def, _) in pool)
            {
                if (picked >= count) break;
                if (def.Families.Any(families.Contains) || chosenMods.Any(c => c.Mod.Hash == mod.Hash)) continue;
                foreach (int f in def.Families) families.Add(f);
                chosenMods.Add((mod with { Section = ModSection.Explicit }, prefix));
                picked++;
            }
        }
        if (rng.Next(2) == 0) { Pick(prefixes, true); Pick(suffixes, false); }
        else { Pick(suffixes, false); Pick(prefixes, true); }

        // A tier upgrade: one modifier becomes its family's next tier (3.18.0 tiers are numbered ids).
        if (rng.Next(100) < tierChance)
        {
            var upgradable = chosenMods.Select((c, i) => (c, i)).Where(p => NextTier(catalog, p.c.Mod, tags, level) is not null).ToList();
            if (upgradable.Count > 0)
            {
                var (c, i) = upgradable[rng.Next(upgradable.Count)];
                var next = NextTier(catalog, c.Mod, tags, level)!;
                chosenMods[i] = (next.Roll(ModSection.Explicit, rng), c.Prefix);
                note = Join(note, "a modifier's tier was upgraded");
            }
        }

        // An added modifier: one more 3.18.0 affix (or a special Sentinel modifier) where a side has room.
        if (rng.Next(100) < addChance)
        {
            int pre = chosenMods.Count(c => c.Prefix), suf = chosenMods.Count - pre;
            var pool = new List<(ModCatalog.Mod Mod, bool Prefix, int Weight)>();
            foreach (var affix in SentinelTables318.Affixes)
            {
                int weight = SentinelItems.WeightFor(affix, tags);
                if (weight <= 0) weight = Special(affix);
                if (weight <= 0 || affix.Level > level || (affix.Prefix ? pre : suf) >= 3) continue;
                if (catalog.Mods.ById(affix.Id) is not { } def || def.Families.Any(families.Contains)) continue;
                pool.Add((def, affix.Prefix, weight));
            }
            if (Weighted(pool, e => e.Weight, rng) is { } add)
            {
                chosenMods.Add((add.Mod.Roll(ModSection.Explicit, rng), add.Prefix));
                note = Join(note, "a modifier was added");
            }
        }

        var explicits = chosenMods.OrderBy(c => c.Prefix ? 0 : 1).Select(c => c.Mod).ToList();
        int prefixCount = chosenMods.Count(c => c.Prefix), suffixCount = chosenMods.Count - prefixCount;
        var rarity = explicits.Count == 0 ? ItemRarity.Normal
            : prefixCount <= 1 && suffixCount <= 1 ? ItemRarity.Magic : ItemRarity.Rare;
        var implicits = shell.Mods.Where(m => m.Section is ModSection.Implicit or ModSection.Enchant).ToList();
        var made = SentinelItems.WithMods(shell with
        {
            ItemLevel = level,
            Rarity = rarity,
            Identified = true,
            NameWords = rarity == ItemRarity.Rare ? RollsFor(player).RareName(baseType, rng) : [],
            CustomName = null,
            Note = null,
        }, [.. implicits, .. explicits], catalog.Mods);
        int max = SentinelItems.MaxCharges(made, catalog.Mods, drone);
        return (SentinelItems.WithCharges(made, max, max), keepA, note);
    }

    static int Special(SentinelTables318.Affix affix)
    {
        foreach (var (tag, weight) in affix.Weights)
            if (tag == "special_sentinel_mod") return weight;
        return 0;
    }

    /// <summary>The next tier of a 3.18.0 Sentinel affix ("SentinelCastSpeed2" after "SentinelCastSpeed1") the base and
    /// item level allow, or null.</summary>
    static ModCatalog.Mod? NextTier(ItemCatalog catalog, ItemMod mod, string[] tags, int level)
    {
        if (catalog.Mods.ByHash(mod.Hash) is not { } def) return null;
        int digits = def.Id.Length;
        while (digits > 0 && char.IsAsciiDigit(def.Id[digits - 1])) digits--;
        if (digits == def.Id.Length || !int.TryParse(def.Id[digits..], out int tier)) return null;
        string next = def.Id[..digits] + (tier + 1).ToString(CultureInfo.InvariantCulture);
        return Affixes.TryGetValue(next, out var affix) && affix.Level <= level && SentinelItems.WeightFor(affix, tags) > 0
            ? catalog.Mods.ById(next) : null;
    }

    /// <summary>Two items of one class into one (3.18.0 recombinator): a random input's base, every explicit modifier of
    /// both inputs on offer without restriction (drop-only, influenced and other bases' modifiers too, all counted;
    /// crafted and fractured ones keep their status), a chance of a tier move and of a recombinator-only modifier. A
    /// corrupted or mirrored input makes the result so.</summary>
    static (Item? Made, bool KeepA, string? Note) CombineItems(Player player, Item a, Item b, Random rng)
    {
        var catalog = ItemsFor(player);
        var rolls = RollsFor(player);
        bool keepA = rng.Next(2) == 0;
        var chosen = keepA ? a : b;
        if (catalog.ByHash(chosen.TypeHash) is not { } baseType) return (null, keepA, null);
        byte level = RecombinedLevel(a.ItemLevel, b.ItemLevel);
        string? note = null;
        var (prefixCap, suffixCap) = rolls.RareMaxAffixes(chosen);

        var prefixes = new List<(ItemMod Mod, ModCatalog.Mod Def, bool Fractured)>();
        var suffixes = new List<(ItemMod Mod, ModCatalog.Mod Def, bool Fractured)>();
        foreach (var item in new[] { a, b })
        {
            var fractured = item.FracturedIndexes();
            for (int i = 0; i < item.Mods.Count; i++)
            {
                var m = item.Mods[i];
                if (m.Section != ModSection.Explicit || catalog.Mods.ByHash(m.Hash) is not { } def) continue;
                if (def.GenerationType == 1) prefixes.Add((m, def, fractured.Contains(i)));
                else if (def.GenerationType == 2) suffixes.Add((m, def, fractured.Contains(i)));
            }
        }

        var families = new HashSet<int>();
        var picked = new List<(ItemMod Mod, ModCatalog.Mod Def, bool Fractured)>();
        void Pick(List<(ItemMod Mod, ModCatalog.Mod Def, bool Fractured)> pool, int cap)
        {
            int count = Math.Min(cap, Count(pool.Count, rng));
            Shuffle(pool, rng);
            int taken = 0;
            foreach (var e in pool)
            {
                if (taken >= count) break;
                // 3.18.0 kept crafted modifiers as they were (six on one ring) and any number of essence-only ones.
                if (e.Def.Families.Any(families.Contains) || picked.Any(p => p.Mod.Hash == e.Mod.Hash)) continue;
                foreach (int f in e.Def.Families) families.Add(f);
                picked.Add((e.Mod with { Section = ModSection.Explicit }, e.Def, e.Fractured));
                taken++;
            }
        }
        if (rng.Next(2) == 0) { Pick(prefixes, prefixCap); Pick(suffixes, suffixCap); }
        else { Pick(suffixes, suffixCap); Pick(prefixes, prefixCap); }

        // A tier move: one ordinary modifier one tier up or down in its group, as rollable on the base.
        if (rng.Next(100) < RecombinatorOutcome.Tier)
        {
            var movable = picked.Select((p, i) => (p, i)).Where(x => !x.p.Fractured && x.p.Def.Domain == baseType.ModDomain
                && x.p.Def.WeightFor(baseType.Tags) > 0).ToList();
            if (movable.Count > 0)
            {
                var (p, i) = movable[rng.Next(movable.Count)];
                var tiers = catalog.Mods.All.Where(m => m.Domain == p.Def.Domain && m.GenerationType == p.Def.GenerationType
                    && m.ModType == p.Def.ModType && m.Families.SequenceEqual(p.Def.Families) && m.WeightFor(baseType.Tags) > 0
                    && m.Level <= level).OrderBy(m => m.Level).ToList();
                int at = tiers.FindIndex(m => m.Hash == p.Def.Hash);
                int to = at + (rng.Next(2) == 0 ? 1 : -1);
                if (at >= 0 && to >= 0 && to < tiers.Count)
                {
                    picked[i] = (tiers[to].Roll(ModSection.Explicit, rng), tiers[to], false);
                    note = to > at ? "a modifier's tier went up" : "a modifier's tier went down";
                }
            }
        }

        // A recombinator-only modifier for the class (and the base's defence for gloves and boots).
        if (rng.Next(100) < RecombinatorOutcome.Special && SpecialMods(baseType) is { Count: > 0 } specials)
        {
            var options = specials.Select(id => catalog.Mods.ById(id)).OfType<ModCatalog.Mod>()
                .Where(m => !picked.Any(p => p.Def.Hash == m.Hash)).ToList();
            if (options.Count > 0)
            {
                var special = options[rng.Next(options.Count)];
                bool prefix = special.GenerationType == 1;
                int side = picked.Count(p => (p.Def.GenerationType == 1) == prefix);
                // Only into an open affix: it never takes an ordinary modifier's place.
                if (side < (prefix ? prefixCap : suffixCap) && !special.Families.Any(families.Contains))
                {
                    picked.Add((special.Roll(ModSection.Explicit, rng), special, false));
                    note = "a recombinator-only modifier was added";
                }
            }
        }

        var fracturedKept = picked.Where(p => p.Fractured).Select(p => p.Mod).ToList();
        var explicits = fracturedKept.Concat(picked.Where(p => !p.Fractured).Select(p => p.Mod)).ToList();
        int prefixCount = picked.Count(p => p.Def.GenerationType == 1), suffixCount = picked.Count - prefixCount;
        var rarity = explicits.Count == 0 ? ItemRarity.Normal
            : prefixCount <= 1 && suffixCount <= 1 && explicits.Count <= 2 ? ItemRarity.Magic : ItemRarity.Rare;
        // The chosen base keeps what is not an explicit: implicits, enchantments and a Scourged item's Scourge modifiers.
        var implicits = chosen.Mods.Where(m => m.Section is ModSection.Implicit or ModSection.Enchant or ModSection.Scourge).ToList();
        IReadOnlyList<uint> words = rarity == ItemRarity.Rare
            ? chosen.Rarity == ItemRarity.Rare && chosen.NameWords.Count > 0 && rng.Next(2) == 0 ? chosen.NameWords : rolls.RareName(baseType, rng)
            : [];
        var made = chosen with
        {
            ItemLevel = level,
            Rarity = rarity,
            Identified = true,
            Corrupted = a.Corrupted || b.Corrupted,
            Mirrored = a.Mirrored || b.Mirrored,
            FracturedCount = (byte)fracturedKept.Count,
            Foreseeing = false,
            Intangibility = 0,
            ForeseeSeed = 0,
            Note = null,
            SkinTransferSource = null,
            Mods = [.. implicits, .. explicits],
            NameWords = words,
            CustomName = null,
        };
        return (made, keepA, note);
    }

    /// <summary>The recombinator-only modifiers a base may get (wiki, List of recombinator-only modifiers).</summary>
    static List<string> SpecialMods(ItemCatalog.BaseType type)
    {
        bool Has(params string[] tags) => tags.Any(type.Tags.Contains);
        bool armour = Has("str_armour", "str_dex_armour", "str_int_armour");
        bool evasion = Has("dex_armour", "str_dex_armour", "dex_int_armour");
        bool energy = Has("int_armour", "str_int_armour", "dex_int_armour");
        const string P = "RecombinatorSpecial";
        bool twoHand = type.Class is "Bow" or "Staff" or "Warstaff" or "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace";
        string hands = twoHand ? "2H" : "1H";
        var mods = new List<string>();
        switch (type.Class)
        {
            case "Ring": mods.AddRange([P + "MaximumEnduranceCharge", P + "MaximumFrenzyCharge", P + "MaximumPowerCharge"]); break;
            case "Belt": mods.Add(P + "MagicUtilityFlaskEffect"); break;
            case "Amulet": mods.Add(P + "AuraEffect"); break;
            case "Quiver": mods.Add(P + "MarkEffect"); break;
            case "Helmet": mods.AddRange([P + "AllFireDamageCanShock", P + "AllColdDamageCanIgnite", P + "AllLightningDamageCanFreeze"]); break;
            case "Gloves":
                if (armour) mods.Add(P + "SupportedByLevelFourEmpower");
                if (evasion) mods.Add(P + "SupportedByLevelFourEnhance");
                if (energy) mods.Add(P + "SupportedByLevelFourEnlighten");
                break;
            case "Boots":
                if (armour) mods.Add(P + "FireDamageToAttacksPerStrength");
                if (evasion) mods.Add(P + "ColdDamageToAttacksPerDexterity");
                if (energy) mods.Add(P + "LightningDamageToAttacksPerIntelligence");
                break;
            case "Body Armour":
                mods.AddRange(new[] { "MinionInstability", "ResoluteTechnique", "BloodMagic", "PainAttunement", "ElementalEquilibrium",
                    "IronGrip", "PointBlank", "Acrobatics", "GhostReaver", "VaalPact", "ElementalOverload", "AvatarOfFire", "EldritchBattery",
                    "AncestralBond", "CrimsonDance", "PerfectAgony", "Runebinder", "MortalConviction", "CallToArms", "TheAgnostic", "SupremeEgo",
                    "TheImpaler", "Doomsday", "LetheShade1", "GhostDance", "VersatileCombatant", "Magebane", "Solipsism", "DivineShield",
                    "IronWill" }.Select(k => P + "Keystone" + k));
                break;
            default:
                if (!WeaponClasses.Contains(type.Class) || type.Class == "Quiver") break;
                mods.Add(P + "TriggerSkillsDoubleDamage");
                if (type.Class is "Wand" or "Sceptre" or "Rune Dagger" or "Staff" or "Warstaff") mods.Add(P + "ArcaneSurgeEffect" + hands);
                if (type.Class is "Bow" or "Claw" or "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword" or "One Hand Axe" or "Two Hand Axe")
                    mods.Add(P + "OnslaughtEffect" + hands);
                if (type.Class is not ("Bow" or "Wand")) mods.Add(P + "IncreasedDamageVsWarcryTauntedEnemies" + hands);
                break;
        }
        return mods;
    }

    /// <summary>A Power Core's Sentinel's item level: the inputs' average (rounded down) plus two, at most the higher
    /// input's. No 3.18 source gives the Sentinels' own rule; this is the mod's since 0.2.</summary>
    static byte CoreLevel(byte a, byte b) => (byte)Math.Clamp(Math.Min(Math.Max(a, b), (a + b) / 2 + 2), 1, 100);

    /// <summary>A Recombinator's item level: the inputs' average (rounded down), as before 3.30 (poewiki, Recombinator).</summary>
    static byte RecombinedLevel(byte a, byte b) => (byte)Math.Clamp((a + b) / 2, 1, 100);

    static int Count(int offered, Random rng)
    {
        var chances = CountChances[Math.Min(offered, CountChances.Length - 1)];
        double roll = rng.NextDouble(), sum = 0;
        for (int i = 0; i < chances.Length; i++)
            if (roll < (sum += chances[i])) return i;
        return chances.Length - 1;
    }

    static void Shuffle<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    static T? Weighted<T>(List<T> pool, Func<T, int> weight, Random rng) where T : struct
    {
        long total = pool.Sum(e => (long)weight(e));
        if (total <= 0) return null;
        long pick = rng.NextInt64(total);
        foreach (var e in pool)
            if ((pick -= weight(e)) < 0) return e;
        return null;
    }

    static string Join(string? a, string b) => a is null ? b : a + ", " + b;
}
