using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.AfflictionRelics;

/// <summary>Affliction Relics: That Which Was Taken and the Wildwood charms come back as natural drops.
/// <para>That Which Was Taken: the server already makes the jewel as the league did (four random Wildwood charm
/// modifiers, one per group, tiers up to its item level: UniqueCatalog.Create), but world.db keeps it encounter-only,
/// without a jewel limit: it comes only from the King in the Mists, together with The Light of Meaning. A runtime unique
/// overlay also puts it in the global unique pool (jewel uniques) with its own weight, limited to one socketed copy,
/// optionally from a minimum area level.</para>
/// <para>Charms: the three bases (Ursine, Lupine, Corvine) are independent-chance drop overlays on kills, chests and
/// strongboxes (a kill's chance scales with its item quantity). The drop engine rolls no rarity for the AnimalCharm class,
/// so each charm that drops plain is made magic here, from its base's attribute pool up to its item level: one modifier
/// as in Affliction, or, with this mod's own option charmTwoModifiers, one or two (one prefix and/or one suffix).</para>
/// The host removes the overlays and the hooks when the mod unloads: the game data's own state is back.</summary>
public sealed class AfflictionRelicsMod : IMod
{
    public const string TwwtName = "That Which Was Taken";
    public const string TwwtBase = "Metadata/Items/Jewels/JewelStr";
    /// <summary>The item level world.db gives it (the King in the Mists' drops).</summary>
    const byte TwwtItemLevel = 83;

    public const string CharmClass = "AnimalCharm";
    public static readonly string[] CharmBases =
    [
        "Metadata/Items/AnimalCharms/StrAnimalCharm", // Ursine Charm
        "Metadata/Items/AnimalCharms/DexAnimalCharm", // Lupine Charm
        "Metadata/Items/AnimalCharms/IntAnimalCharm", // Corvine Charm
    ];

    public sealed record Choices(bool EnableTWWT, double TwwtDropWeight, int TwwtMinAreaLevel, double TwwtDropChance,
        bool EnableCharms, double CharmDropRate, int CharmMinAreaLevel, bool ExcludeInertModifiers, bool CharmTwoModifiers = true);

    string _status = "not loaded";

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        var choices = mod.Settings<Choices>();
        var lines = new List<string>();

        if (!choices.EnableTWWT)
            lines.Add("That Which Was Taken: off");
        else
        {
            var stock = GameDataCatalog.Uniques.FirstOrDefault(d =>
                d.Name.Equals(TwwtName, StringComparison.Ordinal) && d.BaseTypeId.Equals(TwwtBase, StringComparison.Ordinal));
            if (stock is null) mod.Log($"{TwwtName} is not in world.db: the mod's own definition is used");
            var definition = Twwt(stock, choices);
            int floor = definition.MinDropLevel ?? TwwtGameDataFloor;
            UniqueCatalog.RegisterOverlay(id, definition, choices.TwwtDropWeight, choices.TwwtDropWeight);
            lines.Add($"{TwwtName}: drops with weight {choices.TwwtDropWeight:0.#####}, " +
                      $"from area level {floor}" +
                      ", limited to 1" +
                      (choices.TwwtDropChance > 0 ? $", and {choices.TwwtDropChance:0.####%} a kill, chest or strongbox" : ""));
            if (choices.TwwtDropChance > 0) DropPoolOverlays.Register(id, TwwtEntry(choices with { TwwtMinAreaLevel = floor }));
        }

        if (!choices.EnableCharms)
            lines.Add("Charms: off");
        else
        {
            DropPoolOverlays.RegisterRange(id, CharmEntries(choices));
            bool two = choices.CharmTwoModifiers;
            GameEvents.Drops.Add(id, roll => roll.AddTransform(list => MakeCharmsMagic(list, Game.RollsFor(roll.Player), Random.Shared, two)));
            GameEvents.ChestDrops.Add(id, (player, kind, chest, list) => MakeCharmsMagic(list, Game.RollsFor(player), Random.Shared, two));
            lines.Add($"Charms: {choices.CharmDropRate:0.####%} a kill, chest or strongbox (kills x item quantity), " +
                      (choices.CharmMinAreaLevel > 0 ? $"from area level {choices.CharmMinAreaLevel}" : "at any area level") +
                      (two ? ", magic with 1-2 modifiers (this mod's option)" : ", magic with 1 modifier"));
        }

