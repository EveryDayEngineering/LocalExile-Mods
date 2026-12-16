using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Modules.Atlas;
using GameServer.Modules.Breach;

namespace LocalExile.Mods.PassiveMultiplier;

/// <summary>
/// Separate multipliers for every passive point source (README.md): character levels and quest Books of Skill for the
/// passive tree, Labyrinth awards for the main ascendancy, the Wildwood descendancy layer, every Atlas passive source
/// (<see cref="AtlasPointRules.PointsHook"/>), and the Genesis Tree's quests and gifts
/// (<see cref="BreachGenesisTree.PointsHook"/>). Static hooks are restored on unload; online characters are refreshed
/// so a load or settings change takes effect without relogging.
/// </summary>
public sealed class PassiveMultiplierMod : IMod, IDisposable
{
    sealed record Choices(int Passive, int Ascendancy, int Atlas, int Wildwood, int Genesis);

    IModContext mod = null!;
    int passive = 1, ascendancy = 1, atlas = 1, wildwood = 1, genesis = 1;
    Func<int, int>? bookHook;
    Func<AtlasPointRules.Source, int, int>? atlasHook;
    Func<string, int, int>? awardHook;
    Func<byte, int, int>? descendancyHook;
    Func<int, int, int, (int Earned, int Cap)>? genesisHook;
    readonly HashSet<Player> pendingRefresh = [];
    int appliedLevelPoints;

    int BaseLevelPoints => Math.Clamp(global::SystemSettings.Default.PassivePointsPerLevel, 1, 100);
    int TargetLevelPoints => (int)Math.Min(100, (long)BaseLevelPoints * passive);
    static int Scaled(int points, int by, int max = 10_000) => (int)Math.Min(max, (long)points * by);

    public void Load(IModContext context)
    {
        mod = context;
        var choices = context.Settings<Choices>();
        passive = Math.Clamp(choices.Passive, 1, 100);
        ascendancy = Math.Clamp(choices.Ascendancy, 1, 100);
        atlas = Math.Clamp(choices.Atlas, 1, 100);
        wildwood = Math.Clamp(choices.Wildwood, 1, 100);
        genesis = Math.Clamp(choices.Genesis, 1, 100);
        if (passive <= 1 && ascendancy <= 1 && atlas <= 1 && wildwood <= 1 && genesis <= 1)
        {
            context.Log("all multipliers x1 (live values)");
            return;
        }

        if (passive > 1)
        {
            ApplyLevelPoints();
            bookHook = points => points <= 0 ? points : Scaled(points, passive);
            QuestStaticRewards.BookPointsHook = bookHook;
        }
        if (ascendancy > 1)
        {
            awardHook = (_, points) => points <= 0 ? points : Scaled(points, ascendancy, 1_000);
            AscendancyRules.AwardPointsHook = awardHook;
        }
        if (atlas > 1)
        {
            atlasHook = (_, points) => points <= 0 ? points : Scaled(points, atlas);
            AtlasPointRules.PointsHook = atlasHook;
        }
        if (wildwood > 1)
        {
            descendancyHook = (_, points) => points <= 0 ? points : Scaled(points, wildwood);
            DescendancyCatalog.BonusPointsHook = descendancyHook;
        }
        if (genesis > 1)
        {
            genesisHook = (_, earned, cap) =>
            {
                int scaledCap = Math.Max(0, Scaled(cap, genesis));
                return (Math.Min(scaledCap, Math.Max(0, Scaled(earned, genesis))), scaledCap);
            };
            BreachGenesisTree.PointsHook = genesisHook;
        }

        context.Log($"multipliers: passive x{passive}, ascendancy x{ascendancy}, atlas x{atlas}, wildwood x{wildwood}, genesis x{genesis}");
        bool refreshPassives = passive > 1 || ascendancy > 1 || wildwood > 1;
        foreach (var player in global::Program.InGame.Keys.ToList())
        {
            pendingRefresh.Add(player);
            if (refreshPassives) _ = global::Game.SendPassives(player);
        }

        GameEvents.ClientReady.Add(context.Manifest.Id, async player =>
        {
            if (passive <= 1 && ascendancy <= 1 && atlas <= 1 && wildwood <= 1 && genesis <= 1) return;
            if (passive > 1 && ApplyLevelPoints()) await global::Game.SendPassives(player);
            if (atlas > 1) await SyncAtlas(player, "entering an area");
            if (genesis > 1) await BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier");
        });
        GameEvents.LevelUp.Add(context.Manifest.Id, (player, _, _) =>
        {
            if (passive <= 1) return Task.CompletedTask;
            return ApplyLevelPoints() ? global::Game.SendPassives(player) : Task.CompletedTask;
        });
        GameEvents.AreaTick.Add(context.Manifest.Id, _ => (ticking, _) =>
        {
            bool levels = passive > 1 && ApplyLevelPoints();
            bool pending = pendingRefresh.Remove(ticking);
            return levels || pending ? Refresh(ticking, levels) : Task.CompletedTask;
        });
    }

    bool ApplyLevelPoints()
    {
        if (passive <= 1) return false;
        int target = TargetLevelPoints;
        if (Progression.PassivePointsPerLevel == target) return false;
        Progression.PassivePointsPerLevel = target;
        appliedLevelPoints = target;
        return true;
    }

    async Task Refresh(Player player, bool levels)
    {
        if (!mod.Lifetime.IsActive || player.Closed || player.LeavingArea) return;
        if (levels || passive > 1 || ascendancy > 1 || wildwood > 1) await global::Game.SendPassives(player);
        if (atlas > 1) await SyncAtlas(player, "mod reload");
        if (genesis > 1) await BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier");
    }

    static async Task SyncAtlas(Player player, string reason)
    {
        if (player.Closed || player.LeavingArea) return;
        var data = global::Program.WorldOf(player).AccountData;
        if (AtlasModule.ExpectedAtlasPassivePoints(player, data) <= player.Character.AtlasPassivePoints) return;
        await AtlasModule.SyncAtlasPassivePoints(player, $"Passive Multiplier ({reason})");
    }

    public void Dispose()
    {
        if (bookHook is not null && ReferenceEquals(QuestStaticRewards.BookPointsHook, bookHook))
            QuestStaticRewards.BookPointsHook = null;
        if (atlasHook is not null && ReferenceEquals(AtlasPointRules.PointsHook, atlasHook))
            AtlasPointRules.PointsHook = null;
        if (awardHook is not null && ReferenceEquals(AscendancyRules.AwardPointsHook, awardHook))
            AscendancyRules.AwardPointsHook = null;
        if (descendancyHook is not null && ReferenceEquals(DescendancyCatalog.BonusPointsHook, descendancyHook))
            DescendancyCatalog.BonusPointsHook = null;
        if (genesisHook is not null && ReferenceEquals(BreachGenesisTree.PointsHook, genesisHook))
            BreachGenesisTree.PointsHook = null;

        if (passive > 1 && Progression.PassivePointsPerLevel == appliedLevelPoints)
            Progression.PassivePointsPerLevel = BaseLevelPoints;
        bool refreshPassives = passive > 1 || ascendancy > 1 || wildwood > 1;
        if (refreshPassives || genesis > 1)
        {
            foreach (var player in global::Program.InGame.Keys.ToList())
            {
                if (refreshPassives) _ = global::Game.SendPassives(player);
                if (genesis > 1) _ = BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier unloaded");
            }
        }
    }
}
