using System.Collections.Concurrent;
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
        Stat.SentinelMonsterGivesModsToKillerChancePct, Stat.LocalDisplaySentinelSpawnsWorms,
        Stat.SentinelTaggedMonstersDropXCurrencyRewards, Stat.SentinelTaggedMonstersDropXUniqueRewards,
        Stat.SentinelTaggedMonstersDropXMapRewards, Stat.SentinelTaggedMonstersDropXDivinationCardRewards,
        Stat.SentinelTaggedMonstersDropXFragmentRewards, Stat.SentinelTaggedMonstersDropXScarabRewards,
        Stat.SentinelTaggedMonstersDropXSentinelRewards,
    ];
    const byte Ready = 0, Deployed = 1, Spent = 2;
    /// <summary>Seconds between a drone's beams: its beam skill's cast time (SentinelTagBeamDrone1-3, 300/800/1200 ms).
    /// Stalker and Apex beam one enemy per pulse; a Pandemonium bursts once.</summary>
    static readonly double[] PulseSeconds = [.3, .8, 1.2];
    /// <summary>The drone's own skill id for its beam skill (the drone varieties' GrantedEffects SentinelTagBeamDrone1-3,
    /// granted in its create), so each pulse plays the drone's firing clip: a Stalker's quick cast_fast_01, and the
    /// Pandemonium's and Apex's cast_slow_01, whose event surges the core (LifeBatteryOrb's orb_surge).</summary>
    const ushort CastSkill = 0x4f20;
    static readonly int?[] castEffects = new int?[3];
    // Estimated: the drone's speed in grid cells per second, how often it catches up with its owner, how far from its
    // spot it may drift before it moves, and the spot itself (cells behind and beside its owner's heading, about two
    // character widths away, as in 3.18).
    const double FollowSpeed = 45, FollowSeconds = .25, FollowSlack = 3, Behind = 9, Beside = 5;
    // Estimated base distance in grid cells a chaining beam hops between enemies (3.18 does not publish it).
    const double ChainSpacing = 35;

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
    /// <summary>The empowering beams (MiscBeams, which SkillArtVariations sentinel_tag_beam gives the drones' skills) and
    /// how long one shows: the beam skills' cast times (SentinelTagBeamDrone1-3: 300/800/1200 ms), at least half a second
    /// so a Stalker's shows (an estimate; no .ot names the beam, so the server draws it).</summary>
    static readonly string[] BeamIds = ["SentinelBeamLaserRed", "SentinelBeamLaserBlue", "SentinelBeamLaserGold"];
    static readonly double[] BeamSeconds = [.5, .8, 1.2];
    static ushort?[] beams = new ushort?[3];

    /// <summary>A reward-chance stat (permillage per empowered enemy) and what it drops.</summary>
    enum Reward { Currency, Unique, Gem, Map, Card, Scarab, Armour, Weapon, Sentinel }

    static readonly (uint Stat, Reward Reward)[] RewardStats =
    [
        (Stat.SentinelTagCurrencyRewardChancePermillage, Reward.Currency),
        (Stat.SentinelTagUniqueRewardChancePermillage, Reward.Unique),
        (Stat.SentinelTagGemsRewardChancePermillage, Reward.Gem),
        (Stat.SentinelTagMapsRewardChancePermillage, Reward.Map),
        (Stat.SentinelTagDivinationcardsRewardChancePermillage, Reward.Card),
        (Stat.SentinelTagScarabsRewardChancePermillage, Reward.Scarab),
        (Stat.SentinelTagArmourRewardChancePermillage, Reward.Armour),
        (Stat.SentinelTagWeaponRewardChancePermillage, Reward.Weapon),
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

    /// <summary>The empowered enemy's stats its clients are told, as its other stats: tagged_by_sentinel and the rewards
    /// (the symbols over it are the display buffs of <see cref="ShowRewards"/>).</summary>
    static readonly uint[] Shown =
    [
        Stat.TaggedBySentinel,
        .. RewardStats.Select(r => r.Stat).Distinct(),
        Stat.SentinelTaggedMonstersDropXCurrencyRewards, Stat.SentinelTaggedMonstersDropXUniqueRewards,
        Stat.SentinelTaggedMonstersDropXMapRewards, Stat.SentinelTaggedMonstersDropXDivinationCardRewards,
        Stat.SentinelTaggedMonstersDropXFragmentRewards, Stat.SentinelTaggedMonstersDropXScarabRewards,
        Stat.SentinelTaggedMonstersDropXSentinelRewards,
    ];

    /// <summary>The 3.18.0e Apex bonus: % more rewards per level of the Rare or Unique enemy it empowers (an estimate:
    /// a level 83 map boss gets about one more reward in three).</summary>
    const double ApexRewardCountPctPerLevel = 0.4;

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

    /// <summary>What a deployment gives its character for the stat's milliseconds ("Character Gains … on deployment"),
    /// as the client's own BuffTemplates.</summary>
    static readonly (uint Stat, string Template)[] DeployBuffs =
    [
        (Stat.SentinelDronePlayerGainsAdrenalineOnSummonMs, "SentinelAdrenaline"),
        (Stat.SentinelDronePlayerGainsTailwindOnSummonMs, "SentinelPlayerTailwind"),
        (Stat.SentinelDronePlayerGainsUnholyMightOnSummonMs, "SentinelPlayerUnholyMight"),
        (Stat.SentinelDronePlayerGainsAcceleratingShrineOnSummonMs, "SentinelAccelerating"),
        (Stat.SentinelDronePlayerGainsResonatingShrineOnSummonMs, "SentinelResonating"),
        (Stat.SentinelDronePlayerGainsDiamondShrineOnSummonMs, "SentinelDiamond"),
        (Stat.SentinelDronePlayerGainsGloomShrineOnSummonMs, "SentinelGloom"),
        (Stat.SentinelDronePlayerGainsResistanceShrineOnSummonMs, "SentinelResistance"),
        (Stat.SentinelDronePlayerGainsMassiveShrineOnSummonMs, "SentinelMassive"),
        (Stat.SentinelDronePlayerGainsEchoingShrineOnSummonMs, "SentinelEchoing"),
        (Stat.SentinelDronePlayerGainsImpenetrableShrineOnSummonMs, "SentinelImpenetrable"),
        (Stat.SentinelDronePlayerGainsWarlordShrineOnSummonMs, "SentinelWarlord"),
        (Stat.SentinelDronePlayerGainsCrusaderShrineOnSummonMs, "SentinelCrusader"),
        (Stat.SentinelDronePlayerGainsRedeemerShrineOnSummonMs, "SentinelRedeemer"),
        (Stat.SentinelDronePlayerGainsHunterShrineOnSummonMs, "SentinelHunter"),
        (Stat.SentinelDronePlayerGainsVaalShrineOnSummonMs, "SentinelVaal"),
        (Stat.SentinelDronePlayerGainsEvolutionShrineOnSummonMs, "SentinelEvolution"),
    ];

    /// <summary>The charges a deployment fills to their maximum, for the stat's milliseconds ("for 15 seconds").</summary>
    static readonly (uint Stat, ChargeType Type)[] DeployCharges =
    [
        (Stat.SentinelDronePlayerGainsEnduranceChargeOnSummonMs, ChargeType.Endurance),
        (Stat.SentinelDronePlayerGainsFrenzyChargeOnSummonMs, ChargeType.Frenzy),
        (Stat.SentinelDronePlayerGainsPowerChargeOnSummonMs, ChargeType.Power),
    ];

    /// <summary>The auras a Sentinel uses while it is deployed (local_display_sentinel_uses_level_x_*_aura), with the
    /// client's BuffTemplates for them.</summary>
    static readonly (uint Stat, string Template)[] DroneAuras =
    [
        (Stat.LocalDisplaySentinelUsesLevelXAngerAura, "SentinelAngerAura"),
        (Stat.LocalDisplaySentinelUsesLevelXDeterminationAura, "SentinelDeterminationAura"),
        (Stat.LocalDisplaySentinelUsesLevelXFireResistAura, "SentinelFireResistAura"),
        (Stat.LocalDisplaySentinelUsesLevelXPurityAura, "SentinelPurityAura"),
        (Stat.LocalDisplaySentinelUsesLevelXHatredAura, "SentinelHatredAura"),
        (Stat.LocalDisplaySentinelUsesLevelXGraceAura, "SentinelGraceAura"),
        (Stat.LocalDisplaySentinelUsesLevelXColdResistAura, "SentinelColdResistAura"),
        (Stat.LocalDisplaySentinelUsesLevelXHasteAura, "SentinelHasteAura"),
        (Stat.LocalDisplaySentinelUsesLevelXWrathAura, "SentinelWrathAura"),
        (Stat.LocalDisplaySentinelUsesLevelXDisciplineAura, "SentinelDisciplineAura"),
        (Stat.LocalDisplaySentinelUsesLevelXLightningResistAura, "SentinelLightningResistAura"),
        (Stat.LocalDisplaySentinelUsesLevelXZealotryAura, "SentinelZealotryAura"),
        (Stat.LocalDisplaySentinelUsesLevelXMalevolenceAura, "SentinelMalevolenceAura"),
    ];

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BuffSpec?> Buffs = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (BuffSpec Stats, ushort Row)?> AuraSpecs = new();
    // A timed buff with this row gives its stats and no client buff (the core's own convention for stat-only grants).
    const ushort StatsOnlyRow = ushort.MaxValue;
    // The Sentinel aura templates' AuraRadius (60 for every one) and the ally/self aura filter of the client's auras.
    const byte AuraRadius = 60;
    const uint AuraAllies = 0x203;

    /// <summary>A Sentinel aura's stats as a timed buff of their own, and its BuffDefinitions row. The drone is the aura's
    /// source, as in 3.18: the player's own aura buffs (OwnAuras) replace every aura row whose source is the player, so a
    /// buff from the player would vanish from the client at once.</summary>
    static (BuffSpec Stats, ushort Row)? AuraOf(string template) => AuraSpecs.GetOrAdd(template, t =>
        BuffOf(t) is { } spec ? (spec with { Row = StatsOnlyRow }, spec.Row) : null);

    /// <summary>A BuffTemplates row as this mod's own timed buff. The player's Unholy Might and Tailwind are worked out
    /// from has_unholy_might and has_tailwind, which the templates' buffs do not grant.</summary>
    static BuffSpec? BuffOf(string template) => Buffs.GetOrAdd(template, t =>
    {
        try
        {
            var spec = BuffFromTemplate(t) with { Id = "sentinel." + t };
            return t switch
            {
                "SentinelPlayerUnholyMight" => spec with { Stats = [(Stat.HasUnholyMight, 1)] },
                "SentinelPlayerTailwind" => spec with { Stats = [.. spec.Stats, (Stat.HasTailwind, 1)] },
                _ => spec,
            };
        }
        catch (FormatException e)
        {
            host?.Log($"Sentinel: buff template {t} is unusable: {e.Message}");
            return null;
        }
    });

    /// <summary>One deployed drone.</summary>
    sealed class Drone
    {
        public required int Type;
        public required uint Id;
        public required MonsterCatalog.Variety Variety;
        public required int Duration;
        public required double Until;
        public int TagsLeft;
        public double NextPulse, NextFollow;
        /// <summary>It has empowered all it will and leaves on its next pulse.</summary>
        public bool Done;
        public (int X, int Y) At;
        /// <summary>Where its owner was at the last catch-up and which way they last went (a unit grid vector).</summary>
        public (int X, int Y) OwnerAt;
        public (double X, double Y) Heading = (.7071, .7071);
        /// <summary>Whether the drone was created with its beam skill, so a pulse can play it.</summary>
        public bool Casts;
        /// <summary>This pulse's beams, drawn once the enemies are empowered: from the drone (or, chaining, the enemy the
        /// beam hopped from) to each enemy.</summary>
        public readonly List<(uint From, (int X, int Y) FromAt, uint To, (int X, int Y) ToAt)> Beams = [];
        public required bool Burst;
        public required bool OnlyRare, OnlyRareOrUnique;
        /// <summary>The Controller's: seconds between beams (cast speed), beam reach (aggro radius), enemies per beam
        /// (beams and chains), the rarities it may not empower, and whether a dismissed Apex may deploy again.</summary>
        public required double Pulse, Range;
        public required int PerPulse;
        public required bool SkipNormal, SkipRare, Redeploy;
        /// <summary>How far a beam hops from an empowered enemy to the next (chaining_range_+% on the Sentinel and the
        /// Controller), or 0 when its beams do not chain.</summary>
        public double ChainReach;
        /// <summary>sentinel_refresh_on_use_chance_%: this deploy rolled to leave the Sentinel deployable once more.</summary>
        public bool Refresh;
        /// <summary>The percent chance an empowered Normal enemy is upgraded to Rare.</summary>
        public int UpgradeToRare;
        /// <summary>What the deployment gives its character, handed out on the area's next frame (timed buffs and
        /// charges change there): the buffs for so many milliseconds and the charges to fill.</summary>
        public List<(string Template, int Ms)>? Gifts;
        public List<(ChargeType Type, int Ms)>? Charges;
        /// <summary>The auras it uses while deployed (BuffTemplates Ids; The Benefactor's five), and whether its character
        /// has them yet.</summary>
        public List<string> Auras = [];
        public bool AuraOn;
        /// <summary>The Controller's: seconds an Apex saps the enemies it empowers, and the percent chance a Stalker
        /// duplicates a non-unique one.</summary>
        public int SapSeconds, DuplicatePct;
        /// <summary>The Controller's Pandemonium nodes still to act on deployment: refill the flasks and a Vaal skill's
        /// souls, and bring packs of monsters.</summary>
        public bool Refill, Packs;
        /// <summary>This pulse's enemies the Stalker rolled to duplicate, and where they stood.</summary>
        public List<(SpawnedMonster Target, (int X, int Y) At)>? Copies;
        /// <summary>What every enemy it empowers gets, kept on the monster as its temporary stats under
        /// <see cref="TagKey"/>: the combat stats, <see cref="Stat.MonsterSlainExperiencePlusPct"/> and the reward-chance
        /// stats in permillage. The core reads slain experience from the monster's mods, so only this mod's hooks act on
        /// those two.</summary>
        public required IReadOnlyDictionary<uint, int> Empowers;
        public required Player Owner;
        /// <summary>The load it deployed in: once that closes, it empowers, saps and brings nothing more.</summary>
        public required ModLoad Load;
        /// <summary>The Sentinel slots' item it deployed from (its id stays through charge changes): what a Cosmic Apex
        /// destroys.</summary>
        public required uint ItemId;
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
        /// <summary>The auras of drones that ended, taken off their character on the area's next frame.</summary>
        public readonly List<string> EndedAuras = [];
        /// <summary>Where The Infested's empowered enemies died, and their level: worms come out there on the next frame.</summary>
        public readonly ConcurrentQueue<((int X, int Y) At, byte Level)> Worms = new();
    }

    sealed class InstanceSentinels
    {
        public readonly Dictionary<string, Deploys> Characters = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The instance's area, whose empowered monsters lose their stats when the mod unloads.</summary>
        public GameArea? Area;
        /// <summary>The monsters the Sentinels brought into the area (a Pandemonium's packs, The Infested's worms, the
        /// Stalker's copies) by id, with the character whose Sentinel brought them: the ones still alive leave the area
        /// when the mod unloads.</summary>
        public readonly ConcurrentDictionary<uint, (SpawnedMonster Body, Player Owner)> Brought = new();
    }

    /// <summary>One load of the mod, from <see cref="Register"/> until <see cref="Clear"/> closes it. Core stops a module
    /// without waiting for a tick, deploy or spawn already running, so what must not outlive the unload (a deployed
    /// drone, a monster a Sentinel brought, a drone's Sap) is recorded under this lock, and only while it is open, by
    /// work started in this load: one recorded before Clear closes it is in the tables Clear reads after, and one that
    /// finds it closed is undone at once or not done. What Clear cannot undo (an upgrade's Normal leaving, a Cosmic
    /// Apex's item destroyed) is likewise done under it only while it is open. Lock order: area.Monsters, then this,
    /// then what it guards (an enemy's ailments; the save database, then the inventory, as a Cosmic Apex's item is
    /// destroyed and saved under it).</summary>
    sealed class ModLoad
    {
        public volatile bool Closed;
    }

    static ModLoad load = new();

    /// <summary>Remembers a monster a Sentinel brought, once its spawn answered with its id. One whose spawn answers once
    /// its load closed leaves at once.</summary>
    static void Brought(Player player, uint id, ModLoad current)
    {
        if (id == 0 || player.Instance is not { } instance) return;
        var area = player.Area;
        SpawnedMonster? body;
        lock (area.Monsters) body = area.Monsters.GetValueOrDefault(id);
        if (body is null) return;
        lock (current)
            if (!current.Closed)
            {
                var all = Of(instance);
                all.Area ??= area;
                // Killed forgets the ones that die; the dead it missed are forgotten now and then.
                if (all.Brought.Count >= 256)
                    foreach (var (old, entry) in all.Brought)
                        if (entry.Body.Dead) all.Brought.TryRemove(old, out _);
                all.Brought[id] = (body, player);
                return;
            }
        List<(uint, SpawnedMonster, Player)> late = [(id, body, player)];
        if (area.Driven && !area.Owned) area.Defer(a => Retire(a, instance, late, null));
        else Retire(area, instance, late, null);
    }

    static readonly ConditionalWeakTable<InstanceState, InstanceSentinels> instances = new();
    /// <summary>Which Sentinel type empowered a monster, for the Sentinel Power its death gives.</summary>
    static readonly ConditionalWeakTable<SpawnedMonster, StrongBox<int>> taggedBy = new();
    /// <summary>The Rares upgrades put in place of a natural pack's Normal enemy, with that pack: SpawnMonster gives a new
    /// monster no pack, and the Rare is still the area's own population (<see cref="Natural"/>).</summary>
    static readonly ConditionalWeakTable<SpawnedMonster, StrongBox<int>> adopted = new();
    /// <summary>The Apex drones whose Sap each enemy holds (one held application per drone, by its id), released when
    /// the mod unloads without touching a Sap of the character's own.</summary>
    static readonly ConditionalWeakTable<SpawnedMonster, HashSet<uint>> sappedBy = new();
    static byte rules;
    static IModuleContext? host;
    static MonsterCatalog.Variety?[] varieties = new MonsterCatalog.Variety?[3];
    static ushort[] visuals = new ushort[3];
    /// <summary>BuffDefinitions generic_league_reward_display (GenericLeagueRewardDisplay): one per reward symbol over an
    /// enemy (see <see cref="ShowRewards"/>).</summary>
    static ushort rewardDisplay;
    /// <summary>The reward symbol (GenericLeagueRewardTypes row) of each reward stat.</summary>
    static Dictionary<uint, uint> symbols = [];

    /// <summary>Each reward stat's GenericLeagueRewardTypes Id: the type the client's SentinelTaggedMonsterStats gave it
    /// in 3.18 (RewardType1 for the fixed rewards, RewardType2 for the chances).</summary>
    static readonly (uint Stat, string Type)[] SymbolTypes =
    [
        (Stat.SentinelTaggedMonstersDropXCurrencyRewards, "Currency"), (Stat.SentinelTaggedMonstersDropXUniqueRewards, "Uniques"),
        (Stat.SentinelTaggedMonstersDropXMapRewards, "Maps"), (Stat.SentinelTaggedMonstersDropXDivinationCardRewards, "DivinationCards"),
        (Stat.SentinelTaggedMonstersDropXFragmentRewards, "Fragments"), (Stat.SentinelTaggedMonstersDropXScarabRewards, "Scarabs"),
        (Stat.SentinelTaggedMonstersDropXSentinelRewards, "Sentinel"),
        (Stat.SentinelTagCurrencyRewardChancePermillage, "Currency"), (Stat.SentinelTagEssenceRewardChancePermillage, "Essences"),
        (Stat.SentinelTagUniqueRewardChancePermillage, "Uniques"), (Stat.SentinelTagGemsRewardChancePermillage, "Gems"),
        (Stat.SentinelTagMapsRewardChancePermillage, "Maps"), (Stat.SentinelTagTrinketsRewardChancePermillage, "Trinkets"),
        (Stat.SentinelTagArmourRewardChancePermillage, "Armour"), (Stat.SentinelTagWeaponRewardChancePermillage, "Weapon"),
        (Stat.SentinelTagFragmentsRewardChancePermillage, "Fragments"), (Stat.SentinelTagScarabsRewardChancePermillage, "Scarabs"),
        (Stat.SentinelTagDivinationcardsRewardChancePermillage, "DivinationCards"), (Stat.SentinelTagAbyssRewardChancePermillage, "Abyss"),
        (Stat.SentinelTagHarbingerRewardChancePermillage, "Harbinger"), (Stat.SentinelTagBreachRewardChancePermillage, "Breach"),
        (Stat.SentinelTagFossilsRewardChancePermillage, "Fossils"), (Stat.SentinelTagLegionRewardChancePermillage, "Legion"),
        (Stat.SentinelTagBlightRewardChancePermillage, "Blight"), (Stat.SentinelTagMetamorphosisRewardChancePermillage, "Metamorphosis"),
        (Stat.SentinelTagExpeditionRewardChancePermillage, "Expedition"), (Stat.SentinelTagHeistRewardChancePermillage, "Heist"),
        (Stat.SentinelTagRitualRewardChancePermillage, "Ritual"), (Stat.SentinelTagDeliriumRewardChancePermillage, "Delirium"),
        (Stat.SentinelTagSentinelRewardChancePermillage, "Sentinel"),
    ];

    /// <summary>Unload or reload: drones still out leave the world, since nothing would tick or remove them, the
    /// enemies they empowered lose their stats, glow and the Apex's Sap, the monsters the Sentinels brought leave the
    /// area, and the characters lose the deployment buffs and auras.</summary>
    internal static void Clear()
    {
        // First: from here on nothing deploys or records a brought monster or a drone's Sap (see ModLoad), so the tables
        // read below hold every one recorded.
        var ending = Volatile.Read(ref load);
        lock (ending) ending.Closed = true;
        ushort[] glows = [.. visuals.Append(rewardDisplay).Where(row => row != 0)];
        byte currentRules = rules;
        var logTo = host;
        // Taken now: the tables are emptied below, before a deferred undo runs.
        var saps = new Dictionary<SpawnedMonster, uint[]>(ReferenceEqualityComparer.Instance);
        foreach (var (monster, drones) in sappedBy)
            lock (drones) saps[monster] = [.. drones];
        foreach (var (instance, all) in instances)
        {
            List<Deploys> characters;
            lock (all.Characters) characters = [.. all.Characters.Values];
            // The aura icons its owner received from each drone.
            List<(uint Owner, uint Drone)> shown = [];
            foreach (var deploys in characters)
                for (int type = 0; type < 3; type++)
                    if (Interlocked.Exchange(ref deploys.Active[type], null) is { } drone)
                    {
                        deploys.Slots[type] = Spent;
                        if (drone.AuraOn) shown.Add((drone.Owner.Id, drone.Id));
                        _ = RemoveOnUnload(drone.Owner, instance, drone.Id, (byte)type, currentRules);
                    }
            if (all.Area is { } area)
            {
                var players = instance.PlayersSnapshot;
                void Undo(GameArea a)
                {
                    Unempower(a, glows, saps);
                    foreach (var player in players) RemoveBuffs(player);
                    foreach (var (owner, drone) in shown) a.Buffs.ClearSource(owner, drone);
                    // Read here: a spawn that answers before this frame is still in the table.
                    Retire(a, instance, [.. all.Brought.Select(e => (e.Key, e.Value.Body, e.Value.Owner))], logTo);
                    all.Brought.Clear();
                }
                if (area.Driven && !area.Owned) area.Defer(Undo);
                else Undo(area);
            }
        }
        instances.Clear();
        taggedBy.Clear();
        adopted.Clear();
        sappedBy.Clear();
        varieties = new MonsterCatalog.Variety?[3];
        Array.Clear(visuals);
        rewardDisplay = 0;
        wormEffect = -1;
        symbols = [];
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
        await RemoveFromWorld(owner, instance, id, "Sentinel removed as its mod unloads");
    }

    /// <summary>Ends the timed buffs a deployment gave (<see cref="BuffOf"/>'s "sentinel." ids), in the area's frame.</summary>
    static void RemoveBuffs(Player player)
    {
        foreach (var (_, template) in DeployBuffs) RemoveTimedBuffLocked(player, "sentinel." + template);
        foreach (var (_, template) in DroneAuras) RemoveTimedBuffLocked(player, "sentinel." + template);
    }

    static void Unempower(GameArea area, ushort[] glows, Dictionary<SpawnedMonster, uint[]> saps)
    {
        lock (area.Monsters)
            foreach (var (id, monster) in area.Monsters)
            {
                monster.RemoveTemporaryStats(PetrifyKey);
                // Only the drones' own applications: a Sap the character applied stays.
                if (saps.TryGetValue(monster, out var drones))
                    foreach (uint drone in drones) monster.RuleAilments.Release((int)AlternateKind.Sap, drone);
                if (!monster.RemoveTemporaryStats(TagKey)) continue;
                foreach (ushort row in glows) area.Buffs.ClearRow(id, row);
                Resize(area, id, monster);
                foreach (uint stat in Shown)
                    if (area.Stats.WrittenValue(id, stat) != 0) area.Stats.Set(id, stat, 0);
            }
    }

    /// <summary>The monsters the Sentinels brought that still live leave the area, in its frame: out of its monsters, out
    /// of the instance's replay of them to whoever enters later (MonsterOrigins), and off every client in the area (as
    /// core retires a Maven's actors); with nobody in it, only its record is dropped. The remaining count then goes out
    /// once for all of them.</summary>
    static void Retire(GameArea area, InstanceState instance, IEnumerable<(uint Id, SpawnedMonster Body, Player Owner)> brought,
        IModuleContext? logTo)
    {
        List<(uint Id, Player Owner)> gone = [];
        lock (area.Monsters)
            foreach (var (id, body, owner) in brought)
                if (!body.Dead && ReferenceEquals(area.Monsters.GetValueOrDefault(id), body) && area.Monsters.Remove(id))
                {
                    Despawned(body);
                    gone.Add((id, owner));
                }
        foreach (var (id, owner) in gone)
        {
            instance.World.MonsterOrigins.TryRemove(id, out _);
            var remove = InstanceProtocol.RemoveObject(id);
            string log = $"Sentinel's monster 0x{id:x} leaves as its mod unloads";
            if (area.Driven) area.Delta.RemoveSharedObject(id, remove, log);
            else area.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, owner, log);
        }
        if (gone.Count > 0 && LiveAreaPlayer(gone[0].Owner, instance) is { } live)
            _ = Task.Run(async () =>
            {
                try { await SendRemainingMonsters(live); }
                catch (Exception e) { logTo?.Log($"Sentinel: the remaining count after unloading failed: {e.Message}"); }
            });
    }

    // The reward symbols' size (% of their row's scale) and raise: estimates matched to the 3.18 league footage.
    const uint IconSize = 60, IconRaise = 35;

    /// <summary>The symbols of an empowered enemy's rewards over it, side by side (one display buff each, Tag = index + 1,
    /// as Legion's): the area writes them to every client, replays them to one that joins later, and <see cref="Killed"/>
    /// ends them. The client's generic_league_reward_display reads its list as [GenericLeagueRewardTypeVisuals row, size
    /// in % of the row's scale, raise, index, count] and attaches the row's animation over the monster.</summary>
    static void ShowRewards(GameArea area, uint id, IReadOnlyDictionary<uint, int> stats)
    {
        if (rewardDisplay == 0 || stats.GetValueOrDefault(Stat.SentinelTagNoDrops) != 0) return;
        var shown = SymbolTypes.Where(s => stats.GetValueOrDefault(s.Stat) > 0 && symbols.ContainsKey(s.Stat))
            .Select(s => symbols[s.Stat]).Distinct().Take(8).ToArray();
        area.Buffs.ClearRow(id, rewardDisplay);
        for (int i = 0; i < shown.Length; i++)
            area.Buffs.Set(id, new Buff(rewardDisplay, List: [shown[i], IconSize, IconRaise, (uint)i, (uint)shown.Length], Tag: (ushort)(i + 1)));
    }

    /// <summary>Shows the clients the size an enemy's stats give it, once they are added up again: the tag modifiers
    /// make empowered enemies larger (base_actor_scale_+%), and unloading the mod shrinks them back.</summary>
    static void Resize(GameArea area, uint id, SpawnedMonster monster) =>
        monster.AfterStatsRebuild((_, after) => area.Stats.Set(id, Stat.ActorScalePlusPct,
            ActorScale.Derive(after.ActorScalePct, after[Stat.CappedActorScalePlusPct],
                after[Stat.MetamorphosisBossActorScalePlusPctPermyriad], after[Stat.ActorScalePlusPctLimit])));

    /// <summary>Removes a drone, beam or monster the Sentinels brought from the world through a player still in the
    /// instance. The owner may be leaving or gone (a shared record from them is refused), so with nobody left only the
    /// area's retained create is dropped, which keeps it from being replayed to whoever enters later.</summary>
    static async Task RemoveFromWorld(Player owner, InstanceState instance, uint id, string log)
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
        // The instance's own area: the owner may be in another one by now, whose object ids overlap.
        instance.World.Area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, owner);
    }

    internal static void Register(string id, IModuleContext module)
    {
        Volatile.Write(ref load, new ModLoad());
        host = module;
        if (ClientTables.TableOrNull("Rulesets")?.First("Id", "SentinelRules") is not { Index: <= byte.MaxValue } ruleset)
        {
            module.Log("Sentinel: no SentinelRules ruleset in this client; deploying is off");
            return;
        }
        rules = (byte)ruleset.Index;
        byte? preload = ClientTables.TableOrNull("PreloadGroups")?.First("Id", "Sentinel") is { Index: <= byte.MaxValue } group
            ? (byte)group.Index : null;
        rewardDisplay = BuffRows.Find("generic_league_reward_display");
        if (ClientTables.TableOrNull("GenericLeagueRewardTypes") is { } types)
        {
            symbols = [];
            foreach (var (stat, type) in SymbolTypes)
                if (types.First("Id", type) is { } row) symbols[stat] = (uint)row.Index;
        }
        for (int type = 0; type < 3; type++)
        {
            visuals[type] = BuffRows.Find(Visuals[type]);
            beams[type] = ClientTables.TableOrNull("MiscBeams")?.First("Id", BeamIds[type]) is { Index: <= ushort.MaxValue } beam
                ? (ushort)beam.Index : null;
            castEffects[type] = ClientTables.TableOrNull("GrantedEffects")?.First("Id", $"SentinelTagBeamDrone{type + 1}")?.Index;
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

    /// <summary>Sends to the Sentinel HUD; nothing once the mod unloaded (<see cref="Clear"/> zeroes the ruleset).</summary>
    internal static Task Hud(Player player, byte[] payload) =>
        rules is var row and not 0 ? Send(player, InstanceRulesets.Data(row, payload), $"Sentinel HUD {payload[0]}") : Task.CompletedTask;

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
                // Taken as Clear takes it, so an unload at the same moment removes it only once.
                if (Interlocked.Exchange(ref deploys.Active[type], null) is { } drone)
                {
                    deploys.Slots[type] = Spent;
                    (gone ??= []).Add(drone);
                }
            if (gone is null) return;
            foreach (var drone in gone)
                try { await RemoveFromWorld(player, instance, drone.Id, "Sentinel left with its owner"); }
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
                // A spent drone waiting for its last beams is not dismissed (a dismissed Apex may deploy again).
                if (deploys.Active[type] is { Done: false } active) await Expire(player, deploys, active, dismissed: true);
                else await State(player, deploys);
                return true;
            }
            if (!CanAct(player) || !Eligible(player) || deploys.Slots[type] != Ready || !await Deploy(player, deploys, type))
                await State(player, deploys);
        }
        finally { deploys.Gate.Release(); }
        return true;
    }

    /// <summary>The Sentinel's level requirement, its client-half affixes counted (they come from
    /// <see cref="GameEvents.ItemExtraMods"/>, which needs the player's league).</summary>
    static int RequiredLevel(Player player, ItemCatalog catalog, Item item)
    {
        using var scope = new GameEvents.ItemLeagueScope(player);
        return item.RequiredLevel ?? (Item.LevelRequirementOf is { } req ? req(item)
            : ItemModStats.LevelRequirement(item, catalog.ByHash(item.TypeHash)?.DropLevel ?? 0, catalog.Mods));
    }

    static async Task<bool> Deploy(Player player, Deploys deploys, int type)
    {
        var current = Volatile.Read(ref load);
        if (current.Closed) return true;
        if (varieties[type] is not { } variety || !SentinelController.SlotUnlocked(player, type)
            || SentinelItems.Equipped(player, type) is not { } equipped) return false;
        var catalog = ItemsFor(player);
        var mods = catalog.Mods;
        var item = equipped.Slot.Item;
        var drone = equipped.Drone;
        // 3.18.0d: the character's level no longer keeps a Sentinel from deploying in Act areas.
        if (!IsCampaignCombatArea(player.Layout.Id) && player.Pools.Level < RequiredLevel(player, catalog, item)) return false;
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
            TagsLeft = tags, At = at, OwnerAt = at,
            Burst = type == 1 || Sum(Stat.LocalSentinelOnlyOneUse) != 0,
            OnlyRare = Sum(Stat.LocalSentinelOnlyTagRare) != 0,
            OnlyRareOrUnique = Sum(Stat.LocalSentinelOnlyTagRareOrUnique) != 0,
            Pulse = PulseSeconds[type] / Math.Max(.1, 1 + (Sum(Stat.BaseCastSpeedPlusPct) + Tree(Stat.BaseCastSpeedPlusPct)) / 100.0),
            Range = variety.AggroRange * Math.Max(.1, 1 + (Sum(Stat.MonsterAggroRadiusPlusPct) + Tree(Stat.MonsterAggroRadiusPlusPct)) / 100.0),
            PerPulse = Math.Clamp((1 + Sum(Stat.SentinelTagBeamNumberOfBeams) + Tree(Stat.SentinelTagBeamNumberOfBeams))
                * (1 + Sum(Stat.NumberOfChains) + Tree(Stat.NumberOfChains)), 1, 50),
            SkipNormal = Tree(Stat.SentinelACannotTagNormal) != 0,
            SkipRare = Tree(Stat.SentinelCCannotTagRare) != 0,
            Redeploy = Tree(Stat.SentinelCCanBeRedeployedAfterDismissal) != 0,
            Empowers = Empowers(empowerment, Sum, Tree), Owner = player, Load = current, ItemId = equipped.Slot.Id,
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
        // Pandemonium beams chain between enemies, and chains on the Sentinel or the Controller make the others' beams chain too.
        if (active.Burst || Sum(Stat.NumberOfChains) + Tree(Stat.NumberOfChains) > 0)
            active.ChainReach = ChainSpacing * Math.Max(0, 1 + (Sum(Stat.ChainingRangePlusPct) + Tree(Stat.ChainingRangePlusPct)) / 100.0);
        active.Refresh = Random.Shared.Next(100) < Sum(Stat.SentinelRefreshOnUseChancePct);
        active.UpgradeToRare = Sum(Stat.SentinelTagUpgradeTargetToRarePct) + Tree(Stat.SentinelTagUpgradeTargetToRarePct);
        foreach (var (stat, template) in DeployBuffs)
            if (Sum(stat) is int ms and > 0) (active.Gifts ??= []).Add((template, ms));
        foreach (var (stat, charge) in DeployCharges)
            if (Sum(stat) is int ms and > 0) (active.Charges ??= []).Add((charge, ms));
        foreach (var (stat, template) in DroneAuras)
            if (Sum(stat) > 0) active.Auras.Add(template);
        if (type == 2) active.SapSeconds = Tree(Stat.SentinelCSapTaggedMonstersForXSeconds);
        if (type == 0) active.DuplicatePct = Tree(Stat.SentinelADuplicateNonUniqueMonstersPct);
        active.Refill = type == 1 && Tree(Stat.SentinelBRestoreFlaskChargesAndSoulsOnDeploy) != 0;
        active.Packs = type == 1 && Tree(Stat.SentinelBSpawnPacksOnDeploy) != 0;
        active.NextPulse = now + active.Pulse;
        active.NextFollow = now + FollowSeconds;
        await RegisterMonsterType(player, (ushort)variety.Row, level, "Sentinel drone type");
        var cast = castEffects[type] is int effect ? SkillsFor(player).FindByRow(CastSkill, effect, level) : null;
        active.Casts = cast is not null;
        var body = new MonsterObject(at.X, at.Y, 1, variety.ComponentsOrBase, StateMachine: States(active, now), Team: 0,
            Skills: cast is null ? null : [cast], Stats: [(Stat.MaximumLife, 1), (Stat.HideMiniLifeBar, 1)])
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
        // Its Actor basic_action "Emerge" plays emerge_01, whose event pops the red core open (LifeBatteryOrb's orb_pop).
        if (SkillsFor(player).ActionSkillId("Emerge") is { } emerge)
            await SendWorldRecord(player, active.Id, InstanceProtocol.ActionStartedNow(active.Id, at.X, at.Y, at.X, at.Y,
                emerge, player.NextActionSequence(), 0x0800, active.Id), null);

        // Published only while its load is open: Clear, which closes it first, then finds it here and removes it; one
        // that finds it closed leaves the world again, its charge given back.
        bool published;
        lock (current)
            if (published = !current.Closed)
            {
                deploys.Active[type] = active;
                deploys.Slots[type] = Deployed;
                deploys.Count[type]++;
            }
        if (!published)
        {
            await RemoveFromWorld(player, player.Instance, active.Id, "Sentinel removed as its mod unloads");
            if (spend) await RefundCharge(player, equipped.Slot.Id, drone, mods);
            return true;
        }
        // Not once an unload closed it since: Clear has already shown the slot spent.
        if (!current.Closed) await Hud(player, new BlobWriter().U8(1).U8((byte)type).U32(active.Id).ToArray());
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
            // Core already applies MonsterSlainExperiencePlusPct to player/gem XP; sentinel_tagged_sentinel_experience_+%
            // is carried separately for Sentinel Power gain, not added to player XP.
            [Stat.MonsterSlainExperiencePlusPct] = (int)Math.Round(e),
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
        if (tree(Stat.SentinelRewardsMoreLikelyLessCommonTypes) != 0) LessCommon(stats);
        // Kept with the reward chances for the death: more rewards (Apex) and a chance to duplicate each.
        int rewardCount = sum(Stat.SentinelRewardCountPlusPct) + tree(Stat.SentinelRewardCountPlusPct);
        if (rewardCount > 0) stats[Stat.SentinelRewardCountPlusPct] = rewardCount;
        int duplicateChance = sum(Stat.SentinelTagDuplicateRewardChancePct) + tree(Stat.SentinelTagDuplicateRewardChancePct);
        if (duplicateChance > 0) stats[Stat.SentinelTagDuplicateRewardChancePct] = duplicateChance;
        return stats;
    }

    /// <summary>The Controller's "Rewards are more likely to be less common types" (3.18 published no numbers; ours):
    /// each reward chance below the Sentinel's highest moves to the geometric mean of the two, then all are scaled
    /// back to the total they had, so the rarer types gain what the common ones lose. Whole permillages: each takes its
    /// share rounded down (at least 1), and what rounding left goes to the largest remainders, so the total stays.</summary>
    static void LessCommon(Dictionary<uint, int> stats)
    {
        var chances = RewardStats.Where(r => stats.ContainsKey(r.Stat)).Select(r => r.Stat).Distinct().ToList();
        if (chances.Count < 2) return;
        int top = chances.Max(s => stats[s]);
        int total = chances.Sum(s => stats[s]);
        var moved = chances.ToDictionary(s => s, s => Math.Sqrt((double)stats[s] * top));
        double scale = total / moved.Values.Sum();
        var shares = chances.Select(s => (Stat: s, Exact: moved[s] * scale)).ToList();
        foreach (var (stat, exact) in shares) stats[stat] = Math.Max(1, (int)Math.Floor(exact));
        int left = total - chances.Sum(s => stats[s]);
        foreach (var (stat, _) in shares.OrderByDescending(s => s.Exact - Math.Floor(s.Exact)).ThenBy(s => s.Stat))
        {
            if (left <= 0) break;
            stats[stat]++;
            left--;
        }
        // The floor of 1 took more than rounding left: the largest give it back.
        foreach (var (stat, _) in shares.OrderByDescending(s => s.Exact).ThenBy(s => s.Stat))
        {
            if (left >= 0) break;
            int give = Math.Min(-left, stats[stat] - 1);
            stats[stat] -= give;
            left += give;
        }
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
        "Sentinel tags and lifetime", Still(player, drone));

    /// <summary>Whether the drone is still out when its record leaves: a queued record for a drone already removed
    /// would otherwise land on a placeholder (and its id may be reused).</summary>
    static Func<bool> Still(Player player, Drone drone)
    {
        var deploys = DeploysOf(player);
        return () => deploys.Active[drone.Type] == drone;
    }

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
        var current = Volatile.Read(ref load);
        if (player.Instance is null || current.Closed) return;
        var deploys = DeploysOf(player);
        double now = AreaTime(player);
        bool due = deploys.Petrified.Count > 0 || deploys.EndedAuras.Count > 0 || !deploys.Worms.IsEmpty;
        foreach (var d in deploys.Active)
            if (d is not null && (now >= d.NextPulse || now >= d.NextFollow || now >= d.Until || Giving(d))) due = true;
        if (!due || !deploys.Gate.Wait(0)) return;
        try
        {
            Recover(player, deploys, now);
            if (!deploys.Worms.IsEmpty)
            {
                List<((int X, int Y) At, byte Level)> deaths = [];
                while (deaths.Count < WormDeathsPerTick && deploys.Worms.TryDequeue(out var death)) deaths.Add(death);
                await SpawnWorms(player, deaths, current);
            }
            foreach (string aura in deploys.EndedAuras)
                // Another deployed Sentinel with the same aura keeps it.
                if (!deploys.Active.Any(d => d is { AuraOn: true } && d.Auras.Contains(aura)) && AuraOf(aura) is { } spec)
                    RemoveTimedBuffLocked(player, spec.Stats.Id);
            deploys.EndedAuras.Clear();
            for (int type = 0; type < 3; type++)
            {
                // The unload's own removal (Clear) takes over from here.
                if (current.Closed) break;
                if (deploys.Active[type] is { } giving && Giving(giving))
                {
                    Give(player, giving, now);
                    Settle(player, giving);
                }
                else if (deploys.Active[type] is { AuraOn: true } shining)
                {
                    ShowAuras(player, shining);
                    Settle(player, shining);
                }
                if (deploys.Active[type] is { } arriving && (arriving.Refill || arriving.Packs)) await Arrive(player, arriving);
                if (deploys.Active[type] is not { } drone) continue;
                if (now < drone.NextPulse && now < drone.Until)
                {
                    if (now >= drone.NextFollow) await Follow(player, drone, now);
                    continue;
                }
                if (current.Closed) break;
                if (!CanAct(player) || now >= drone.Until || drone.Done || (drone.TagsLeft <= 0 && !drone.Passive))
                {
                    await Expire(player, deploys, drone);
                    continue;
                }
                drone.NextPulse = now + drone.Pulse;
                await Follow(player, drone, now);
                if (drone.Passive) continue;
                int before = drone.TagsLeft;
                if (Empower(player, deploys, drone, now) is { } upgrades) await Upgrade(player, deploys, drone, upgrades);
                if (drone.Copies is not null) await Duplicate(player, deploys, drone);
                await Beam(player, drone);
                // Clear undid this pulse's tags: a Cosmic Apex is not used up by them.
                if (current.Closed) break;
                if (drone.TagsLeft != before) await UpdateDrone(player, drone, now);
                if (drone.Destroyed) await Destroy(player, drone);
                // A spent drone (a Pandemonium empowers everything in reach with one burst) goes once its last beams,
                // which leave from its core, have shown: on its next pulse, above.
                if (drone.Destroyed || drone.TagsLeft <= 0 || (drone.Burst && drone.TagsLeft != before))
                {
                    drone.Done = true;
                    // From now: the beams were sent after this tick's upgrades and spawns.
                    drone.NextPulse = Math.Max(drone.NextPulse, AreaTime(player) + BeamSeconds[drone.Type]);
                }
            }
        }
        finally { deploys.Gate.Release(); }
    }

    static bool Giving(Drone drone) => drone.Gifts is not null || drone.Charges is not null || (drone.Auras.Count > 0 && !drone.AuraOn)
        || drone.Refill || drone.Packs;

    /// <summary>A Pandemonium's deployment with the Controller's nodes: "restore all of the Character's Flask Charges",
    /// "grant maximum Vaal Souls to one of the Character's Vaal Skills" and "spawn packs of Monsters", in the area's
    /// frame before its burst, which empowers those packs too.</summary>
    static async Task Arrive(Player player, Drone drone)
    {
        bool refill = drone.Refill, packs = drone.Packs;
        drone.Refill = drone.Packs = false;
        if (drone.Load.Closed) return;
        if (refill)
        {
            // The souls first, under the monsters' lock as core's own gains (VaalSouls.cs), where core lets them be gained.
            bool gained = false;
            if (CanGainSouls(player))
                lock (player.Area.Monsters)
                {
                    RefreshVaalSouls(player);
                    var open = player.VaalSouls.Read().Where(b => b.Current < b.Capacity).ToArray();
                    if (open.Length > 0)
                    {
                        var only = new HashSet<uint> { open[Random.Shared.Next(open.Length)].ActiveSkillsRow };
                        while (player.VaalSouls.GainEligible(only)) gained = true;
                    }
                }
            if (gained) await SendVaalSouls(player);
            await GainFlaskCharges(player, (_, _) => 1000, "Pandemonium Sentinel deployed");
        }
        if (packs) await SpawnPacks(player, drone.Load);
    }

    /// <summary>Whether the character may gain Vaal souls now: core's checks on a kill's soul (VaalSouls.cs) — soul gain
    /// prevention, Vaal Immortal Call and the cannot-gain-souls stats among them.</summary>
    static bool CanGainSouls(Player player)
    {
        double now = AreaTime(player);
        if (player.Closed || player.LeavingArea || player.VaalSoulsRetired || player.Paused || player.PlayerLife == 0
            || InTown(player) || VaalImmortalCallActive(player, now) || player.VaalPreventionUntil > ProjectileWorldTime(player))
            return false;
        var stats = CharacterPlayerStats(player);
        return stats.GetValueOrDefault(Stat.HasSoulGainPrevention) == 0 && stats.GetValueOrDefault(Stat.CannotGainSouls) == 0
            && stats.GetValueOrDefault(Stat.VirtualCannotGainSouls) == 0;
    }

    // Ours (3.18 published no numbers): a Pandemonium's packs, of four to six Normal monsters each, this far from the
    // character in grid cells, their monsters this far from the pack's centre.
    const int PandemoniumPacks = 2, PackDistance = 25;
    const double PackInner = 3, PackOuter = 7;

    /// <summary>Packs of the area's own kinds of monster at its level, a short way from the character.</summary>
    static async Task SpawnPacks(Player player, ModLoad current)
    {
        var kinds = PackKinds(player);
        if (kinds.Count == 0) return;
        byte level = AreaLevel(player);
        var at = player.Walk.Position(AreaTime(player));
        // In bulk (no wait for each birth) and counted once, as core populates an area.
        double first = Random.Shared.NextDouble() * Math.Tau;
        using (HoldMonstersRemaining(player))
            for (int pack = 0; pack < PandemoniumPacks; pack++)
            {
                var variety = kinds[Random.Shared.Next(kinds.Count)];
                // A centre on open ground, the packs on different sides of the character: a few directions around
                // its side, then nearer, then any side (a narrow passage), else beside the character.
                var centre = at;
                for (int tries = 0; tries < 12; tries++)
                {
                    double angle = tries < 8
                        ? first + pack * Math.Tau / PandemoniumPacks + (Random.Shared.NextDouble() - .5) * (1 + tries * .4)
                        : Random.Shared.NextDouble() * Math.Tau;
                    double distance = tries < 4 ? PackDistance : PackDistance * .6;
                    int cx = at.X + (int)Math.Round(Math.Cos(angle) * distance), cy = at.Y + (int)Math.Round(Math.Sin(angle) * distance);
                    if (player.Layout.WalkableFor(cx, cy, 1)) { centre = (cx, cy); break; }
                }
                // Its monsters loosely around the centre, each facing its own way.
                int count = Random.Shared.Next(4, 7);
                double turn = Random.Shared.NextDouble() * Math.Tau;
                // Stops when the mod unloads (Brought sends the ones already on the way away again).
                for (int i = 0; i < count && !current.Closed; i++)
                {
                    double angle = turn + i * Math.Tau / count + (Random.Shared.NextDouble() - .5) * .8;
                    double reach = PackInner + Random.Shared.NextDouble() * (PackOuter - PackInner);
                    if (Ground(player, (centre.X + (int)Math.Round(Math.Cos(angle) * reach),
                        centre.Y + (int)Math.Round(Math.Sin(angle) * reach))) is not { } spot) continue;
                    Brought(player, await SpawnMonster(player, variety, level, MonsterRarity.Normal, spot.X, spot.Y,
                        unrisen: false, alone: true, rotation: (float)(Random.Shared.NextDouble() * Math.Tau), bulk: true), current);
                }
            }
        await SendRemainingMonsters(player);
    }

    /// <summary>The kinds of monster the instance's own packs hold, as drawn for it (<see cref="InstancePacks"/>), whether
    /// or not any still stands: a cleared area brings its packs too. Without a draw (an area the pack catalog does not
    /// know), the kinds of the area's natural monsters still alive.</summary>
    static List<MonsterCatalog.Variety> PackKinds(Player player)
    {
        var kinds = new List<MonsterCatalog.Variety>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (InstancePacks(player)?.Scattered is { Count: > 0 } scattered)
            foreach (var (pack, _) in scattered)
                foreach (var (row, _) in pack.Entries)
                    if (Monsters.Find(row.ToString()) is { Supported: true } kind && seen.Add(kind.Id)) kinds.Add(kind);
        if (kinds.Count > 0) return kinds;
        lock (player.Area.Monsters)
            return [.. player.Area.Monsters.Values.Where(m => !m.Dead && Duplicable(m)).Select(m => m.Variety!).Distinct()];
    }

    /// <summary>Gives a new deployment's buffs, charges and auras to its character, in the area's frame.</summary>
    static void Give(Player player, Drone drone, double now)
    {
        if (drone.Gifts is { } gifts)
        {
            drone.Gifts = null;
            foreach (var (template, ms) in gifts)
                if (BuffOf(template) is { } spec) GainTimedBuff(player, spec, ms / 1000.0);
        }
        if (drone.Charges is { } charges)
        {
            drone.Charges = null;
            var session = ChargesOf(player);
            foreach (var (type, ms) in charges)
                session.Enqueue(new ChargeEvent.Grant(type, session.Limits(type).Maximum, "Sentinel deployed") { DurationMs = ms });
        }
        if (drone.Auras.Count > 0 && !drone.AuraOn)
        {
            drone.AuraOn = true;
            foreach (string aura in drone.Auras)
                if (AuraOf(aura) is { } spec) GainTimedBuff(player, spec.Stats, Math.Max(.1, drone.Until - now));
            ShowAuras(player, drone);
        }
    }

    /// <summary>The drone draws its auras and its owner shows their icons, received from the drone. Stated again every
    /// tick: a retired combat (a reload, an ascendancy or Rage policy change) ends every buff the player shows.</summary>
    static void ShowAuras(Player player, Drone drone)
    {
        foreach (string aura in drone.Auras)
            if (AuraOf(aura) is { } spec)
            {
                player.Area.Buffs.Keep(drone.Id, new(spec.Row, drone.Id, AuraSource: true, DisplayState: 0)
                    { AuraRadius = AuraRadius, AuraFilter = AuraAllies });
                player.Area.Buffs.Keep(player.Id, new(spec.Row, drone.Id));
            }
    }

    /// <summary>After <see cref="Give"/> or <see cref="ShowAuras"/>: if the mod began unloading meanwhile, takes back what
    /// they gave. The lock orders this with <see cref="Clear"/>: either the load was still open here, and Clear, which
    /// closes it first, then sees the drone's auras and ends them, or it was closed and this ends them.</summary>
    static void Settle(Player player, Drone drone)
    {
        lock (drone.Load)
            if (!drone.Load.Closed) return;
        RemoveBuffs(player);
        player.Area.Buffs.ClearSource(player.Id, drone.Id);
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

    /// <summary>A Cosmic Apex that empowered its monster is destroyed: the item it deployed from leaves its slot, if it is
    /// still there. Taken under its load's lock, and only while that is open (see <see cref="ModLoad"/>): once an unload
    /// closed it, Clear undoes the pulse's empowerment and the item stays. The client hears of it outside the lock.</summary>
    static async Task Destroy(Player player, Drone drone)
    {
        var items = ItemsOf(player);
        PlayerInventories.Consumption? taken;
        bool closed;
        lock (drone.Load)
            taken = (closed = drone.Load.Closed) ? null : items.ConsumeOne(SentinelItems.DroneRow, drone.ItemId);
        if (taken is null)
        {
            if (!closed) host?.Log($"Sentinel: the Cosmic Apex 0x{drone.Id:x}'s item 0x{drone.ItemId:x} is no longer in its slot");
            return;
        }
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(SentinelItems.DroneRow),
            items.NextRevision(SentinelItems.DroneRow), [drone.ItemId], taken.Left is { } left ? [left] : []),
            "Sentinel destroyed on empowering its monster");
    }

    /// <summary>The drone keeps to its spot behind and beside its owner, trailing as they move.</summary>
    static async Task Follow(Player player, Drone drone, double now)
    {
        drone.NextFollow = now + FollowSeconds;
        var spot = Spot(player, drone, player.Walk.Position(now));
        double distance = Math.Sqrt(Distance(spot, drone.At));
        if (distance <= FollowSlack) return;
        drone.At = spot;
        await SendWorldRecord(player, drone.Id, InstanceProtocol.MoveTo(drone.Id, spot.X, spot.Y,
            (float)Math.Max(.1, distance / FollowSpeed), InstanceProtocol.FollowTerrain), null, Still(player, drone));
    }

    /// <summary>Behind its owner's last heading and to one side, drawn in toward them where that is not open ground.</summary>
    static (int X, int Y) Spot(Player player, Drone drone, (int X, int Y) owner)
    {
        double dx = owner.X - drone.OwnerAt.X, dy = owner.Y - drone.OwnerAt.Y, moved = Math.Sqrt(dx * dx + dy * dy);
        if (moved >= 2) drone.Heading = (dx / moved, dy / moved);
        drone.OwnerAt = owner;
        var (hx, hy) = drone.Heading;
        foreach (double scale in (ReadOnlySpan<double>)[1, .5])
        {
            int x = (int)Math.Round(owner.X + (-hx * Behind - hy * Beside) * scale);
            int y = (int)Math.Round(owner.Y + (-hy * Behind + hx * Beside) * scale);
            // Without a walk map every cell counts as open ground, so the grid's edge bounds the spot as well.
            if (x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH && player.Layout.WalkableFor(x, y, 1))
                return (x, y);
        }
        return owner;
    }

    /// <summary>One pulse: the drone's beams empower the nearest enemies in reach, a chaining beam hopping on from each
    /// it landed on. Returns the Normal enemies the roll upgrades to Rare, which are replaced (outside the lock) and
    /// empowered as their Rare.</summary>
    static List<Upgrading>? Empower(Player player, Deploys deploys, Drone drone, double now)
    {
        int count = 0;
        int limit = drone.Burst ? drone.TagsLeft : Math.Min(drone.TagsLeft, drone.PerPulse);
        int range = (int)Math.Round(drone.Range), hop = (int)Math.Round(drone.ChainReach);
        var sight = player.Layout.Sight;
        List<Upgrading>? upgrades = null;
        // Where this pulse's beams already landed: a chaining beam hops on from each of them.
        var landed = new List<(uint Id, (int X, int Y) At)>();
        lock (player.Area.Monsters)
        {
            var candidates = player.Area.MonstersNear(drone.At, range + hop * Math.Min(limit, 4))
                .Where(m => Empowerable(drone, m.Value))
                .Select(m => (Id: m.Key, Target: m.Value, At: m.Value.Walk.Position(now)))
                .OrderBy(c => Distance(drone.At, c.At)).ToList();
            while (count < limit)
            {
                (uint Id, (int X, int Y) At) from = (drone.Id, drone.At);
                int pick = candidates.FindIndex(c =>
                {
                    if (ClientPathfinder.InReach(drone.At, c.At, 0, range, 0, sight, 1)) return true;
                    if (hop <= 0) return false;
                    int hopped = landed.FindIndex(l => ClientPathfinder.InReach(l.At, c.At, 0, hop, 0, sight, 1));
                    if (hopped < 0) return false;
                    from = landed[hopped];
                    return true;
                });
                if (pick < 0) break;
                var (id, target, at) = candidates[pick];
                candidates.RemoveAt(pick);
                landed.Add((id, at));
                count++;
                if (drone.UpgradeToRare > 0 && Upgradable(target) && Random.Shared.Next(100) < drone.UpgradeToRare)
                {
                    (upgrades ??= []).Add(new(id, target, at, from.Id, from.At));
                    continue;
                }
                if (Tag(player, deploys, drone, id, target, now)) drone.Beams.Add((from.Id, from.At, id, at));
            }
        }
        drone.TagsLeft -= count;
        return upgrades;
    }

    /// <summary>Empowers one enemy; false once the drone's load closed (the mod is unloading), when it does nothing.</summary>
    static bool Tag(Player player, Deploys deploys, Drone drone, uint id, SpawnedMonster target, double now, bool copy = false)
    {
        // Called under the area's monster lock, which the unload's Unempower takes after closing the load: an enemy
        // empowered before that is undone with the rest, and none is empowered after.
        if (drone.Load.Closed) return false;
        // The Controller's "Stalker Sentinels have X% chance to duplicate non-unique Enemies when they are Empowered".
        if (!copy && drone.DuplicatePct > 0 && Duplicable(target) && Random.Shared.Next(100) < drone.DuplicatePct)
            (drone.Copies ??= []).Add((target, target.Walk.Position(now)));
        // The Controller's "Apex Sentinels Sap Enemies for X Seconds with maximum effect on Empowering them".
        // Core's immunities to Sap (MonsterAlternateAilments.AlternateImmune), and none while a monster enters.
        if (drone.SapSeconds > 0 && AlternateAilmentOf(AlternateKind.Sap) is var sap && !target.EntranceGrace
            && target.Effects[sap.Immune] == 0 && target.Effects[sap.CannotBe] == 0 && target.Effects[sap.BaseCannotBe] == 0
            && target.Effects[sap.VirtualCannotBe] == 0 && target.Effects[Stat.ImmuneToElementalAilments] == 0
            && target.Effects[Stat.CannotReceiveElementalAilments] == 0)
        {
            // Held under the drone's id, credited to its character: an application of its own, which the mod's unload
            // releases (Unempower) and a Sap of the character's own neither replaces nor is replaced by. It lasts the
            // node's seconds exactly: a held effect ends at its time, which the enemy's ailment expiry rate leaves alone.
            // Held and recorded only while the load is open (Clear reads the record right after closing it).
            lock (drone.Load)
                if (!drone.Load.Closed)
                {
                    target.RuleAilments.Hold((int)AlternateKind.Sap, drone.Id, now, now + drone.SapSeconds, sap.Cap, player.Id);
                    var drones = sappedBy.GetOrCreateValue(target);
                    lock (drones) drones.Add(drone.Id);
                }
        }
        var stats = new Dictionary<uint, int>(Escalated(drone));
        foreach (var stat in TagMod(player, drone, target)) stats[stat.Id] = stats.GetValueOrDefault(stat.Id) + stat.Min;
        // 3.18.0e: "Apex Sentinels now add slightly more rewards to Rare and Unique monsters based on the level of the
        // monster." No client stat carries it, so it is more reward count per monster level (an estimate).
        if (drone.Type == 2 && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
            stats[Stat.SentinelRewardCountPlusPct] = stats.GetValueOrDefault(Stat.SentinelRewardCountPlusPct)
                + (int)Math.Round(target.Level * ApexRewardCountPctPerLevel);
        // "Empowering an enemy also has a chance for it to gain an additional reward, displayed by an icon over them"
        // (poewiki.net/wiki/Sentinel): each chance is rolled now, a won one kept as certain (1000‰) for the death.
        foreach (var (stat, _) in RewardStats)
            if (stats.GetValueOrDefault(stat) is var chance and > 0)
            {
                if (Random.Shared.Next(1000) < chance) stats[stat] = 1000;
                else stats.Remove(stat);
            }
        target.SetTemporaryStats(TagKey, stats);
        if (stats.ContainsKey(Stat.BaseActorScalePlusPct)) Resize(player.Area, id, target);
        foreach (uint stat in Shown)
            if (stats.GetValueOrDefault(stat) is var value and not 0) player.Area.Stats.Set(id, stat, value);
        ShowRewards(player.Area, id, stats);
        taggedBy.AddOrUpdate(target, new(drone.Type));
        // The setter publishes the life change.
        target.Life = target.MaxLife;
        // Read once: an unload zeroes the rows.
        if (visuals[drone.Type] is var visual and not 0) player.Area.Buffs.Set(id, BuffRows.Spec(visual, id, null));
        if (drone.PetrifyMs > 0)
        {
            target.SetTemporaryStats(PetrifyKey, Petrify);
            deploys.Petrified.Add((target, now + drone.PetrifyMs / 1000.0));
        }
        drone.Tagged++;
        if (drone.DestroyOnTag && drone.Specific is not null) drone.Destroyed = true;
        return true;
    }

    /// <summary>A Normal enemy a beam rolled to upgrade to Rare, and where that beam came from.</summary>
    sealed record Upgrading(uint Id, SpawnedMonster Target, (int X, int Y) At, uint From, (int X, int Y) FromAt);

    /// <summary>"% chance to upgrade Normal Rarity Enemies to be Rare when they are Empowered": the Normal enemy leaves
    /// and a Rare of its kind and level takes its place (a create carries the rarity), empowered by the drone.</summary>
    static async Task Upgrade(Player player, Deploys deploys, Drone drone, List<Upgrading> upgrades)
    {
        // The enemies this pulse replaced, by their old id: a beam that hopped on from one leaves from its Rare.
        var moved = new Dictionary<uint, uint>();
        bool recount = false;
        foreach (var (id, old, at, from, fromAt) in upgrades)
        {
            if (drone.Load.Closed) break;
            if (!Alive(player, id, old)) continue;
            uint source = moved.GetValueOrDefault(from, from);
            uint rare = await SpawnMonster(player, old.Variety!, old.Level, MonsterRarity.Rare, at.X, at.Y, log: false,
                unrisen: false, alone: true, placement: MonsterPlacement.Established);
            double now = AreaTime(player);
            if (rare == 0)
            {
                // No Rare could be placed: the beam empowers the Normal as it is.
                lock (player.Area.Monsters)
                    if (Alive(player, id, old) && Tag(player, deploys, drone, id, old, now))
                        drone.Beams.Add((source, fromAt, id, at));
                continue;
            }
            // The Rare's spawn counted both it and the Normal still standing: the client's remaining count is resent
            // once the pulse is done.
            recount = true;
            // One step, ordered with Clear by the load's lock (see ModLoad): while the load is open the Normal leaves and
            // its Rare, still the Normal's pack's (the same drone's duplication may copy it), is empowered unless it was
            // already killed; once it closed, or if the Normal died or the Rare is gone meanwhile, the Normal stays as it is.
            bool replaced = false;
            using (ProjectileMutation(player))
                lock (player.Area.Monsters)
                    lock (drone.Load)
                        if (!drone.Load.Closed && Alive(player, id, old)
                            && player.Area.Monsters.GetValueOrDefault(rare) is { } target
                            && player.Area.Monsters.Remove(id))
                        {
                            replaced = true;
                            Despawned(old);
                            if (!target.Dead)
                                try
                                {
                                    adopted.AddOrUpdate(target, new(old.PackId));
                                    if (Tag(player, deploys, drone, rare, target, now)) drone.Beams.Add((source, fromAt, rare, at));
                                }
                                // The Normal has left the area: it leaves the replay and the clients below all the same.
                                catch (Exception e) { host?.Log($"Sentinel: empowering the upgraded Rare 0x{rare:x} failed: {e.Message}"); }
                        }
            if (!replaced)
            {
                // The Rare goes again, from the area and from the replay to whoever enters later.
                using (ProjectileMutation(player))
                    lock (player.Area.Monsters)
                        if (player.Area.Monsters.Remove(rare, out var gone)) Despawned(gone);
                player.Instance?.World.MonsterOrigins.TryRemove(rare, out _);
                await SendWorldRemoval(player, rare, null);
                continue;
            }
            player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
            await SendWorldRemoval(player, id, $"0x02bd Sentinel upgrades 0x{id:x} to Rare 0x{rare:x}");
            moved[id] = rare;
        }
        if (moved.Count > 0)
            for (int i = 0; i < drone.Beams.Count; i++)
                if (moved.TryGetValue(drone.Beams[i].From, out uint rare))
                    drone.Beams[i] = (rare, drone.Beams[i].FromAt, drone.Beams[i].To, drone.Beams[i].ToAt);
        if (recount) await SendRemainingMonsters(player);
    }

    /// <summary>The Infested ("Spawns Worms"): its modifier's 3.18 row names the daemon
    /// Metadata/Monsters/Daemon/SentinelWormSpawnerDaemon, whose SSMSentinelSummonWorm brings Blood Worms that give
    /// neither items nor experience. The wiki does not say when; ours: where each enemy it empowered dies.</summary>
    static async Task SpawnWorms(Player player, List<((int X, int Y) At, byte Level)> deaths, ModLoad current)
    {
        if (wormEffect < 0)
            wormEffect = ClientTables.TableOrNull("GrantedEffects")?.First("Id", "SSMSentinelSummonWorm")?.Index ?? int.MaxValue;
        if (!CanAct(player) || wormEffect == int.MaxValue) return;
        var skills = SkillsFor(player);
        // In bulk (no wait for each birth) and counted once. The worms give nothing and do not hold the area uncleared.
        using (HoldMonstersRemaining(player))
            foreach (var (at, level) in deaths)
            {
                if (skills.MonsterSummon(wormEffect, Math.Clamp((int)level, 1, 100)) is not { } summon
                    || Monsters.Find(summon.Variety) is not { Supported: true } worm)
                {
                    host?.Log($"Sentinel: no Blood Worm for SSMSentinelSummonWorm at level {level}");
                    continue;
                }
                // The skill's count, from one to five: an odd or edited row cannot flood the area.
                for (int i = 0; i < Math.Clamp(summon.Count, 1, WormsPerDeath) && !current.Closed; i++)
                    if (Ground(player, (at.X + Random.Shared.Next(-3, 4), at.Y + Random.Shared.Next(-3, 4))) is { } spot)
                        Brought(player, await SpawnMonster(player, worm, level, MonsterRarity.Normal, spot.X, spot.Y,
                            unrisen: false, alone: true, bulk: true,
                            owned: (_, body) => { body.NoRewards = true; body.ExcludedFromRemaining = true; }), current);
            }
        await SendRemainingMonsters(player);
    }

    // SSMSentinelSummonWorm's GrantedEffects row once looked up (int.MaxValue: this client has none).
    static int wormEffect = -1;

    /// <summary>Blood Worms per death: SSMSentinelSummonWorm's five (live 2026-12-17: 60 worms from 12 deaths).</summary>
    const int WormsPerDeath = 5;

    /// <summary>Open ground at or near a spot, or none when the nearest is far off: the layout's last resort is the area's
    /// entrance, where a worm, copy or pack monster does not belong.</summary>
    static (int X, int Y)? Ground(Player player, (int X, int Y) at)
    {
        var spot = player.Layout.Validated(at);
        return Math.Max(Math.Abs(spot.X - at.X), Math.Abs(spot.Y - at.Y)) <= GroundReach ? spot : null;
    }

    const int GroundReach = 20;

    /// <summary>At most this many deaths' worms each tick, and this many deaths waiting: an area-wide kill brings its worms
    /// over a few ticks instead of holding the character's tick, and a long fight's beyond the cap are dropped.</summary>
    const int WormDeathsPerTick = 2, WormDeathsQueued = 12;

    /// <summary>The Stalker's duplicates: another of each enemy's kind, level and rarity appears beside it, empowered as
    /// well (a Rare copy rolls its own modifiers: ours, 3.18 did not say).</summary>
    static async Task Duplicate(Player player, Deploys deploys, Drone drone)
    {
        var copies = drone.Copies!;
        drone.Copies = null;
        using (HoldMonstersRemaining(player))
            foreach (var (original, at) in copies)
            {
                if (drone.Load.Closed) break;
                if (Ground(player, (at.X + Random.Shared.Next(-4, 5), at.Y + Random.Shared.Next(-4, 5))) is not { } spot) continue;
                uint copy = await SpawnMonster(player, original.Variety!, original.Level, original.Rarity, spot.X, spot.Y,
                    unrisen: false, alone: true, bulk: true);
                if (copy == 0) continue;
                Brought(player, copy, drone.Load);
                if (drone.Load.Closed) break;
                double now = AreaTime(player);
                lock (player.Area.Monsters)
                    if (player.Area.Monsters.GetValueOrDefault(copy) is { } target) Tag(player, deploys, drone, copy, target, now, copy: true);
            }
        await SendRemainingMonsters(player);
    }

    /// <summary>The area's own population: a monster of one of its packs, or the Rare an upgrade put in one's place; not
    /// summoned, scripted or an encounter's. Only it is duplicated or upgraded: those other monsters are tracked by their
    /// id, which an upgrade would take away without a kill. The population numbers its packs from 1 up; an encounter's
    /// packs (a Heist cache's guards, counted until they die) come from the top of the range.</summary>
    static bool Natural(SpawnedMonster target) =>
        target.Variety is not null && (target.PackId is > 0 and < EncounterPacks || adopted.TryGetValue(target, out _))
        && target.OwnerId is null && target.SummonerId is null && !target.Scripted;

    /// <summary>The Stalker duplicates the area's own non-unique enemies.</summary>
    static bool Duplicable(SpawnedMonster target) => target.Rarity != MonsterRarity.Unique && Natural(target);

    /// <summary>A monster taken out of the area without a kill, marked as core's silent despawns do, so an action, damage
    /// over time or petrification still holding it neither runs on nor kills it.</summary>
    static bool Despawned(SpawnedMonster monster)
    {
        monster.Dead = true;
        monster.Life = 0;
        monster.ActionGeneration++;
        return true;
    }

    static bool Alive(Player player, uint id, SpawnedMonster monster)
    {
        lock (player.Area.Monsters)
            return !monster.Dead && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster);
    }

    /// <summary>An upgrade replaces the area's own Normal enemies with a Rare.</summary>
    static bool Upgradable(SpawnedMonster target) => target.Rarity == MonsterRarity.Normal && Natural(target);

    const int EncounterPacks = int.MaxValue / 2;

    /// <summary>The drone's core, which its beams leave from (Drone1-3.ao's <c>sourcearcgroup</c> bone).</summary>
    const string SourceBone = "aux_attach_jntBnd";

    /// <summary>Draws this pulse's beams (the client's ServerBeamEffect with the drone type's MiscBeams row, which
    /// follows the enemy) and removes each once it has shown.</summary>
    static async Task Beam(Player player, Drone drone)
    {
        if (drone.Beams.Count == 0) return;
        var drawn = drone.Beams.ToArray();
        drone.Beams.Clear();
        // The drone plays its beam skill at the first enemy it beams itself: its firing animation and flare.
        if (drone.Casts && Array.Find(drawn, b => b.From == drone.Id) is { From: not 0 } aim)
            await SendWorldRecord(player, drone.Id, [.. InstanceProtocol.ActionEnded(drone.Id),
                .. InstanceProtocol.ActionStarted(drone.Id, drone.At.X, drone.At.Y, aim.ToAt.X, aim.ToAt.Y, CastSkill,
                    player.NextActionSequence(), player.MonsterOrderFlags, targetObjectId: aim.To)], null, Still(player, drone));
        if (beams[drone.Type] is not ushort row || player.Instance is not { } instance) return;
        foreach (var (from, fromAt, to, toAt) in drawn)
        {
            uint id = player.TakeObjectId();
            var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                new BeamEffectObject(fromAt.X, fromAt.Y, from, toAt.X * BeamEffectObject.WorldPerCell,
                    toAt.Y * BeamEffectObject.WorldPerCell, to, row, from == drone.Id ? SourceBone : null).Blob());
            if (!await SendWorldCreate(player, id, () => create,
                $"0x02bb {BeamIds[drone.Type]} 0x{id:x} from 0x{from:x} to 0x{to:x}", awaitBirth: false)) continue;
            await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), null);
            SendAfter(player, BeamSeconds[drone.Type], () => RemoveFromWorld(player, instance, id, $"0x02bd {BeamIds[drone.Type]} 0x{id:x} ends"));
        }
    }

    /// <summary>Whether a drone may empower this monster at all (where it stands is checked by the beam).</summary>
    static bool Empowerable(Drone drone, SpawnedMonster target) =>
        !(!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.WorldHidden
          // A body that gives nothing (The Infested's Blood Worms among them) would spend a tag on no reward.
          || target.NoRewards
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
          || (drone.Specific is ushort hash && (target.Variety?.Hash16 != hash || target.Level < drone.SpecificLevel)));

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
        // Taken as Clear takes it: an unload that took it first removes it.
        if (Interlocked.CompareExchange(ref deploys.Active[drone.Type], null, drone) != drone) return;
        if (drone.AuraOn && drone.Auras.Count > 0)
        {
            deploys.EndedAuras.AddRange(drone.Auras);
            // The icons of the auras it gave (the drone's own sources go with it).
            if (player.Instance is { } area) area.World.Area.Buffs.ClearSource(player.Id, drone.Id);
        }
        // The Controller lets a Pandemonium deploy more times per area and a dismissed Apex deploy again; a refresh
        // roll on the Sentinel lets it deploy once more.
        bool again = drone.Refresh || (dismissed && drone.Redeploy)
            || deploys.Count[drone.Type] <= SentinelController.Drone(player, drone.Type, Stat.SentinelBCanBeDeployedXAdditionalTimes);
        deploys.Slots[drone.Type] = again ? Ready : Spent;
        try { await Hud(player, [2, (byte)drone.Type]); }
        finally
        {
            if (player.Instance is { } instance) await RemoveFromWorld(player, instance, drone.Id, "Sentinel expired");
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
        var player = gain.Player;
        var monster = gain.Monster;
        var powered = DeploysOf(player).Powered;
        lock (powered)
            if (!powered.Add(monster.ObjectId)) return;
        uint experience = gain.Experience;
        var lifetime = host?.Lifetime;
        if (lifetime is not { IsActive: true }) return;
        long generation = lifetime.Generation;
        _ = Task.Run(async () =>
        {
            try
            {
                if (host?.Lifetime is not { IsActive: true } live || live.Generation != generation) return;
                await SentinelController.Gain(player, type, monster, experience, tag);
            }
            catch (Exception e)
            {
                if (host?.Lifetime is { IsActive: true } live && live.Generation == generation)
                    host.Log($"Sentinel: Sentinel Power gain failed: {e.Message}");
            }
        });
    }

    /// <summary>An empowered enemy's reward symbols go with its death (its rewards drop). The Hollow-Eyed Skull: a rare
    /// enemy it empowered may give its modifiers to its killer for 20 seconds.</summary>
    static void Killed(KillContext kill)
    {
        // Runs before the kill's experience and loot (GameEvents.Kill is not guarded): a failure here must not cost them.
        try
        {
            var player = kill.Player;
            var monster = kill.Monster;
            if (player.Instance is { } instance && instances.TryGetValue(instance, out var all))
                all.Brought.TryRemove(monster.ObjectId, out _);
            if (rewardDisplay != 0 && monster.TemporaryStats.ContainsKey(TagKey))
                player.Area.Buffs.ClearRow(monster.ObjectId, rewardDisplay);
            if (player.Instance is not null && !monster.NoRewards && monster.TemporaryStats.GetValueOrDefault(TagKey) is { } worms
                && worms.GetValueOrDefault(Stat.LocalDisplaySentinelSpawnsWorms) != 0
                && DeploysOf(player).Worms is { Count: < WormDeathsQueued } queue)
                queue.Enqueue((kill.At, monster.Level));
            if (monster.Rarity != MonsterRarity.Rare || player.PlayerLife == 0 || !KilledByPlayerOrOwned(kill)
                || monster.TemporaryStats.GetValueOrDefault(TagKey) is not { } tag
                || tag.GetValueOrDefault(Stat.SentinelMonsterGivesModsToKillerChancePct) is not (var chance and > 0)
                || !monster.Mods.Affixes.Any() || Random.Shared.Next(100) >= chance)
                return;
            player.StolenMods.Steal(monster.Mods, ItemsFor(player).Mods, AreaTime(player), 20);
        }
        catch (Exception e) { host?.Log($"Sentinel: kill handling failed: {e.Message}"); }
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
                if (Roll(reward) is { } made) Found(made);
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
                    Found(made);
                    if (duplicatePct > 0 && rng.Next(100) < duplicatePct) Found(made);
                }
        }

        // The Controller's nodes may duplicate a found Sentinel or Power Core.
        void Found(Item made)
        {
            for (int n = SentinelItems.Copies(player, ItemsFor(player), made, rng); n > 0; n--) roll.Made.Add(made);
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
                Reward.Armour => drops.RollRareArmour(level, roll.Monster.Rarity, rng, inMap: MapRunOf(player) is not null)?.Item,
                Reward.Weapon => RareWeapon(player, level, roll.Monster.Rarity, rng),
                // The Sentinel reward icon drops Sentinels, Power Cores and Recombinators (the wiki's Sentinel league
                // page); the split between them is an estimate: one partition so unique is 3% and crafting 35%.
                Reward.Sentinel => SentinelReward(),
                _ => null,
            };

            Item? SentinelReward()
            {
                double pick = rng.NextDouble();
                if (pick < SentinelUniques.RewardChance)
                    return SentinelUniques.Roll(player, level, rng) ?? BaseSentinel();
                if (pick < SentinelUniques.RewardChance + CraftingRewardChance
                    && SentinelItems.PickCurrency(ItemsFor(player), level, rng) is { } currency) return currency;
                return BaseSentinel();
            }

            Item? BaseSentinel() => SentinelItems.PickBase(ItemsFor(player), level, rng) is { } baseId
                ? SentinelItems.Create(player, baseId, SentinelItems.FoundRarity(player, rng), level, rng) : null;
        }
    }

    static readonly HashSet<string> WeaponClasses = new(StringComparer.Ordinal)
    {
        "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace", "Sceptre", "Dagger", "Rune Dagger",
        "Claw", "Wand", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Staff", "Warstaff", "Bow",
    };

    /// <summary>The Weapon symbol's reward: an unidentified Rare weapon rolled as the Armour symbol's Rare armour
    /// (<see cref="ItemDrops.RollRareArmour"/>): a base the area's level drops, weighted by level, Atlas bases only in
    /// maps, the monster's item level bonus, sockets and natural quality.</summary>
    static Item? RareWeapon(Player player, int level, MonsterRarity rarity, Random rng)
    {
        var catalog = ItemsFor(player);
        bool inMap = MapRunOf(player) is not null;
        var bases = catalog.All.Where(t => WeaponClasses.Contains(t.Class) && ItemDrops.Droppable(t) && t.CanBeMirrored
            && t.DropLevel <= level && (inMap || !t.Tags.Contains("atlas_base_type"))).ToList();
        if (bases.Count == 0) return null;
        var type = ItemDrops.PickLevelWeighted(bases, level, rng);
        int itemLevel = Math.Clamp(level + ItemDrops.ItemLevelBonus(rarity), 1, 100);
        var (sockets, links) = catalog.DropSockets(type, itemLevel, rng);
        byte quality = type.Components.Contains("Quality") && rng.NextDouble() < SystemSettings.Default.DropNaturalQualityChancePct / 100.0
            ? (byte)Math.Clamp(1 + (int)(Math.Pow(rng.NextDouble(), 1.5) * 20), 1, 20) : (byte)0;
        var item = ItemCatalog.Create(type, sockets, links, random: rng) with { ItemLevel = (byte)itemLevel, Quality = quality };
        return RollsFor(player).Roll(item, ItemRarity.Rare, rng) with { Identified = false };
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
