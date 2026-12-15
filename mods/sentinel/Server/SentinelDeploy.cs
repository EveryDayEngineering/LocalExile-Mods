using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// Deploying equipped Sentinels from the SentinelRules HUD: the drone follows its owner, empowers enemies in its beam
/// range until it runs out of enemies or time, and empowered enemies give more experience, quantity, rarity and the
/// Sentinel's reward chances when they die.
/// </summary>
/// <remarks>
/// HUD (S→C 0x2c9 on SentinelRules): <c>[0, enabled, s0, s1, s2]</c> slot states (0 ready, 1 deployed, 2 spent),
/// <c>[1, type, u32 drone]</c> deployed, <c>[2, type]</c> spent. Requests (C→S 0x2ca): <c>[0, type]</c> deploy,
/// <c>[1, type]</c> dismiss. Each Sentinel type deploys once per area instance.
/// </remarks>
internal static class SentinelDeploy
{
    internal static bool UnlockAllSlots = true;
    internal static double EmpowermentScale = 1;
    internal static double RewardChanceScale = 1;

    const string TagKey = "sentinel.empowered";
    const byte Ready = 0, Deployed = 1, Spent = 2;
    // Stalker and Apex beam one enemy per pulse; the drone catches up with its owner on the same pulse.
    const double PulseSeconds = .5;
    // Estimated drone speed in grid cells per second, and how far it may trail before it moves.
    const double FollowSpeed = 45, FollowSlack = 12;

    /// <summary>Bosses that leave without dropping items, which Sentinels cannot empower: Piety in The Crematorium
    /// (3.18.0b) and the first phases of Malachai, The Nightmare and Catarina, Master of Undeath (3.18.0e).</summary>
    static readonly HashSet<string> Unempowerable = new(StringComparer.Ordinal)
    {
        "Metadata/Monsters/Axis/PietyEscape",
        "Metadata/Monsters/Malachai/MalachaiBoss",
        "Metadata/Monsters/Malachai/MalachaiBossGauntlet",
        "Metadata/Monsters/LeagueBetrayal/BetrayalCatarina1",
    };

    static readonly string[] Visuals = ["sentinel_tag_visual_red", "sentinel_tag_visual_blue", "sentinel_tag_visual_gold"];
    static readonly uint[] Unlocks = [Stat.SentinelDrone1Unlocked, Stat.SentinelDrone2Unlocked, Stat.SentinelDrone3Unlocked];
    static readonly string[] UnlockFlags = ["SentinelUsedController", "SentinelTutorialComplete",
        "SentinelUnlockedDrone1", "SentinelUnlockedDrone2", "SentinelUnlockedDrone3"];

    /// <summary>A reward-chance stat (permillage per empowered enemy) and what it drops.</summary>
    enum Reward { Currency, Unique, Gem, Map, Card, Scarab, Armour, Sentinel }

    static readonly (uint Stat, Reward Reward)[] RewardStats =
    [
        (Stat.SentinelTagCurrencyRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagUniqueRewardChancePermillage, Reward.Unique),
        (Stat.SentinelTagGemsRewardChancePermillage, Reward.Gem),
        (Stat.SentinelTagMapsRewardChancePermillage, Reward.Map),
        (Stat.SentinelTagDivinationcardsRewardChancePermillage, Reward.Card),
        (Stat.SentinelTagScarabsRewardChancePermillage, Reward.Scarab),
        (Stat.SentinelTagArmourRewardChancePermillage, Reward.Armour),
        (Stat.SentinelTagWeaponRewardChancePermillage, Reward.Armour),
        (Stat.SentinelTagSentinelRewardChancePermillage, Reward.Sentinel),
        // League rewards this server has no dedicated generator for yet drop currency.
        (Stat.SentinelTagEssenceRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagFragmentsRewardChancePermillage, Reward.Scarab),
        (Stat.SentinelTagTrinketsRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagAbyssRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagHarbingerRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagBreachRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagFossilsRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagLegionRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagBlightRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagMetamorphosisRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagExpeditionRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagHeistRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagRitualRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagDeliriumRewardChancePermillage, Reward.Currency),
    ];