        if (choices.ExcludeInertModifiers && (choices.EnableCharms || choices.EnableTWWT))
        {
            var inert = InertCharmMods(Program.Items.Mods);
            foreach (var m in inert) ModCatalog.RegisterOverlay(id, Retired(m));
            lines.Add($"{inert.Count} charm modifiers the server does not implement are left out of new rolls");
        }

        _status = string.Join("; ", lines);
        mod.Log(_status);

        GameEvents.Command(id, "afflictionrelics", "/afflictionrelics (Affliction Relics: what is on, and That Which Was Taken's drop weight here)",
            async (player, args) =>
            {
                var drops = Game.DropsFor(player);
                string here = "";
                if (choices.EnableTWWT && Game.UniquesFor(player).All.FirstOrDefault(d => d.Name == TwwtName) is { } def)
                {
                    int level = Game.MapRunOf(player) is { Area.Level: > 0 } map
                        ? map.Area.Level : ServerLevels.AreaLevel(player.Layout.Id);
                    here = $"\nHere: weight {drops.UniqueWeight(TwwtName):0.#####}, can drop at area level {level}: " +
                           (drops.IsDropEligibleUnique(def, level) ? "yes" : "no");
                }
                await player.Commands!.Reply($"Affliction Relics: {_status.Replace("; ", "\n")}{here}");
            });

