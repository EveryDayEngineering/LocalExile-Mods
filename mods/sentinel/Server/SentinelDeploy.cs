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
    internal static double EmpowermentScale = 1;
    internal static double RewardChanceScale = 1;

    const string TagKey = "sentinel.empowered";
    const string PetrifyKey = "sentinel.petrified";
    static readonly Dictionary<uint, int> Petrify = new() { [Stat.IsPetrified] = 1, [Stat.ActionSpeedMinusPct] = 100 };

    /// <summary>What Escalation's growth per enemy empowered before scales: the empowerment stats.</summary>
    static readonly uint[] Difficulty =
    [
        Stat.DamagePlusPct, Stat.MonsterDifficultyTankinessPlusPct, Stat.FromLeagueItemQuantityPlusPctPermyriad,
        Stat.FromLeagueItemRarityPlusPctPermyriad, Stat.MonsterSlainExperiencePlusPct,
    ];

    /// <summary>A Sentinel's own stats that go onto the enemies it empowers: its tag modifier's (the larger size, the
    /// Cosmic Apex's map-boss Sentinel Power and life) and the unique Sentinels' effects on the death.</summary>
    static readonly uint[] Carried =
    [
        Stat.BaseActorScalePlusPct, Stat.TaggedBySentinelUnique, Stat.MonsterSentinelExperiencePlusPct, Stat.ArchnemesisMonsterLifePlusPctFinal,
        Stat.SentinelTagNoDrops, Stat.SentinelTaggedSentinelExperiencePlusPct, Stat.SentinelMapQuantityAppliesToRewards,
        Stat.SentinelMonsterGivesModsToKillerChancePct,
        Stat.SentinelTaggedMonstersDropXCurrencyRewards, Stat.SentinelTaggedMonstersDropXUniqueRewards,
        Stat.SentinelTaggedMonstersDropXMapRewards, Stat.SentinelTaggedMonstersDropXDivinationCardRewards,
        Stat.SentinelTaggedMonstersDropXFragmentRewards, Stat.SentinelTaggedMonstersDropXScarabRewards,
        Stat.SentinelTaggedMonstersDropXSentinelRewards,
    ];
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

    /// <summary>How often a Sentinel reward is a Power Core or Recombinator instead of a Sentinel (an estimate).</summary>
    const double CraftingRewardChance = 0.35;

    /// <summary>The Cosmic Apex's rewards: so many of a kind from every enemy it empowers.</summary>
    static readonly (uint Stat, Reward Reward)[] FixedRewards =
    [
        (Stat.SentinelTaggedMonstersDropXCurrencyRewards, Reward.Currency),
        (Stat.SentinelTaggedMonstersDropXUniqueRewards, Reward.Unique),
        (Stat.SentinelTaggedMonstersDropXMapRewards, Reward.Map),
        (Stat.SentinelTaggedMonstersDropXDivinationCardRewards, Reward.Card),
        (Stat.SentinelTaggedMonstersDropXFragmentRewards, Reward.Scarab),
        (Stat.SentinelTaggedMonstersDropXScarabRewards, Reward.Scarab),
        (Stat.SentinelTaggedMonstersDropXSentinelRewards, Reward.Sentinel),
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
        /// <summary>The Controller's: seconds between beams (cast speed), beam reach (aggro radius), enemies per beam
        /// (beams and chains), the rarities it may not empower, and whether a dismissed Apex may deploy again.</summary>
        public required double Pulse, Range;
        public required int PerPulse;
        public required bool SkipNormal, SkipRare, Redeploy;
        /// <summary>What every enemy it empowers gets, kept on the monster as its temporary stats under
        /// <see cref="TagKey"/>: the combat stats, <see cref="Stat.MonsterSlainExperiencePlusPct"/> and the reward-chance
        /// stats in permillage. The core reads slain experience from the monster's mods, so only this mod's hooks act on
        /// those two.</summary>
        public required IReadOnlyDictionary<uint, int> Empowers;
        public required Player Owner;
        /// <summary>Unique Sentinels': the one monster a Cosmic Apex may empower (MonsterVarieties HASH16, from this
        /// level) and whether that destroys it; Escalation's growth per enemy empowered before (permillage of
        /// empowerment and of reward chance); The Basilisk's petrification; The Benefactor empowering nothing.</summary>
        public ushort? Specific;
        public int SpecificLevel;
        public bool DestroyOnTag, Destroyed, Passive;
        public int PerTagDifficulty, PerTagReward, PetrifyMs, Tagged;
    }

    /// <summary>One character's Sentinels in one area instance.</summary>
    sealed class Deploys
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly byte[] Slots = new byte[3];
        public readonly Drone?[] Active = new Drone?[3];
        /// <summary>How often each type deployed in this instance.</summary>
        public readonly int[] Count = new int[3];
        /// <summary>The Basilisk's petrified enemies and when each recovers.</summary>
        public readonly List<(SpawnedMonster Monster, double Until)> Petrified = [];
        /// <summary>The empowered enemies whose death already gave Sentinel Power: a kill's experience runs once for the
        /// character and once for the gems.</summary>
        public readonly HashSet<uint> Powered = [];
    }

    sealed class InstanceSentinels
    {
        public readonly Dictionary<string, Deploys> Characters = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The instance's area, whose empowered monsters lose their stats when the mod unloads.</summary>
        public GameArea? Area;
    }

    static readonly ConditionalWeakTable<InstanceState, InstanceSentinels> instances = new();
    /// <summary>Which Sentinel type empowered a monster, for the Sentinel Power its death gives.</summary>
    static readonly ConditionalWeakTable<SpawnedMonster, StrongBox<int>> taggedBy = new();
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
        taggedBy.Clear();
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
                monster.RemoveTemporaryStats(PetrifyKey);
                if (!monster.RemoveTemporaryStats(TagKey)) continue;
                foreach (ushort row in glows) area.Buffs.ClearRow(id, row);
                Resize(area, id, monster);
            }
    }

    /// <summary>Shows the clients the size an enemy's stats give it, once they are added up again: the tag modifiers
    /// make empowered enemies larger (base_actor_scale_+%), and unloading the mod shrinks them back.</summary>
    static void Resize(GameArea area, uint id, SpawnedMonster monster) =>
        monster.AfterStatsRebuild((_, after) => area.Stats.Set(id, Stat.ActorScalePlusPct,
            ActorScale.Derive(after.ActorScalePct, after[Stat.CappedActorScalePlusPct],
                after[Stat.MetamorphosisBossActorScalePlusPctPermyriad], after[Stat.ActorScalePlusPctLimit])));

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
        GameEvents.Experience.Add(id, Experience);
        GameEvents.Drops.Add(id, Rewards);
        GameEvents.Kill.Add(id, Killed);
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

    internal static Task Hud(Player player, byte[] payload) =>
        Send(player, InstanceRulesets.Data(rules, payload), $"Sentinel HUD {payload[0]}");

    /// <summary>The HUD's slots; byte 1 shows "Sentinel Configuration locked in until next area", which holds once a
    /// Sentinel has deployed in this area.</summary>
    static Task State(Player player, Deploys deploys) =>
        Hud(player, [0, (byte)(LockedIn(deploys) ? 1 : 0), deploys.Slots[0], deploys.Slots[1], deploys.Slots[2]]);

    static bool LockedIn(Deploys deploys) => deploys.Count.Any(c => c > 0);

    /// <summary>Whether the player's Sentinel slots are locked until the next area: a Sentinel has deployed in this one.</summary>
    internal static bool Locked(Player player)
    {
        if (!instances.TryGetValue(player.Instance, out var all)) return false;
        lock (all.Characters) return all.Characters.TryGetValue(CharacterName(player), out var deploys) && LockedIn(deploys);
    }

    static byte AreaLevel(Player player)
    {
        int level = ServerLevels.AreaLevel(player.Layout.Id);
        if (MapRunOf(player) is { Area.Level: > 0 } map) level = map.Area.Level;
        return (byte)Math.Clamp(level, 1, 100);
    }

    static async Task Enter(Player player)
    {
        if (!Eligible(player)) return;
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
            Recover(player, deploys, double.MaxValue);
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
                if (deploys.Active[type] is { } active) await Expire(player, deploys, active, dismissed: true);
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
        if (varieties[type] is not { } variety || !SentinelController.SlotUnlocked(player, type)
            || SentinelItems.Equipped(player, type) is not { } equipped) return false;
        var catalog = ItemsFor(player);
        var mods = catalog.Mods;
        var item = equipped.Slot.Item;
        var drone = equipped.Drone;
        int requiredLevel = item.RequiredLevel ?? (Item.LevelRequirementOf is { } req ? req(item)
            : ItemModStats.LevelRequirement(item, catalog.ByHash(item.TypeHash)?.DropLevel ?? 0, mods));
        if (player.Pools.Level < requiredLevel) return false;
        int left = SentinelItems.ChargesLeft(item, mods, drone);
        if (left <= 0) return false;

        int Sum(uint stat) => SentinelItems.StatSum(item, mods, stat);
        // The Controller's powered nodes add to the Sentinel's own modifiers.
        int Tree(uint stat) => SentinelController.Drone(player, type, stat);
        int duration = (int)Math.Round((drone.Duration + Sum(Stat.LocalSentinelDurationPlus))
            * (1 + (Sum(Stat.LocalSentinelDroneDurationPlusPct) + Tree(Stat.SentinelDroneDurationPlusPct)) / 100.0));
        int tags = (int)Math.Round((drone.EnemyLimit + Sum(Stat.LocalSentinelTagLimitPlus) + Tree(Stat.SentinelCTagLimitPlus))
            * (1 + (Sum(Stat.LocalSentinelTagLimitPlusPct) + Tree(Stat.SentinelDroneTagLimitPlusPct)) / 100.0));
        int empowerment = (int)Math.Round((drone.Empowerment + Sum(Stat.LocalSentinelDroneDifficultyPlus))
            * (1 + (Sum(Stat.LocalSentinelDroneDifficultyPlusPct) + Tree(Stat.SentinelDroneDifficultyPlusPct)) / 100.0));
        duration = Math.Max(1, duration);
        tags = Math.Max(1, tags);
        empowerment = Math.Max(0, empowerment);

        byte level = AreaLevel(player);
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        var active = new Drone
        {
            Type = type, Id = player.TakeObjectId(), Variety = variety, Duration = duration, Until = now + duration,
            TagsLeft = tags, At = at,
            Burst = type == 1 || Sum(Stat.LocalSentinelOnlyOneUse) != 0,
            OnlyRare = Sum(Stat.LocalSentinelOnlyTagRare) != 0,
            OnlyRareOrUnique = Sum(Stat.LocalSentinelOnlyTagRareOrUnique) != 0,
            Pulse = PulseSeconds / Math.Max(.1, 1 + Tree(Stat.BaseCastSpeedPlusPct) / 100.0),
            Range = variety.AggroRange * Math.Max(.1, 1 + Tree(Stat.MonsterAggroRadiusPlusPct) / 100.0),
            PerPulse = Math.Clamp((1 + Tree(Stat.SentinelTagBeamNumberOfBeams)) * (1 + Tree(Stat.NumberOfChains)), 1, 50),
            SkipNormal = Tree(Stat.SentinelACannotTagNormal) != 0,
            SkipRare = Tree(Stat.SentinelCCannotTagRare) != 0,
            Redeploy = Tree(Stat.SentinelCCanBeRedeployedAfterDismissal) != 0,
            Empowers = Empowers(empowerment, Sum, Tree), Owner = player,
            // The Benefactor empowers nothing and stays for its duration.
            Passive = Sum(Stat.LocalSentinelCannotTagAnything) != 0,
            Specific = Sum(Stat.SentinelTagSpecificMonsterVarietyHash) is int hash and not 0 ? (ushort)hash : null,
            SpecificLevel = Sum(Stat.SentinelTagSpecificMonsterLevel),
            DestroyOnTag = Sum(Stat.SentinelDestroyedOnTaggingSpecificMonster) != 0,
            PerTagDifficulty = Sum(Stat.SentinelTagDifficultyPlusPermillageFinalPerPreviousTag),
            PerTagReward = Sum(Stat.SentinelTagRewardChancePlusPermillagePerPreviousTag),
            PetrifyMs = Sum(Stat.SentinelPetrifyTaggedMonstersMs),
        };
        if (active.Passive) active.TagsLeft = 0;
        active.NextPulse = now + active.Pulse;
        await RegisterMonsterType(player, (ushort)variety.Row, level, "Sentinel drone type");
        var body = new MonsterObject(at.X, at.Y, 1, variety.ComponentsOrBase, StateMachine: States(active, now), Team: 0,
            Stats: [(Stat.MaximumLife, 1), (Stat.HideMiniLifeBar, 1)])
        {
            Chain = variety.Chain, LifeData = variety.LifeData, Blocking = false, IsMinion = true,
            BaseData = [(MonsterObject.OwnerKey, 0, player.Id)],
        };
        var create = InstanceEntities.CreateObject(active.Id,
            InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level)), body.Blob());
        // The Controller's "chance to not consume a charge" nodes.
        bool spend = Random.Shared.Next(100) >= Tree(Stat.SentinelDroneChanceToNotConsumeChargePct);
        if (spend && !await TrySpendCharge(player, equipped.Slot.Id, drone, mods))
            return false;
        if (!await SendWorldCreate(player, active.Id, () => create, $"{variety.Name} deployed",
                still: () => CanAct(player), wake: true))
        {
            if (spend) await RefundCharge(player, equipped.Slot.Id, drone, mods);
            return false;
        }

        deploys.Active[type] = active;
        deploys.Slots[type] = Deployed;
        deploys.Count[type]++;
        await Hud(player, new BlobWriter().U8(1).U8((byte)type).U32(active.Id).ToArray());
        return true;
    }

    /// <summary>The enemies' empowerment. Retail's scaling per point of Empowerment is not documented; these are
    /// estimates scaled by the empowermentScale setting.</summary>
    static Dictionary<uint, int> Empowers(int empowerment, Func<uint, int> sum, Func<uint, int> tree)
    {
        double e = empowerment * EmpowermentScale;
        int quantity = (int)Math.Round(e / 2) + sum(Stat.SentinelTaggedItemQuantityPlusPct) + tree(Stat.SentinelTaggedItemQuantityPlusPct);
        int rarity = (int)Math.Round(e) + sum(Stat.SentinelTaggedItemRarityPlusPct) + tree(Stat.SentinelTaggedItemRarityPlusPct);
        var stats = new Dictionary<uint, int>
        {
            [Stat.TaggedBySentinel] = 1,
            [Stat.DamagePlusPct] = (int)Math.Round(e / 2) + sum(Stat.SentinelTaggedDamagePlusPct),
            [Stat.MonsterDifficultyTankinessPlusPct] = (int)Math.Round(e),
            [Stat.FromLeagueItemQuantityPlusPctPermyriad] = quantity * 100,
            [Stat.FromLeagueItemRarityPlusPctPermyriad] = rarity * 100,
            [Stat.MonsterSlainExperiencePlusPct] = (int)Math.Round(e) + sum(Stat.SentinelTaggedSentinelExperiencePlusPct),
        };
        // The Apex nodes' drawbacks for the enemies it empowers.
        if (tree(Stat.SentinelCTaggedOnslaught) != 0) stats[Stat.BaseShouldHaveOnslaughtFromStat] = 1;
        if (tree(Stat.SentinelCTaggedResistAllPct) is var resist and not 0) stats[Stat.ResistAllElementsPct] = resist;
        foreach (uint stat in Carried)
            if (sum(stat) is var value and not 0) stats[stat] = value;
        // The Megalomaniac adds no rewards.
        if (sum(Stat.SentinelTagNoRewards) != 0) return stats;
        double more = (1 + (sum(Stat.SentinelChanceForRewardPlusPct) + tree(Stat.SentinelChanceForRewardPlusPct)) / 100.0) * RewardChanceScale;
        double sentinels = 1 + tree(Stat.SentinelRewardSentinelTypeChancePlusPctFinal) / 100.0;
        foreach (var (stat, reward) in RewardStats)
            if ((int)Math.Round(sum(stat) * more * (reward == Reward.Sentinel ? sentinels : 1)) is > 0 and var permillage)
                stats[stat] = permillage;
        // Kept with the reward chances for the death: more rewards (Apex) and a chance to duplicate each.
        if (tree(Stat.SentinelRewardCountPlusPct) is var count and > 0) stats[Stat.SentinelRewardCountPlusPct] = count;
        if (tree(Stat.SentinelTagDuplicateRewardChancePct) is var duplicate and > 0) stats[Stat.SentinelTagDuplicateRewardChancePct] = duplicate;
        return stats;
    }

    /// <summary>Escalation: each enemy empowered before makes the next one's empowerment and reward chances grow
    /// (permillage per previous enemy, added up).</summary>
    static IReadOnlyDictionary<uint, int> Escalated(Drone drone)
    {
        if (drone.Tagged == 0 || (drone.PerTagDifficulty == 0 && drone.PerTagReward == 0)) return drone.Empowers;
        double harder = 1 + drone.Tagged * drone.PerTagDifficulty / 1000.0;
        double richer = 1 + drone.Tagged * drone.PerTagReward / 1000.0;
        var stats = new Dictionary<uint, int>(drone.Empowers);
        foreach (uint stat in Difficulty)
            if (stats.TryGetValue(stat, out int value)) stats[stat] = (int)Math.Round(value * harder);
        foreach (var (stat, _) in RewardStats)
            if (stats.TryGetValue(stat, out int value)) stats[stat] = (int)Math.Round(value * richer);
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
        bool due = deploys.Petrified.Count > 0;
        foreach (var d in deploys.Active)
            if (d is not null && (now >= d.NextPulse || now >= d.Until)) due = true;
        if (!due || !deploys.Gate.Wait(0)) return;
        try
        {
            Recover(player, deploys, now);
            for (int type = 0; type < 3; type++)
            {
                if (deploys.Active[type] is not { } drone || (now < drone.NextPulse && now < drone.Until)) continue;
                if (!CanAct(player) || now >= drone.Until || (drone.TagsLeft <= 0 && !drone.Passive))
                {
                    await Expire(player, deploys, drone);
                    continue;
                }
                drone.NextPulse = now + drone.Pulse;
                await Follow(player, drone, now);
                if (drone.Passive) continue;
                int before = drone.TagsLeft;
                Empower(player, deploys, drone, now);
                if (drone.TagsLeft != before) await UpdateDrone(player, drone, now);
                if (drone.Destroyed)
                {
                    await Destroy(player, drone.Type);
                    await Expire(player, deploys, drone);
                }
                // Pandemonium empowers everything in reach with one burst.
                else if (drone.TagsLeft <= 0 || (drone.Burst && drone.TagsLeft != before)) await Expire(player, deploys, drone);
            }
        }
        finally { deploys.Gate.Release(); }
    }

    /// <summary>The Basilisk's petrified enemies whose time is up move again.</summary>
    static void Recover(Player player, Deploys deploys, double now)
    {
        if (deploys.Petrified.Count == 0) return;
        lock (player.Area.Monsters)
            deploys.Petrified.RemoveAll(p =>
            {
                if (p.Until > now) return false;
                p.Monster.RemoveTemporaryStats(PetrifyKey);
                return true;
            });
    }

    /// <summary>A Cosmic Apex that empowered its monster is destroyed: the Sentinel leaves its slot.</summary>
    static async Task Destroy(Player player, int type)
    {
        if (SentinelItems.Equipped(player, type) is not { } equipped) return;
        var items = ItemsOf(player);
        if (items.ConsumeOne(SentinelItems.DroneRow, equipped.Slot.Id) is not { } taken) return;
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(SentinelItems.DroneRow),
            items.NextRevision(SentinelItems.DroneRow), [equipped.Slot.Id], taken.Left is { } left ? [left] : []),
            "Sentinel destroyed on empowering its monster");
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

    static void Empower(Player player, Deploys deploys, Drone drone, double now)
    {
        int count = 0;
        int limit = drone.Burst ? drone.TagsLeft : Math.Min(drone.TagsLeft, drone.PerPulse);
        int range = (int)Math.Round(drone.Range);
        lock (player.Area.Monsters)
            foreach (var (id, target) in player.Area.MonstersNear(drone.At, range)
                         .OrderBy(m => Distance(drone.At, m.Value.Walk.Position(now))))
            {
                if (count >= limit) break;
                if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.WorldHidden
                    || target.Effects[Stat.CannotBeTaggedBySentinel] != 0 || target.Effects[Stat.TaggedBySentinel] != 0
                    || target.TemporaryStats.ContainsKey(TagKey)
                    || (target.Variety is { } variety && Unempowerable.Contains(variety.Id))
                    || (drone.OnlyRare && target.Rarity != MonsterRarity.Rare)
                    || (drone.OnlyRareOrUnique && target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique))
                    || (drone.SkipNormal && target.Rarity == MonsterRarity.Normal)
                    || (drone.SkipRare && target.Rarity == MonsterRarity.Rare)
                    // Apex Sentinels "only target Rare and Unique monsters" (poewiki.net/wiki/Sentinel).
                    || (drone.Type == 2 && target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique))
                    // A Cosmic Apex empowers only its one map boss, from its level.
                    || (drone.Specific is ushort hash && (target.Variety?.Hash16 != hash || target.Level < drone.SpecificLevel))
                    || !ClientPathfinder.InReach(drone.At, target.Walk.Position(now), 0, range, 0, player.Layout.Sight, 1))
                    continue;
                var stats = new Dictionary<uint, int>(Escalated(drone));
                foreach (var stat in TagMod(player, drone, target)) stats[stat.Id] = stats.GetValueOrDefault(stat.Id) + stat.Min;
                target.SetTemporaryStats(TagKey, stats);
                if (stats.ContainsKey(Stat.BaseActorScalePlusPct)) Resize(player.Area, id, target);
                taggedBy.AddOrUpdate(target, new(drone.Type));
                // The setter publishes the life change.
                target.Life = target.MaxLife;
                if (visuals[drone.Type] != 0) player.Area.Buffs.Set(id, BuffRows.Spec(visuals[drone.Type], id, null));
                if (drone.PetrifyMs > 0)
                {
                    target.SetTemporaryStats(PetrifyKey, Petrify);
                    deploys.Petrified.Add((target, now + drone.PetrifyMs / 1000.0));
                }
                drone.Tagged++;
                count++;
                if (drone.DestroyOnTag && drone.Specific is not null) drone.Destroyed = true;
            }
        drone.TagsLeft -= count;
    }

    /// <summary>The monster mod an empowered enemy gets from the client's Mods (Domain 3): SentinelTag{rarity}Drone{1-3}
    /// grows it (base_actor_scale_+% 20 Stalker / 15 Pandemonium / 30 Apex), marks it tagged_by_sentinel and, from an Apex,
    /// gives 100% more Sentinel Power; a Cosmic Apex's map boss gets SentinelTagUniqueDroneMapBossUnique1 (500%, 150% more
    /// life).</summary>
    static IReadOnlyList<ModCatalog.ModStat> TagMod(Player player, Drone drone, SpawnedMonster target) =>
        ItemsFor(player).Mods.ById(drone.Specific is not null ? "SentinelTagUniqueDroneMapBossUnique1"
            : $"SentinelTag{target.Rarity}Drone{drone.Type + 1}")?.Stats ?? [];

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2);

    static async Task Expire(Player player, Deploys deploys, Drone drone, bool dismissed = false)
    {
        deploys.Active[drone.Type] = null;
        // The Controller lets a Pandemonium deploy more times per area and a dismissed Apex deploy again.
        bool again = (dismissed && drone.Redeploy)
            || deploys.Count[drone.Type] <= SentinelController.Drone(player, drone.Type, Stat.SentinelBCanBeDeployedXAdditionalTimes);
        deploys.Slots[drone.Type] = again ? Ready : Spent;
        try { await Hud(player, [2, (byte)drone.Type]); }
        finally
        {
            if (player.Instance is { } instance) await RemoveDrone(player, instance, drone.Id, "Sentinel expired");
        }
        await State(player, deploys);
    }

    /// <summary>What a drone gave this monster (its temporary stats under <see cref="TagKey"/>), if one empowered it.</summary>
    static IReadOnlyDictionary<uint, int>? TagOf(Player player, uint monster) => Tagged(player, monster)?.Stats;

    /// <summary>What a drone gave this monster and which Sentinel type it was.</summary>
    static (IReadOnlyDictionary<uint, int> Stats, int Type)? Tagged(Player player, uint monster)
    {
        if (monster == 0) return null;
        var monsters = player.Area.Monsters;
        lock (monsters)
            return monsters.TryGetValue(monster, out var m) && m.TemporaryStats.GetValueOrDefault(TagKey) is { } stats
                ? (stats, taggedBy.TryGetValue(m, out var type) ? type.Value : 0) : null;
    }

    /// <summary>An empowered enemy's experience: its bonus, and the character's experience as Sentinel Power for the
    /// Controller (once per kill; the gems' experience, asked second, gives none).</summary>
    static void Experience(ExperienceGain gain)
    {
        if (Tagged(gain.Player, gain.Monster.ObjectId) is not var (tag, type)) return;
        if (tag.GetValueOrDefault(Stat.MonsterSlainExperiencePlusPct) is int pct and > 0)
            gain.Experience = (uint)Math.Min(uint.MaxValue, gain.Experience * (1 + pct / 100.0));
        var player = gain.Player;
        var monster = gain.Monster;
        var powered = DeploysOf(player).Powered;
        lock (powered)
            if (!powered.Add(monster.ObjectId)) return;
        uint experience = gain.Experience;
        _ = Task.Run(async () =>
        {
            try { await SentinelController.Gain(player, type, monster, experience, tag); }
            catch (Exception e) { host?.Log($"Sentinel: Sentinel Power gain failed: {e.Message}"); }
        });
    }

    /// <summary>The Hollow-Eyed Skull: a rare enemy it empowered may give its modifiers to its killer for 20 seconds.</summary>
    static void Killed(KillContext kill)
    {
        var player = kill.Player;
        var monster = kill.Monster;
        if (monster.Rarity != MonsterRarity.Rare || player.PlayerLife == 0 || !KilledByPlayerOrOwned(kill)
            || monster.TemporaryStats.GetValueOrDefault(TagKey) is not { } tag
            || tag.GetValueOrDefault(Stat.SentinelMonsterGivesModsToKillerChancePct) is not (var chance and > 0)
            || !monster.Mods.Affixes.Any() || Random.Shared.Next(100) >= chance)
            return;
        player.StolenMods.Steal(monster.Mods, ItemsFor(player).Mods, AreaTime(player), 20);
    }

    static void Rewards(DropRoll roll)
    {
        if (roll.Cancel || TagOf(roll.Player, roll.Monster.ObjectId) is not { } tag) return;
        // The Megalomaniac's enemies drop nothing.
        if (tag.GetValueOrDefault(Stat.SentinelTagNoDrops) != 0)
        {
            roll.Cancel = true;
            return;
        }
        int countPct = tag.GetValueOrDefault(Stat.SentinelRewardCountPlusPct);
        int duplicatePct = tag.GetValueOrDefault(Stat.SentinelTagDuplicateRewardChancePct);
        var player = roll.Player;
        var drops = DropsFor(player);
        int level = roll.Monster.Level;
        var rng = Random.Shared;
        // The Cosmic Apex's fixed rewards, which the map's item quantity scales.
        double quantity = tag.GetValueOrDefault(Stat.SentinelMapQuantityAppliesToRewards) != 0
            ? 1 + Math.Max(0, MapModsOf(player)?.Get(Stat.MapItemDropQuantityPlusPct) ?? 0) / 100.0 : 1;
        foreach (var (stat, reward) in FixedRewards)
        {
            if (tag.GetValueOrDefault(stat) is not (var n and > 0)) continue;
            double exact = n * quantity;
            int total = (int)exact + (rng.NextDouble() < exact - (int)exact ? 1 : 0);
            for (int i = 0; i < total; i++)
                if (Roll(reward) is { } made) roll.Made.Add(made);
        }
        foreach (var (stat, reward) in RewardStats)
        {
            int permillage = tag.GetValueOrDefault(stat);
            if (permillage <= 0 || rng.Next(1000) >= permillage) continue;
            // Apex's reward count: each whole 100% one more reward, the rest a chance of one; each may duplicate.
            int count = 1 + countPct / 100 + (rng.Next(100) < countPct % 100 ? 1 : 0);
            for (int i = 0; i < count; i++)
                if (Roll(reward) is { } made)
                {
                    roll.Made.Add(made);
                    if (duplicatePct > 0 && rng.Next(100) < duplicatePct) roll.Made.Add(made);
                }
        }

        Item? Roll(Reward reward)
        {
            var rng = Random.Shared;
            return reward switch
            {
                Reward.Currency => drops.CurrencyDrop(level, rng, roll.Weights)?.Item,
                Reward.Unique => drops.UniqueDrop(level, rng)?.Item,
                Reward.Gem => drops.GemDrop(level, rng)?.Item,
                Reward.Map => drops.Map(level, roll.Monster.Rarity, Math.Clamp(level - 67, 0, 16), rng, chanceFactor: 1000)?.Item,
                Reward.Card => drops.Card(rng, level, roll.Weights)?.Item,
                Reward.Scarab => drops.Scarab(rng, level)?.Item,
                Reward.Armour => drops.RollRareArmour(level, roll.Monster.Rarity, rng)?.Item,
                // The Sentinel reward icon drops Sentinels, Power Cores and Recombinators (the wiki's Sentinel league
                // page); the split between them is an estimate.
                Reward.Sentinel when rng.NextDouble() < CraftingRewardChance
                    && SentinelItems.PickCurrency(ItemsFor(player), level, rng) is { } currency => currency,
                Reward.Sentinel => rng.NextDouble() < SentinelUniques.RewardChance
                        && SentinelUniques.Roll(player, level, rng) is { } unique ? unique
                    : SentinelItems.PickBase(ItemsFor(player), level, rng) is { } baseId
                        ? SentinelItems.Create(player, baseId, SentinelItems.PickRarity(rng), level, rng) : null,
                _ => null,
            };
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