    /// <summary>One deployed drone.</summary>
    sealed class Drone
    {
        public required int Type;
        public required uint Id;
        public required MonsterCatalog.Variety Variety;
        public required int Duration;
        public required double Until;
        public int TagsLeft;
        public double NextPulse;
        public (int X, int Y) At;
        public required bool Burst;
        public required bool OnlyRare, OnlyRareOrUnique;
        /// <summary>What every enemy it empowers gets, kept on the monster as its temporary stats under
        /// <see cref="TagKey"/>: the combat stats, <see cref="Stat.MonsterSlainExperiencePlusPct"/> and the reward-chance
        /// stats in permillage. The core reads slain experience from the monster's mods, so only this mod's hooks act on
        /// those two.</summary>
        public required IReadOnlyDictionary<uint, int> Empowers;
        public required Player Owner;
    }

    /// <summary>One character's Sentinels in one area instance.</summary>
    sealed class Deploys
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly byte[] Slots = new byte[3];
        public readonly Drone?[] Active = new Drone?[3];
    }

    sealed class InstanceSentinels
    {
        public readonly Dictionary<string, Deploys> Characters = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The instance's area, whose empowered monsters lose their stats when the mod unloads.</summary>
        public GameArea? Area;
    }

    static readonly ConditionalWeakTable<InstanceState, InstanceSentinels> instances = new();
    static byte rules;
    static IModuleContext? host;
    static MonsterCatalog.Variety?[] varieties = new MonsterCatalog.Variety?[3];
    static ushort[] visuals = new ushort[3];

    /// <summary>Unload or reload: drones still out leave the world, since nothing would tick or remove them, and the
    /// enemies they empowered lose their stats and glow.</summary>
    internal static void Clear()
    {
        ushort[] glows = [.. visuals.Where(row => row != 0)];
        byte currentRules = rules;
        foreach (var (instance, all) in instances)
        {
            List<Deploys> characters;
            lock (all.Characters) characters = [.. all.Characters.Values];
            foreach (var deploys in characters)
                for (int type = 0; type < 3; type++)
                    if (Interlocked.Exchange(ref deploys.Active[type], null) is { } drone)
                    {
                        deploys.Slots[type] = Spent;
                        _ = RemoveOnUnload(drone.Owner, instance, drone.Id, (byte)type, currentRules);
                    }
            if (all.Area is { } area)
            {
                if (area.Driven && !area.Owned) area.Defer(a => Unempower(a, glows));
                else Unempower(area, glows);
            }
        }
        instances.Clear();
        varieties = new MonsterCatalog.Variety?[3];
        Array.Clear(visuals);
        rules = 0;
        host = null;
    }

    static async Task RemoveOnUnload(Player owner, InstanceState instance, uint id, byte type, byte rulesetRow)
    {
        try
        {
            if (rulesetRow != 0 && !owner.Closed && !owner.Connection.WorldOutput.Closed)
                await Send(owner, InstanceRulesets.Data(rulesetRow, [2, type]), "Sentinel HUD 2 (unload)");
        }
        catch (Exception) { }
        await RemoveDrone(owner, instance, id, "Sentinel removed as its mod unloads");
    }

    static void Unempower(GameArea area, ushort[] glows)
    {
        lock (area.Monsters)
            foreach (var (id, monster) in area.Monsters)
            {
                if (!monster.RemoveTemporaryStats(TagKey)) continue;
                foreach (ushort row in glows) area.Buffs.ClearRow(id, row);
            }
    }

    /// <summary>Removes a drone from the world through a player still in the instance. The owner may be leaving or gone
    /// (a shared record from them is refused), so with nobody left only the area's retained create is dropped, which
    /// keeps the drone from being replayed to whoever enters later.</summary>
    static async Task RemoveDrone(Player owner, InstanceState instance, uint id, string log)
    {
        try
        {
            if (LiveAreaPlayer(owner, instance) is { } live && !live.Connection.WorldOutput.Closed)
            {
                await SendWorldRemoval(live, id, log);
                return;
            }
        }
        catch (ObjectDisposedException) { }
        owner.Area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, owner);
    }

    internal static void Register(string id, IModuleContext module)
    {
        host = module;
        if (ClientTables.TableOrNull("Rulesets")?.First("Id", "SentinelRules") is not { Index: <= byte.MaxValue } ruleset)
        {
            module.Log("Sentinel: no SentinelRules ruleset in this client; deploying is off");
            return;
        }
        rules = (byte)ruleset.Index;
        byte? preload = ClientTables.TableOrNull("PreloadGroups")?.First("Id", "Sentinel") is { Index: <= byte.MaxValue } group
            ? (byte)group.Index : null;
        for (int type = 0; type < 3; type++)
        {
            visuals[type] = BuffRows.Find(Visuals[type]);
            if (ClientTables.TableOrNull("DroneTypes")?.First("Id", $"Drone{type + 1}") is { } row
                && row.IntOrNull("__col2") is int variety
                && Monsters.Find(variety) is { Supported: true, StateMachine: { } sm, StateMachineComponentIndex: >= 0 } drone
                && sm.IndexOf("tags_remaining") >= 0 && sm.IndexOf("drone_total_lifetime") >= 0 && sm.IndexOfTimer("drone_lifetime") >= 0)
                varieties[type] = drone;
            else module.Log($"Sentinel: drone {type + 1} has no usable monster variety; that type cannot deploy");
        }

        GameEvents.AreaRuleset.Add(id, player => Eligible(player) ? (rules, preload) : null);
        GameEvents.PlayerEntered.Add(id, Enter);
        GameEvents.PlayerLeaving.Add(id, Leave);
        GameEvents.RulesetAction(rules).Add(id, Request);
        GameEvents.AreaTick.Add(id, player => Eligible(player) ? Tick : null);
        GameEvents.Stats.Add(id, sheet =>
        {
            if (!UnlockAllSlots) return;
            foreach (uint stat in Unlocks) sheet.Add(stat, 1);
        });
        GameEvents.Experience.Add(id, Experience);
        GameEvents.Drops.Add(id, Rewards);
    }

    static bool Eligible(Player player) => AllowsRandomLeagueEncounters(player);

    static bool CanAct(Player player) => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent && player.PlayerLife > 0;

    static InstanceSentinels Of(InstanceState instance) => instances.GetValue(instance, _ => new());

    static Deploys DeploysOf(Player player)
    {
        var all = Of(player.Instance);
        all.Area ??= player.Area;
        string name = CharacterName(player);
        lock (all.Characters)
        {
            if (!all.Characters.TryGetValue(name, out var deploys)) all.Characters[name] = deploys = new();
            return deploys;
        }
    }

    static Task Hud(Player player, byte[] payload) =>
        Send(player, InstanceRulesets.Data(rules, payload), $"Sentinel HUD {payload[0]}");

    static Task State(Player player, Deploys deploys) =>
        Hud(player, [0, 1, deploys.Slots[0], deploys.Slots[1], deploys.Slots[2]]);

    static byte AreaLevel(Player player)
    {
        int level = ServerLevels.AreaLevel(player.Layout.Id);
        if (MapRunOf(player) is { Area.Level: > 0 } map) level = map.Area.Level;
        return (byte)Math.Clamp(level, 1, 100);
    }

    static async Task Enter(Player player)
    {
        if (!Eligible(player)) return;
        // Quest 177 (sentinel_tutorial): SentinelHaveController is the Controller quest item's grant flag and follows the
        // item; using the item consumes it and sets SentinelUsedController, the flag of an equipped Controller.
        // The HUD shows a type's deploy button only with its SentinelUnlockedDrone flag (client 0x14065e094).
        if (UnlockAllSlots && UnlockFlags.Where(flag => !Program.WorldOf(player).HasQuestFlag(flag)).ToArray() is { Length: > 0 } missing)
            await Program.WorldOf(player).SetQuestFlagsAsync(missing);
        var deploys = DeploysOf(player);
        await deploys.Gate.WaitAsync();
        try
        {
            // A drone does not outlive its owner's stay; returning finds its slot spent.
            for (int type = 0; type < 3; type++)
                if (deploys.Slots[type] == Deployed && deploys.Active[type] is null) deploys.Slots[type] = Spent;
            await State(player, deploys);
        }
        finally { deploys.Gate.Release(); }
    }

    static async Task Leave(Player player, string reason)
    {
        if (player.Instance is not { } instance) return;
        var deploys = DeploysOf(player);
        List<Drone>? gone = null;
        await deploys.Gate.WaitAsync();
        try
        {
            // Every slot is settled before the first removal, which may fail on a closed connection.
            for (int type = 0; type < 3; type++)
                if (deploys.Active[type] is { } drone)
                {
                    deploys.Active[type] = null;
                    deploys.Slots[type] = Spent;
                    (gone ??= []).Add(drone);
                }
            if (gone is null) return;
            foreach (var drone in gone)
                try { await RemoveDrone(player, instance, drone.Id, "Sentinel left with its owner"); }
                catch (Exception e) { host?.Log($"Sentinel: removing drone 0x{drone.Id:x} failed: {e.Message}"); }
        }
        finally { deploys.Gate.Release(); }
    }

    static async Task<bool> Request(Player player, ReadOnlyMemory<byte> payload)
    {
        if (payload.Length < 2 || payload.Span[0] > 1 || payload.Span[1] > 2) return true;
        int type = payload.Span[1];
        var deploys = DeploysOf(player);
        await deploys.Gate.WaitAsync();
        try
        {
            if (payload.Span[0] == 1)
            {
                if (deploys.Active[type] is { } active) await Expire(player, deploys, active);
                else await State(player, deploys);
                return true;
            }
            if (!CanAct(player) || !Eligible(player) || deploys.Slots[type] != Ready || !await Deploy(player, deploys, type))
                await State(player, deploys);
        }
        finally { deploys.Gate.Release(); }
        return true;
    }

    static async Task<bool> Deploy(Player player, Deploys deploys, int type)
    {
        if (varieties[type] is not { } variety || SentinelItems.Equipped(player, type) is not { } equipped) return false;
        var catalog = ItemsFor(player);
        var mods = catalog.Mods;
        var item = equipped.Slot.Item;
        var drone = equipped.Drone;
        int requiredLevel = item.RequiredLevel ?? (Item.LevelRequirementOf is { } req ? req(item)
            : ItemModStats.LevelRequirement(item, catalog.ByHash(item.TypeHash)?.DropLevel ?? 0, mods));
        if (player.Pools.Level < requiredLevel) return false;
        int left = SentinelItems.ChargesLeft(item, mods, drone);
        if (left <= 0 || Sum(Stat.LocalSentinelCannotTagAnything) != 0) return false;

        int Sum(uint stat) => SentinelItems.StatSum(item, mods, stat);
        int duration = (int)Math.Round((drone.Duration + Sum(Stat.LocalSentinelDurationPlus))
            * (1 + Sum(Stat.LocalSentinelDroneDurationPlusPct) / 100.0));
        int tags = (int)Math.Round((drone.EnemyLimit + Sum(Stat.LocalSentinelTagLimitPlus))
            * (1 + Sum(Stat.LocalSentinelTagLimitPlusPct) / 100.0));
        int empowerment = (int)Math.Round((drone.Empowerment + Sum(Stat.LocalSentinelDroneDifficultyPlus))
            * (1 + Sum(Stat.LocalSentinelDroneDifficultyPlusPct) / 100.0));
        duration = Math.Max(1, duration);
        tags = Math.Max(1, tags);
        empowerment = Math.Max(0, empowerment);

        byte level = AreaLevel(player);
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        var active = new Drone
        {
            Type = type, Id = player.TakeObjectId(), Variety = variety, Duration = duration, Until = now + duration,
            TagsLeft = tags, NextPulse = now + PulseSeconds, At = at,
            Burst = type == 1 || Sum(Stat.LocalSentinelOnlyOneUse) != 0,
            OnlyRare = Sum(Stat.LocalSentinelOnlyTagRare) != 0,
            OnlyRareOrUnique = Sum(Stat.LocalSentinelOnlyTagRareOrUnique) != 0,
            Empowers = Empowers(empowerment, Sum), Owner = player,
        };
        await RegisterMonsterType(player, (ushort)variety.Row, level, "Sentinel drone type");
        var body = new MonsterObject(at.X, at.Y, 1, variety.ComponentsOrBase, StateMachine: States(active, now), Team: 0,
            Stats: [(Stat.MaximumLife, 1), (Stat.HideMiniLifeBar, 1)])
        {
            Chain = variety.Chain, LifeData = variety.LifeData, Blocking = false, IsMinion = true,
            BaseData = [(MonsterObject.OwnerKey, 0, player.Id)],
        };
        var create = InstanceEntities.CreateObject(active.Id,
            InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level)), body.Blob());
        if (!await TrySpendCharge(player, equipped.Slot.Id, drone, mods))
            return false;
        if (!await SendWorldCreate(player, active.Id, () => create, $"{variety.Name} deployed",
                still: () => CanAct(player), wake: true))
        {
            await RefundCharge(player, equipped.Slot.Id, drone, mods);
            return false;
        }

        deploys.Active[type] = active;
        deploys.Slots[type] = Deployed;
        await Hud(player, new BlobWriter().U8(1).U8((byte)type).U32(active.Id).ToArray());
        return true;
    }

    /// <summary>The enemies' empowerment. Retail's scaling per point of Empowerment is not documented; these are
    /// estimates scaled by the empowermentScale setting.</summary>
    static Dictionary<uint, int> Empowers(int empowerment, Func<uint, int> sum)
    {
        double e = empowerment * EmpowermentScale;
        int quantity = (int)Math.Round(e / 2) + sum(Stat.SentinelTaggedItemQuantityPlusPct);
        int rarity = (int)Math.Round(e) + sum(Stat.SentinelTaggedItemRarityPlusPct);
        var stats = new Dictionary<uint, int>
        {
            [Stat.TaggedBySentinel] = 1,
            [Stat.DamagePlusPct] = (int)Math.Round(e / 2) + sum(Stat.SentinelTaggedDamagePlusPct),
            [Stat.MonsterDifficultyTankinessPlusPct] = (int)Math.Round(e),
            [Stat.FromLeagueItemQuantityPlusPctPermyriad] = quantity * 100,
            [Stat.FromLeagueItemRarityPlusPctPermyriad] = rarity * 100,
            [Stat.MonsterSlainExperiencePlusPct] = (int)Math.Round(e) + sum(Stat.SentinelTaggedSentinelExperiencePlusPct),
        };
        double more = (1 + sum(Stat.SentinelChanceForRewardPlusPct) / 100.0) * RewardChanceScale;
        foreach (var (stat, _) in RewardStats)
            if ((int)Math.Round(sum(stat) * more) is > 0 and var permillage) stats[stat] = permillage;
        return stats;
    }

    static StateMachineData States(Drone drone, double now) => drone.Variety.StateMachine!
        .Set("tags_remaining", drone.TagsLeft).Set("drone_total_lifetime", drone.Duration)
        .SetTimer("drone_lifetime", (float)Math.Max(0, drone.Until - now));

    static Task UpdateDrone(Player player, Drone drone, double now) => SendWorldRecord(player, drone.Id,
        InstanceEntities.StateMachineUpdate(drone.Id, (byte)drone.Variety.StateMachineComponentIndex, States(drone, now)),
        "Sentinel tags and lifetime");

    static async Task<bool> TrySpendCharge(Player player, uint itemId, SentinelItems.DroneBase drone, ModCatalog mods)
    {
        var items = ItemsOf(player);
        bool spent = false;
        int leftAfter = 0, maxAfter = 0;
        var changed = items.Change(SentinelItems.DroneRow, itemId, i =>
        {
            int max = SentinelItems.MaxCharges(i, mods, drone);
            int left = SentinelItems.ChargesLeft(i, mods, drone);
            if (left <= 0) return i;
            spent = true;
            leftAfter = left - 1;
            maxAfter = max;
            return SentinelItems.WithCharges(i, leftAfter, max);
        });
        if (!spent || changed is null) return false;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(SentinelItems.DroneRow),
            items.NextRevision(SentinelItems.DroneRow), [itemId], [changed]), $"Sentinel charge {leftAfter}/{maxAfter}");
        return true;
    }

    static async Task RefundCharge(Player player, uint itemId, SentinelItems.DroneBase drone, ModCatalog mods)
    {
        var items = ItemsOf(player);
        int leftAfter = 0, maxAfter = 0;
        var changed = items.Change(SentinelItems.DroneRow, itemId, i =>
        {
            int max = SentinelItems.MaxCharges(i, mods, drone);
            int left = Math.Min(max, SentinelItems.ChargesLeft(i, mods, drone) + 1);
            leftAfter = left;
            maxAfter = max;
            return SentinelItems.WithCharges(i, left, max);
        });
        if (changed is null || player.Closed || player.Connection.WorldOutput.Closed) return;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(SentinelItems.DroneRow),
            items.NextRevision(SentinelItems.DroneRow), [itemId], [changed]), $"Sentinel charge refunded {leftAfter}/{maxAfter}");
    }

    static async Task Tick(Player player, double _)
    {
        if (player.Instance is null) return;
        var deploys = DeploysOf(player);
        double now = AreaTime(player);
        bool due = false;
        foreach (var d in deploys.Active)
            if (d is not null && (now >= d.NextPulse || now >= d.Until)) due = true;
        if (!due || !deploys.Gate.Wait(0)) return;
        try
        {
            for (int type = 0; type < 3; type++)
            {
                if (deploys.Active[type] is not { } drone || (now < drone.NextPulse && now < drone.Until)) continue;
                if (!CanAct(player) || now >= drone.Until || drone.TagsLeft <= 0)
                {
                    await Expire(player, deploys, drone);
                    continue;
                }
                drone.NextPulse = now + PulseSeconds;
                await Follow(player, drone, now);
                int before = drone.TagsLeft;
                Empower(player, drone, now);
                if (drone.TagsLeft != before) await UpdateDrone(player, drone, now);
                // Pandemonium empowers everything in reach with one burst.
                if (drone.TagsLeft <= 0 || (drone.Burst && drone.TagsLeft != before)) await Expire(player, deploys, drone);
            }
        }
        finally { deploys.Gate.Release(); }
    }

    static async Task Follow(Player player, Drone drone, double now)
    {
        var owner = player.Walk.Position(now);
        double distance = Math.Sqrt(Math.Pow(owner.X - drone.At.X, 2) + Math.Pow(owner.Y - drone.At.Y, 2));
        if (distance <= FollowSlack) return;
        drone.At = owner;
        await SendWorldRecord(player, drone.Id, InstanceProtocol.MoveTo(drone.Id, owner.X, owner.Y,
            (float)Math.Max(.1, distance / FollowSpeed), InstanceProtocol.FollowTerrain), null);
    }

    static void Empower(Player player, Drone drone, double now)
    {
        int count = 0;
        int limit = drone.Burst ? drone.TagsLeft : 1;
        lock (player.Area.Monsters)
            foreach (var (id, target) in player.Area.MonstersNear(drone.At, drone.Variety.AggroRange)
                         .OrderBy(m => Distance(drone.At, m.Value.Walk.Position(now))))
            {
                if (count >= limit) break;
                if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.WorldHidden
                    || target.Effects[Stat.CannotBeTaggedBySentinel] != 0 || target.Effects[Stat.TaggedBySentinel] != 0
                    || target.TemporaryStats.ContainsKey(TagKey)
                    || (target.Variety is { } variety && Unempowerable.Contains(variety.Id))
                    || (drone.OnlyRare && target.Rarity != MonsterRarity.Rare)
                    || (drone.OnlyRareOrUnique && target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique))
                    || !ClientPathfinder.InReach(drone.At, target.Walk.Position(now), 0, drone.Variety.AggroRange, 0, player.Layout.Sight, 1))
                    continue;
                target.SetTemporaryStats(TagKey, drone.Empowers);
                // The setter publishes the life change.
                target.Life = target.MaxLife;
                if (visuals[drone.Type] != 0) player.Area.Buffs.Set(id, BuffRows.Spec(visuals[drone.Type], id, null));
                count++;
            }
        drone.TagsLeft -= count;
    }

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2);

    static async Task Expire(Player player, Deploys deploys, Drone drone)
    {
        deploys.Active[drone.Type] = null;
        deploys.Slots[drone.Type] = Spent;
        try { await Hud(player, [2, (byte)drone.Type]); }
        finally
        {
            if (player.Instance is { } instance) await RemoveDrone(player, instance, drone.Id, "Sentinel expired");
        }
        await State(player, deploys);
    }

    /// <summary>What a drone gave this monster (its temporary stats under <see cref="TagKey"/>), if one empowered it.</summary>
    static IReadOnlyDictionary<uint, int>? TagOf(Player player, uint monster)
    {
        if (monster == 0) return null;
        var monsters = player.Area.Monsters;
        lock (monsters)
            return monsters.TryGetValue(monster, out var m) ? m.TemporaryStats.GetValueOrDefault(TagKey) : null;
    }

    static void Experience(ExperienceGain gain)
    {
        if (TagOf(gain.Player, gain.Monster.ObjectId)?.GetValueOrDefault(Stat.MonsterSlainExperiencePlusPct) is int pct and > 0)
            gain.Experience = (uint)Math.Min(uint.MaxValue, gain.Experience * (1 + pct / 100.0));
    }

    static void Rewards(DropRoll roll)
    {
        if (roll.Cancel || TagOf(roll.Player, roll.Monster.ObjectId) is not { } tag) return;
        var player = roll.Player;
        var drops = DropsFor(player);
        int level = roll.Monster.Level;
        var rng = Random.Shared;
        foreach (var (stat, reward) in RewardStats)
        {
            int permillage = tag.GetValueOrDefault(stat);
            if (permillage <= 0 || rng.Next(1000) >= permillage) continue;
            var item = reward switch
            {
                Reward.Currency => drops.CurrencyDrop(level, rng, roll.Weights)?.Item,
                Reward.Unique => drops.UniqueDrop(level, rng)?.Item,
                Reward.Gem => drops.GemDrop(level, rng)?.Item,
                Reward.Map => drops.Map(level, roll.Monster.Rarity, Math.Clamp(level - 67, 0, 16), rng, chanceFactor: 1000)?.Item,
                Reward.Card => drops.Card(rng, level, roll.Weights)?.Item,
                Reward.Scarab => drops.Scarab(rng, level)?.Item,
                Reward.Armour => drops.RollRareArmour(level, roll.Monster.Rarity, rng)?.Item,
                Reward.Sentinel => SentinelItems.PickBase(ItemsFor(player), level, rng) is { } baseId
                    ? SentinelItems.Create(player, baseId, SentinelItems.PickRarity(rng), level, rng) : null,
                _ => null,
            };
            if (item is not null) roll.Made.Add(item);
        }
    }

    /// <summary>Registers a monster type with the area and its clients (S→C 0x20) before a create of that type, as
    /// the core's own spawns do.</summary>
    static async Task RegisterMonsterType(Player player, ushort row, byte level, string? log)
    {
        bool added;
        lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((row, level));
        if (!added) return;
        var bytes = InstanceEntities.MonsterTypes([(row, level)], preload: 0);
        bool direct = !player.Connection.WorldOutput.Started;
        if (player.Area.Owned) player.Area.Delta.Add(0, bytes, log, AreaDelta.Kind.Message, except: direct ? player : null);
        if (direct)
        {
            player.Connection.SentMonsterTypes.TryAdd((row, level), 0);
            await Send(player, bytes.ToArray(), log);
        }
    }
}