        GameEvents.Command(id, "wildwood", "/wildwood [remove] (Affliction Relics: become a Wildwood Primalist, whose tree has the three Charm Sockets; remove: leave it)",
            async (player, args) =>
            {
                if (player.Closed || player.LeavingArea || Game.HardcoreProgressBlocked(player)) return;
                if (args.Length == 0)
                    await OfferWildwood(player);
                else if (args.Length == 1 && args[0].Equals("remove", StringComparison.OrdinalIgnoreCase))
                    await LeaveWildwood(player);
                else
                    await player.Commands!.Reply("Usage: /wildwood [remove]");
            });
    }

    /// <summary>The Azmeri flags the client reads for the Wildwood Primalist: its class flag (the row's unlock) and the four
    /// point flags that give its tree its eight points (as LocalExile-Mods' gm-commands sets them).</summary>
    public static readonly string[] PrimalistFlags =
        ["AzmeriArePrimalist", "PrimalistPassivePoints1", "PrimalistPassivePoints2", "PrimalistPassivePoints3", "PrimalistPassivePoints4"];

    /// <summary>The other Wildwood classes' class flags (gm-commands' /descendancy sets them). The mod only reads them:
    /// /wildwood refuses while one is on, as the client's handling of two Azmeri classes at once is unknown.</summary>
    static readonly string[] OtherWildwoodClassFlags = ["AzmeriAreWarden", "AzmeriAreVoodooShaman"];

    static byte PrimalistRow() =>
        Game.Descendancies.Rows.FirstOrDefault(r => DescendancyCatalog.UnlockFlag(r.Index) == PrimalistFlags[0])?.Index
        ?? throw new InvalidOperationException("the Descendancy data has no Wildwood Primalist row");

    /// <summary>Unlocks the Wildwood Primalist for this character and opens the game's own Descendancy class selector on
    /// it: the player confirms there, the area reloads, and the tree shows its eight points and Charm Sockets.</summary>
    static async Task OfferWildwood(Player player)
    {
        byte row = PrimalistRow();
        if (player.Character.DescendancyRow == row)
        {
            await player.Commands!.Reply("You are a Wildwood Primalist: allocate its Charm Sockets in the passive tree " +
                "(ascendancy view), then place charms in them. /wildwood remove leaves it.");
            return;
        }
        if (player.Character.DescendancyNodes.Count > 0)
        {
            string current = Game.Descendancies.Rows.FirstOrDefault(r => r.Index == player.Character.DescendancyRow)?.Name ?? "another class";
            await player.Commands!.Reply($"Your second ascendancy layer is {current} with allocated passives: refund them first, " +
                "then /wildwood again (the Primalist takes its place).");
            return;
        }
        if (OtherWildwoodClassFlags.Any(player.Character.HasQuestFlag))
        {
            await player.Commands!.Reply("This character has another Wildwood class (Warden or Voodoo Shaman). Clear it first " +
                "(gm-commands: /descendancy none), then /wildwood again. Nothing was changed.");
            return;
        }
        // Only the Primalist's own flags: closing the selector, or /wildwood remove, leaves the character as it was apart
        // from the Primalist.
        await Game.SetQuestFlags(player, PrimalistFlags);
        if (player.Closed || player.LeavingArea || Game.HardcoreProgressBlocked(player)
            || !PrimalistFlags.All(player.Character.HasQuestFlag)) return;
        await Game.OpenDescendancySelector(player, row);
        await player.Commands!.Reply("Choose the Wildwood Primalist in the window that opened. The area reloads with its tree: " +
            "eight points of its own; the path to all three Charm Sockets takes all eight.");
    }

    /// <summary>Leaves the Wildwood Primalist: no second ascendancy layer (its passives go, charms in its sockets go back to
    /// the inventory as the game does with unallocated sockets), the Primalist flags off, and the area reloads.</summary>
    static async Task LeaveWildwood(Player player)
    {
        byte row = PrimalistRow();
        if (player.Character.DescendancyRow != row)
        {
            // Closing the selector leaves the saved unlock in place. Revoke that offer without
            // touching the current layer, its passives, or any other selector.
            if (!PrimalistFlags.All(player.Character.HasQuestFlag))
            {
                await player.Commands!.Reply("You are not a Wildwood Primalist.");
                return;
            }
            if (player.Character.OfferedDescendancyRow == row)
            {
                player.Character.OfferedDescendancyRow = 0;
                player.Character.OfferedDescendancyArea = 0;
            }
            await Game.SetQuestFlags(player, PrimalistFlags, on: false);
            await player.Commands!.Reply("Removed the Wildwood Primalist unlock. Your current class is unchanged.");
            return;
        }
        // Row 0 (no second layer): Game.SelectDescendancy takes only an offered row, so clearing the layer goes through
        // SelectDescendancyForDevelopment, as gm-commands' /descendancy none does. Stopped after this line, the character
        // has no layer and keeps the Primalist flags: /wildwood offers it again.
        try { Game.SelectDescendancyForDevelopment(player, 0); }
        catch (PassiveProgressConflictException)
        {
            await player.Commands!.Reply("Your passive tree changed in another connection. Reconnect before trying again.");
            return;
        }
        await Game.SetQuestFlags(player, PrimalistFlags, on: false);
        await player.Commands!.Reply("You left the Wildwood Primalist. Reloading the area.");
        await Game.ChangeArea(player, Game.AscendancyReload(player), "afflictionrelics: Wildwood Primalist left");
    }

    /// <summary>The definition the overlay publishes: world.db's own (or a new one), dropping, limited to 1, at least
    /// <see cref="Choices.TwwtMinAreaLevel"/> when set. No modifiers are listed: the server rolls them on creation.</summary>
    public static UniqueCatalog.Definition Twwt(UniqueCatalog.Definition? stock, Choices choices) =>
        (stock ?? new UniqueCatalog.Definition(TwwtName, TwwtBase, [], ItemLevel: TwwtItemLevel)) with
        {
            EncounterOnly = false,
            JewelLimit = 1,
            MinDropLevel = Math.Max(TwwtGameDataFloor, Math.Max(choices.TwwtMinAreaLevel, stock?.MinDropLevel ?? 0)),
        };

    /// <summary>Charm modifiers (Mods.dat domain 35) are the pool of both charms and That Which Was Taken.</summary>
    public const int CharmDomain = 35;

    /// <summary>A domain no base type rolls from: a retired modifier keeps its row, hash and stats, so items that have it
    /// keep it as it is, but no roll (drop, That Which Was Taken, currency) can pick it.</summary>
    public const int RetiredDomain = -CharmDomain;

    /// <summary>The charm stats no server code reads, in LocalExile 0.7.3-beta and in its main branch of 2026-12-11: a
    /// modifier with one of them does nothing. Four stats main implements are not listed (flask charges from enemies with
    /// ailments, Guardian's no charges, Link beam ailments, corpse life), so their modifiers roll.</summary>
    public static readonly HashSet<string> InertStats = new(StringComparer.Ordinal)
    {
        "attack_chance_to_maim_on_hit_%_vs_blinded_enemies",
        "banner_skills_reserve_no_mana",
        "berserker_warcry_grant_X_rage_per_5_power_while_less_than_25_rage",
        "critical_strike_multiplier_+_vs_burning_enemies",
        "guardian_with_5_nearby_allies_you_and_allies_have_onslaught",
        "hits_ignore_enemy_monster_physical_damage_reduction_if_blocked_in_past_20_seconds",
    };

    public static List<ModCatalog.Mod> InertCharmMods(ModCatalog mods) =>
        [.. mods.All.Where(m => m.Domain == CharmDomain && m.Stats.Any(s => InertStats.Contains(s.Name)))];

    public static ModCatalog.Mod Retired(ModCatalog.Mod mod) => mod with { Domain = RetiredDomain, SpawnWeights = [] };

    /// <summary>That Which Was Taken's own drop level in the game data (unique_drop_levels), the extra chance's floor.</summary>
    const int TwwtGameDataFloor = 20;

    /// <summary>The optional extra source: <see cref="Choices.TwwtDropChance"/> a kill (times its item quantity), chest or
    /// strongbox, besides the jewel unique pool, from its minimum area level. The drop engine makes it from the overlay
    /// definition, so it rolls its four modifiers at the drop's item level like any other copy.</summary>
    public static DropPoolEntry TwwtEntry(Choices choices) => new(DropPoolCategory.General, TwwtName, 0)
    {
        Chance = choices.TwwtDropChance,
        MinAreaLevel = Math.Max(TwwtGameDataFloor, choices.TwwtMinAreaLevel),
        Sources = DropSourceMask.MonsterKill | DropSourceMask.Container | DropSourceMask.Strongbox,
    };

    /// <summary>One independent-chance overlay per charm base: together <see cref="Choices.CharmDropRate"/> a kill (times its
    /// item quantity), chest or strongbox, from <see cref="Choices.CharmMinAreaLevel"/> when set.</summary>
    public static List<DropPoolEntry> CharmEntries(Choices choices) =>
        [.. CharmBases.Select(b => new DropPoolEntry(DropPoolCategory.General, b, 0)
        {
            Chance = choices.CharmDropRate / CharmBases.Length,
            MinAreaLevel = Math.Max(1, choices.CharmMinAreaLevel),
            Sources = DropSourceMask.MonsterKill | DropSourceMask.Container | DropSourceMask.Strongbox,
        })];

    /// <summary>Makes every plain charm in <paramref name="drops"/> magic, unidentified, from its base's pool up to its
    /// item level: one modifier, or with <paramref name="twoModifiers"/> one or two (one prefix and/or one suffix, groups
    /// exclusive). Other drops, and charms that already have modifiers, are left as they are.</summary>
    public static void MakeCharmsMagic(List<ItemDrops.Drop> drops, ItemRolls rolls, Random rng, bool twoModifiers = true)
    {
        for (int i = 0; i < drops.Count; i++)
        {
            var d = drops[i];
            if (d.Type.Class != CharmClass || d.Item.Rarity != ItemRarity.Normal || d.Item.Mirrored
                || d.Item.Corrupted || d.Item.Vestigial || d.Item.Mods.Any(m => m.Section == ModSection.Explicit)) continue;
            drops[i] = d with { Item = MagicCharm(d.Item, rolls, rng, twoModifiers) };
        }
    }

    /// <summary>A charm rolled magic: one modifier (the server's own charm rule, as in Affliction), or with
    /// <paramref name="twoModifiers"/> one or two, half each, as a magic item's affix count.</summary>
    /// <remarks>The shape (count, 1) is ItemRolls' fixed affix plan: that many modifiers, at most one prefix and one
    /// suffix. The hooks pass Random.Shared; tests pass their own seeded Random.</remarks>
    public static Item MagicCharm(Item charm, ItemRolls rolls, Random rng, bool twoModifiers = true) =>
        (twoModifiers ? rolls.Roll(charm, ItemRarity.Magic, rng, (rng.Next(1, 3), 1)) : rolls.Roll(charm, ItemRarity.Magic, rng))
            with { Identified = false };
}
