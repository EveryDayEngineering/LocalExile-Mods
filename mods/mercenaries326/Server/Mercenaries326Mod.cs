using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Modules.Mercenary;

namespace LocalExile.Mods.Mercenaries326;

public sealed partial class Mercenaries326Mod : IMod, IDisposable
{
    // Only nodes present on the active Luminary graph.
    static readonly ushort[] LuminaryLifeSmallNodes = [61133, 27123];                 // AscendancyLuminary1, 3 (+15% Life each)
    static readonly ushort[] LuminaryDamageSmallNodes = [35877];                     // AscendancyLuminary5 (+15% Damage)
    static readonly ushort[] LuminaryLinkCastSmallNodes = [63954, 30675];             // AscendancyLuminary2, 4 (+10% Link Cast Speed each)
    static readonly ushort[] AllLuminarySmallNodes = [61133, 63954, 27123, 30675, 35877]; // +5% Light Radius each

    // Areas where mercenaries never spawn even with spawnInAllZones enabled (Twilight Strand & non-combat hubs/test zones).
    static readonly HashSet<string> AlwaysExcludedAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        "1_1_1", // The Twilight Strand (opening tutorial beach)
        "1_Labyrinth_AirlockClean",
        "HeistHub",
        "HeistHubEndless",
        "Menagerie_Hub",
        "DeepwaterHub",
        "CharacterSelect",
        "PersonalHideout",
        "GuildHideout__",
        "VFXTest",
        "BlackTest",
        "PetFlats",
    };

    // Pre-Mud Flats Act 1 combat areas (blocked until character reaches Mud Flats 1_1_3 or beyond).
    static readonly HashSet<string> PreMudFlatsAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        "1_1_2",  // The Coast
        "1_1_2a", // The Tidal Island
    };

    sealed record Settings(
        bool AllowUniqueBodyArmour = true,
        bool SpawnInAllZones = false,
        bool ScaleMapMercenaryLevelToPlayer = false,
        bool EnableNobleBloodDamagePenalty = false,
        bool EnableOathOfFealty = true,
        bool EnableGoldenGlory = true,
        bool EnableLoyalBodyguard = true,
        bool EnableBestowedKnighthood = true,
        bool EnableLegendaryArmsDamageBonus = true,
        bool EnableLuminarySmallNodes = true);

    readonly record struct AreaMeta(
        int Act,
        int AreaLevel,
        bool IsTown,
        bool IsHideout,
        bool IsLabyrinth,
        bool IsVaalArea,
        bool IsPvp,
        bool HasCampaignLeagueChance);

    readonly NativeBridgeProtocol _bridge = new();
    Dictionary<string, AreaMeta> _areas = new(StringComparer.OrdinalIgnoreCase);
    Settings _settings = new();
    volatile bool _disposed;
    Action<string> _log = _ => { };

    public void Load(IModContext mod)
    {
        _log = mod.Log;
        _settings = mod.Settings<Settings>();
        _areas = LoadAreas();

        string id = mod.Manifest.Id;

        GameEvents.PlayerStatSources.Add(id, ApplyPlayerStats);
        GameEvents.CompanionRules.Add(id, ApplyCompanionRules);
        GameEvents.CompanionEquip.Add(id, ApplyCompanionEquip);
        GameEvents.EncounterSpawn.Add(id, ApplyEncounterSpawn);
        GameEvents.MercenaryEncounterSpawned.Add(id, OnEncounterSpawned);
        GameEvents.MercenaryDuelResolved.Add(id, OnDuelResolved);
        GameEvents.RulesetAction(NativeBridgeProtocol.HostRulesetId).Add(id, (player, payload) =>
            _bridge.HandleAsync(player, payload, RefreshState, RequestExile));
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving);

        GameEvents.Command(id, "merc326",
            "/merc326 [status | hire [join|reserve] | exile [replace <attr>] | equip [1-3]] (3.26 Mercenaries status & vanilla client fallbacks)",
            HandleCommand);

        // Immediately apply updated stats and push state to already-connected players (e.g. on hot reload / setting change).
        NotifyOnlinePlayers(enabled: true);

        mod.Log($"loaded (uniqueBodyArmour={_settings.AllowUniqueBodyArmour}, spawnAllZones={_settings.SpawnInAllZones}, " +
                $"nobleBloodPenalty={_settings.EnableNobleBloodDamagePenalty}, oath={_settings.EnableOathOfFealty}, " +
                $"goldenGlory={_settings.EnableGoldenGlory}, bodyguard={_settings.EnableLoyalBodyguard}, " +
                $"knighthood={_settings.EnableBestowedKnighthood}, legendaryArms={_settings.EnableLegendaryArmsDamageBonus}, " +
                $"smallNodes={_settings.EnableLuminarySmallNodes})");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        bool reloading = ModHost.AnyReloading;
        NotifyOnlinePlayers(enabled: false, reloading);
        _bridge.Clear(reloading);
    }

    // ---- Player Stats (always-on 3.26 core + configurable Luminary toggles) ----------------------------------------------------

    Dictionary<uint, int> ApplyPlayerStats(Player player, Dictionary<uint, int> sources)
    {
        var s = _settings;

        // 1. Core 3.26 Mercenary unlock (always active for all classes & ascendancies, from level 1)
        EnsureAtLeast(sources, Stat.CanHaveActiveMercenaryFollower, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueRing, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueAmulet, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueBelt, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueHelmet, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueBoots, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueGloves, 1);
        EnsureAtLeast(sources, Stat.MercenaryCanUseUniqueWeaponsShieldsAndQuivers, 1);

        // 2. Noble Blood -30% less Mercenary & Minion Damage penalty (off by default for 3.26 parity)
        if (s.EnableNobleBloodDamagePenalty)
        {
            EnsureAtMost(sources, Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalFromLuminary, -30);
        }
        else if (sources.TryGetValue(Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalFromLuminary, out int pen) && pen < 0)
        {
            sources[Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalFromLuminary] = 0;
        }

        // 3. Oath of Fealty: 50% less Link cost, infinite attachment duration, no owner death on linked mercenary death
        if (s.EnableOathOfFealty)
        {
            EnsureAtMost(sources, Stat.LinkSkillCostPlusPctFinal, -50);
            EnsureAtLeast(sources, Stat.LinkSkillHaveInfiniteAttachmentDuration, 1);
            EnsureAtLeast(sources, Stat.ObjectsLinkedToYourPermanenetMercenariesDoNotDieWhenTheyDie, 1);
        }

        // 4. Golden Glory: Additive Light Radius modifiers apply to Link Skill buff effect on permanent mercenary
        if (s.EnableGoldenGlory)
        {
            EnsureAtLeast(sources, Stat.LightRadiusAdditiveModifiersApplyToBuffEffectOfLinkSkillsIfLinkTargetIsYourPermanentMercenary, 1);
        }

        // 5. Loyal Bodyguard: 20% hit damage taken from nearest permanent mercenary if higher life; 40% recoup if lower life
        if (s.EnableLoyalBodyguard)
        {
            EnsureAtLeast(sources, Stat.DamageRemovedFromYourNearestPermanentMercenaryBeforeLifeOrEsPctIfTheirCurrentLifeIsHigherThanYours, 20);
            EnsureAtLeast(sources, Stat.PermanenetMercenaryDamageTakenRecoupedAsLifePctIfLifeLowerThanParentsLife, 40);
        }

        // 6. Bestowed Knighthood: +50% non-curse aura effect & 100% chance to taunt on hit
        if (s.EnableBestowedKnighthood)
        {
            EnsureAtLeast(sources, Stat.PermanenetMercenaryNonCurseAuraEffectPlusPct, 50);
            EnsureAtLeast(sources, Stat.PermanenetMercenaryChanceToTauntOnHitPct, 100);
        }

        // 7. Legendary Arms: +8% more Mercenary & Minion damage per equipped unique item
        if (s.EnableLegendaryArmsDamageBonus)
        {
            EnsureAtLeast(sources, Stat.PermanenetMercenaryDamagePlusPctFinalAndMinionDamagePlusPctFinalPerEquippedUnique, 8);
        }

        // 8. Five Luminary small nodes (+30% Life, +15% Damage, +20% Link Cast Speed, +25% Light Radius).
        // Subtract any already-allocated Luminary small nodes so Luminary Scions do not double-stack while preserving gear/tree bonuses.
        if (s.EnableLuminarySmallNodes)
        {
            var allocated = player.Character.MainAscendancy.Allocated;
            int missingLife = CountMissing(allocated, LuminaryLifeSmallNodes);
            int missingDamage = CountMissing(allocated, LuminaryDamageSmallNodes);
            int missingLinkCast = CountMissing(allocated, LuminaryLinkCastSmallNodes);
            int missingLight = CountMissing(allocated, AllLuminarySmallNodes);

            if (missingLife > 0)
                AddStat(sources, Stat.PermanenetMercenaryMaximumLifePlusPctAndMinionMaximumLifePlusPct, missingLife * 15);
            if (missingDamage > 0)
                AddStat(sources, Stat.PermanenetMercenaryDamagePlusPctAndMinionDamagePlusPct, missingDamage * 15);
            if (missingLinkCast > 0)
                AddStat(sources, Stat.LinkSkillCastSpeedPlusPct, missingLinkCast * 10);
            if (missingLight > 0)
                AddStat(sources, Stat.LightRadiusPlusPct, missingLight * 5);
        }

        return sources;
    }

    // ---- Companion Rules & Unique Body Armour Equip Hooks ----------------------------------------------------------------------

    static void ApplyCompanionRules(CompanionRuleCheck rules) => rules.CanHavePermanentFollower = true;

    void ApplyCompanionEquip(CompanionEquipCheck check)
    {
        if (check.IsPermanent && (check.EquipmentRow != PlayerInventories.BodyArmour || _settings.AllowUniqueBodyArmour))
            check.AllowUnique = true;
    }

    void ApplyEncounterSpawn(EncounterSpawnRequest request)
    {
        if (request.Vetoed || !string.Equals(request.Kind, "mercenary", StringComparison.OrdinalIgnoreCase)) return;
        var player = request.Player;
        foreach (var entry in GameEvents.GetMercenaryExiledAttributes(player))
            if (entry.RemainingEncounters > 0) request.ExcludeAttributeMask(entry.AttributeMask);

        // Forced encounters include Warrants and guaranteed campaign encounters. Leave their level alone.
        if (request.Force || (!request.Allowed && request.BaselineAllowed)
            || (!_settings.SpawnInAllZones && !_settings.ScaleMapMercenaryLevelToPlayer)) return;
        bool map = Game.MapDevices.IsMapArea(request.AreaHash);
        int level = Math.Clamp((int)request.Level, 1, 100);
        if (map)
        {
            if (!request.Allowed || request.Chance <= 0) return;
            if (_settings.ScaleMapMercenaryLevelToPlayer)
                request.Level = (byte)Math.Clamp(player.Pools.Level, level, 100);
        }

        if (!_settings.SpawnInAllZones || (!map && Program.LeagueFor(player).HardMode)
            || !IsCombatZoneEligibleForAllZoneSpawn(player, request.AreaId, request.AreaHash)) return;
        if (!map)
        {
            // Only relax the stock Act 1/2 and over-level gates. Preserve a zero chance from other sources.
            bool overLevel = !request.BaselineAllowed && player.Pools.Level > level + 10;
            if (!request.Allowed && !overLevel) return;
            if (request.Chance <= 0 && !overLevel && _areas[request.AreaId].Act >= 3) return;
            request.Level = (byte)Math.Clamp(player.Pools.Level, level, Math.Min(100, level + 10));
        }
        request.Allowed = true;
        request.Force = true;
        request.Chance = 100;
    }

    bool IsCombatZoneEligibleForAllZoneSpawn(Player player, string areaId, ushort areaHash)
    {
        if (string.IsNullOrEmpty(areaId) || AlwaysExcludedAreas.Contains(areaId))
            return false;

        if (areaId.Contains("Labyrinth", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!_areas.TryGetValue(areaId, out var meta))
            return false;

        if (meta.IsTown || meta.IsHideout || meta.IsLabyrinth || meta.IsVaalArea || meta.IsPvp)
            return false;

        if (Game.MapDevices.IsMapArea(areaHash))
            return true;

        // Match LocalExile's WorldAreaLeagueChances gating for Act 3+ (excludes labyrinth rooms, side areas, arenas,
        // and non-encounter zones) while allowing Act 1-2 campaign zones from Mud Flats onward for 3.26 parity.
        if (meta.Act >= 3)
            return LeagueChances.Current.ChanceOf(areaId, LeagueChances.Mercenaries, alternate: false).Chance > 0;

        if (!meta.HasCampaignLeagueChance || !IsAct1Or2CampaignArea(areaId))
            return false;

        // Entering The Mud Flats (1_1_3) or any zone beyond The Coast/Tidal Island unlocks all-zone spawning immediately.
        if (IsMudFlatsOrBeyond(areaId))
            return true;

        // Backtracking into The Coast (1_1_2) or The Tidal Island (1_1_2a) is allowed once Mud Flats+ was reached.
        return HasCharacterReachedMudFlats(player);
    }

    static bool IsAct1Or2CampaignArea(string areaId) =>
        areaId.StartsWith("1_1_", StringComparison.OrdinalIgnoreCase)
        || areaId.StartsWith("1_2_", StringComparison.OrdinalIgnoreCase);

    bool IsMudFlatsOrBeyond(string areaId)
    {
        if (AlwaysExcludedAreas.Contains(areaId) || PreMudFlatsAreas.Contains(areaId))
            return false;
        if (areaId.Contains("Labyrinth", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(areaId, "1_1_3", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!_areas.TryGetValue(areaId, out var meta))
            return false;
        if (meta.IsTown || meta.IsHideout || meta.IsLabyrinth || meta.IsVaalArea || meta.IsPvp)
            return false;
        if (meta.Act >= 3)
            return LeagueChances.Current.ChanceOf(areaId, LeagueChances.Mercenaries, alternate: false).Chance > 0;
        if (!meta.HasCampaignLeagueChance || !IsAct1Or2CampaignArea(areaId))
            return false;
        if (meta.Act == 2)
            return true;
        // Act 1 combat areas from Mud Flats (level 4) onward, excluding Twilight Strand / Coast / Tidal Island.
        return meta.Act == 1 && meta.AreaLevel >= 4;
    }

    bool HasCharacterReachedMudFlats(Player player)
    {
        lock (player.Character.Waypoints)
        {
            foreach (string id in player.Character.Visited)
                if (IsMudFlatsOrBeyond(id)) return true;
            foreach (string id in player.Character.Waypoints)
                if (IsMudFlatsOrBeyond(id)) return true;
        }
        return false;
    }

    Task OnPlayerLeaving(Player player, string why)
    {
        _bridge.Remove(player);
        return Task.CompletedTask;
    }

    void NotifyOnlinePlayers(bool enabled, bool reloading = false)
    {
        foreach (var player in Program.InGame.Keys)
        {
            if (player.Closed || player.LeavingArea) continue;
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            if (!reloading) _ = NotifyAsync(player, enabled);
        }
    }

    async Task NotifyAsync(Player player, bool enabled)
    {
        try { await SyncState(player, enabled); }
        catch (Exception) when (player.Closed || player.LeavingArea) { }
        catch (Exception ex) { _log($"Could not sync mercenary state: {ex.Message}"); }
    }

    async Task HandleCommand(Player player, string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            case "help":
                await ReplyStatus(player);
                return;
            case "hire":
                await HandleHireFallback(player, args);
                return;
            case "exile":
                await HandleExileFallback(player, args);
                return;
            case "equip":
                await HandleEquipUniqueBodyArmourFallback(player, args);
                return;
            default:
                await player.Commands!.Reply("Usage: /merc326 [status | hire [join|reserve] | exile [replace <attr>] | equip [1-3]]");
                return;
        }
    }

    Task ReplyStatus(Player player)
    {
        var s = _settings;
        var native = _bridge.StatusOf(player);
        string clientMode = native switch
        {
            NativeBridgeProtocol.ClientStatus.Plugin => "LECE plugin connected",
            NativeBridgeProtocol.ClientStatus.Host => "LECE without mercenaries326 plugin",
            _ => "Vanilla client"
        };
        var entries = ActiveExiles(player);
        string text = string.Join('\n',
            $"3.26 Mercenaries active — {clientMode}",
            $"Exiled ({entries.Length}/{ExileRules.Limit}): {Describe(entries)}",
            $"Settings: uniqueBodyArmour={OnOff(s.AllowUniqueBodyArmour)}, spawnInAllZones={OnOff(s.SpawnInAllZones)}, " +
            $"scaleMapMercenaryLevelToPlayer={OnOff(s.ScaleMapMercenaryLevelToPlayer)}, nobleBloodPenalty={OnOff(s.EnableNobleBloodDamagePenalty)}, oathOfFealty={OnOff(s.EnableOathOfFealty)}, " +
            $"goldenGlory={OnOff(s.EnableGoldenGlory)}, loyalBodyguard={OnOff(s.EnableLoyalBodyguard)}, " +
            $"bestowedKnighthood={OnOff(s.EnableBestowedKnighthood)}, legendaryArms={OnOff(s.EnableLegendaryArmsDamageBonus)}, " +
            $"luminarySmallNodes={OnOff(s.EnableLuminarySmallNodes)}",
            "Commands: /merc326 status | /merc326 hire [join|reserve] | /merc326 exile [replace <attr>] | /merc326 equip [1-3]");
        return player.Commands!.Reply(text);
    }

    async Task HandleHireFallback(Player player, string[] args)
    {
        if (args.Length > 2 || (args.Length == 2 && !args[1].Equals("join", StringComparison.OrdinalIgnoreCase)
            && !args[1].Equals("reserve", StringComparison.OrdinalIgnoreCase)))
        {
            await player.Commands!.Reply("Usage: /merc326 hire [join|reserve]");
            return;
        }
        bool join = args.Length < 2 || args[1].Equals("join", StringComparison.OrdinalIgnoreCase);
        var result = await GameEvents.RequestMercenaryEncounterAction(
            new MercenaryEncounterRequest(player, MercenaryEncounterOfferKind.Hire) { JoinImmediately = join });
        await player.Commands!.Reply(result == MercenaryEncounterActionResult.Accepted
            ? $"Hire duel accepted. Victory sends this permanent mercenary to your {(join ? "party" : "reserve")}."
            : Refusal(result));
        await RefreshState(player);
    }

    async Task HandleEquipUniqueBodyArmourFallback(Player player, string[] args)
    {
        if (!_settings.AllowUniqueBodyArmour)
        {
            await player.Commands!.Reply("Unique Body Armour equipping is disabled in mercenaries326 settings (allowUniqueBodyArmour = false).");
            return;
        }

        var roster = MercenaryModule.LoadRoster(player);
        byte? targetKey = null;
        if (args.Length >= 2)
        {
            if (args.Length > 2 || !int.TryParse(args[1], out int slotNum) || slotNum is < 1 or > 3)
            {
                await player.Commands!.Reply("Usage: /merc326 equip [1-3] (optional permanent mercenary slot 1..3).");
                return;
            }
            targetKey = (byte)(slotNum - 1);
        }
        else
        {
            var keys = roster.Slots.Keys.Where(k => k <= 2).Order().ToArray();
            if (keys.Length > 1)
            {
                await player.Commands!.Reply($"Choose a permanent slot with /merc326 equip [1-3]. Occupied slots: {string.Join(", ", keys.Select(k => k + 1))}.");
                return;
            }
            if (keys.Length == 1) targetKey = keys[0];
        }

        if (targetKey is not byte key || !roster.Slots.ContainsKey(key)
            || PlayerInventories.MercenaryRowForKey(key) is not byte mercRow)
        {
            await player.Commands!.Reply(targetKey is byte missing
                ? $"Permanent mercenary slot {missing + 1} is empty."
                : "No permanent mercenary found. Hire a mercenary first.");
            return;
        }

        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        bool IsUniqueBodyArmour(Item item) =>
            item.Rarity == ItemRarity.Unique
            && catalog.ByHash(item.TypeHash) is { } bt
            && string.Equals(bt.Class, "Body Armour", StringComparison.OrdinalIgnoreCase);

        // 1. Prefer a Unique Body Armour currently held on the cursor.
        if (items.Items(PlayerInventories.Cursor).FirstOrDefault() is { } held)
        {
            if (!IsUniqueBodyArmour(held.Item) || !held.Item.Identified)
            {
                await player.Commands!.Reply("Identify the unique body armour on your cursor or clear your cursor first.");
                return;
            }

            Func<Item, PlayerInventories.Shape?> shapeOf = item => catalog.ByHash(item.TypeHash) is { } bt
                ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class, bt.MaxStack)
                : null;

            var displaced = items.DisplacedByPlace(mercRow, 0, 0, shapeOf);
            if (GameEvents.FirstInventoryRefusal(player, mercRow, held.Item, displaced, 0, 0) is { } refusal)
            {
                await player.Commands!.Reply($"Cannot equip onto mercenary slot {key + 1}: {refusal}.");
                return;
            }

            var placed = items.Place(mercRow, 0, 0, shapeOf, out string why, player: player);
            if (placed is null)
            {
                await player.Commands!.Reply($"Cannot equip onto mercenary slot {key + 1}: {why}.");
                return;
            }

            uint[] mercRemoved = placed.Displaced is { } swapped ? [swapped.Id]
                : placed.DestroyedId is uint destroyed ? [destroyed] : [];
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(mercRow), items.NextRevision(mercRow),
                mercRemoved, [placed.Placed]),
                $"0x00bf merc326 equip body armour into row {mercRow}");
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                items.NextRevision(PlayerInventories.Cursor), [held.Id],
                placed.Displaced is { } outItem ? [outItem with { X = 0, Y = 0 }] : []),
                "0x00bf merc326 cursor after body armour equip");
            await GameEvents.RunInventoryChanged(player, mercRow);
            await ReplyMove(held.Id, PlayerInventories.Cursor);
            return;
        }

        // Require a cursor choice if the two bags contain more than one candidate.
        var choices = new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory }
            .SelectMany(row => items.Items(row).Where(i => i.Item.Identified && IsUniqueBodyArmour(i.Item))
                .Select(i => (Row: row, Item: i))).Take(2).ToArray();
        if (choices.Length != 1)
        {
            await player.Commands!.Reply(choices.Length > 1
                ? "More than one unique body armour found. Hold the one to equip on your cursor."
                : "Hold an identified unique body armour on your cursor or put one in your inventory.");
            return;
        }
        var (sourceRow, bagItem) = choices[0];
        var existingBody = items.Items(mercRow).FirstOrDefault(i => i.X == 0);
        if (GameEvents.FirstInventoryRefusal(player, mercRow, bagItem.Item, existingBody, 0, 0) is { } bagRefusal)
        {
            await player.Commands!.Reply($"Cannot equip onto mercenary slot {key + 1}: {bagRefusal}.");
            return;
        }

        byte[] quickMove = new byte[InstanceItems.MercenaryQuickMoveLength];
        BinaryPrimitives.WriteUInt16BigEndian(quickMove.AsSpan(0, 2), InstanceItems.MercenaryQuickMoveId);
        BinaryPrimitives.WriteUInt32BigEndian(quickMove.AsSpan(2, 4), bagItem.Id);
        quickMove[6] = (byte)(sourceRow == PlayerInventories.ExpandedInventory ? 1 : 0);
        quickMove[7] = 1; // toMercenary = true
        quickMove[8] = key;

        await GameEvents.AnyPacket(player, InstanceItems.MercenaryQuickMoveId, quickMove);
        await ReplyMove(bagItem.Id, sourceRow);

        Task ReplyMove(uint id, byte source)
        {
            bool moved = items.Items(mercRow).Any(i => i.X == 0 && i.Y == 0 && i.Id == id)
                && !items.Items(source).Any(i => i.Id == id);
            return player.Commands!.Reply(moved
                ? $"Equipped unique body armour on permanent mercenary slot {key + 1}."
                : $"Could not equip body armour on slot {key + 1}. Check inventory space, level and armour type.");
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------

    static Dictionary<string, AreaMeta> LoadAreas()
    {
        var excludedChanceRows = new HashSet<int>();
        foreach (var lc in ClientTables.TableOrEmpty("WorldAreaLeagueChances"))
        {
            string? lcId = lc.TextOrNull("Id");
            if (string.IsNullOrEmpty(lcId)
                || string.Equals(lcId, "None", StringComparison.OrdinalIgnoreCase)
                || lcId.StartsWith("Labyrinth", StringComparison.OrdinalIgnoreCase)
                || lcId.StartsWith("SideArea", StringComparison.OrdinalIgnoreCase)
                || string.Equals(lcId, "Descent", StringComparison.OrdinalIgnoreCase)
                || string.Equals(lcId, "MapEndlessLedge", StringComparison.OrdinalIgnoreCase))
            {
                excludedChanceRows.Add(lc.Index);
            }
        }

        var map = new Dictionary<string, AreaMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ClientTables.TableOrEmpty("WorldAreas"))
        {
            if (r.TextOrNull("Id") is not { Length: > 0 } id) continue;
            int? lcRow = r.IntOrNull("LeagueChance1");
            bool isLab = r.IntOrNull("IsLabyrinthArea") is > 0
                || r.IntOrNull("IsLabyrinthAirlock") is > 0
                || r.IntOrNull("IsLabyrinthBossArea") is > 0;
            map[id] = new AreaMeta(
                Act: r.IntOrNull("Act") ?? 0,
                AreaLevel: r.IntOrNull("AreaLevel") ?? 1,
                IsTown: r.IntOrNull("IsTown") is > 0,
                IsHideout: r.IntOrNull("IsHideout") is > 0,
                IsLabyrinth: isLab,
                IsVaalArea: r.IntOrNull("IsVaalArea") is > 0,
                IsPvp: r.IntOrNull("PVPType") is > 0,
                HasCampaignLeagueChance: lcRow is int row && row > 0 && !excludedChanceRows.Contains(row));
        }
        return map;
    }

    static int CountMissing(IReadOnlyList<ushort> allocated, ushort[] nodes)
    {
        int missing = 0;
        for (int i = 0; i < nodes.Length; i++)
            if (!allocated.Contains(nodes[i])) missing++;
        return missing;
    }

    static void EnsureAtLeast(Dictionary<uint, int> sources, uint stat, int minimum)
    {
        if (sources.GetValueOrDefault(stat) < minimum)
            sources[stat] = minimum;
    }

    static void EnsureAtMost(Dictionary<uint, int> sources, uint stat, int maximum)
    {
        if (sources.GetValueOrDefault(stat) > maximum)
            sources[stat] = maximum;
    }

    static void AddStat(Dictionary<uint, int> sources, uint stat, int delta)
    {
        long next = (long)sources.GetValueOrDefault(stat) + delta;
        sources[stat] = (int)Math.Clamp(next, int.MinValue, int.MaxValue);
    }

    static string OnOff(bool value) => value ? "on" : "off";
}
