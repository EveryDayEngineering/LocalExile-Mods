using System.Runtime.CompilerServices;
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
    sealed class RefreshFlag { public int Pending; }

    IModContext mod = null!;
    readonly Lock stateLock = new();
    bool disposed;
    bool appliedLevel;
    int appliedLevelPoints;
    int passive = 1, ascendancy = 1, atlas = 1, wildwood = 1, genesis = 1;
    Func<int, int>? bookHook;
    Func<AtlasPointRules.Source, int, int>? atlasHook;
    Func<string, int, int>? awardHook;
    Func<byte, int, int>? descendancyHook;
    Func<int, int, int, (int Earned, int Cap)>? genesisHook;
    readonly ConditionalWeakTable<Player, RefreshFlag> pendingRefresh = [];

    static int BaseLevelPoints => Math.Clamp(global::SystemSettings.Default.PassivePointsPerLevel, 1, 100);
    int TargetLevelPoints => (int)Math.Min(100, (long)BaseLevelPoints * passive);
    static int Scaled(int points, int by, int max = 10_000) =>
        points <= 0 ? 0 : (int)Math.Clamp((long)points * by, 0, max);

    static bool CanSend(Player player) => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent;
    static bool HasModule(Player player, string module) => global::Program.LeagueFor(player).Modules.Contains(module);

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
            ApplyLevelPoints(notifyOthers: false);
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
                int scaledCap = Scaled(cap, genesis);
                return (Math.Min(scaledCap, Scaled(earned, genesis)), scaledCap);
            };
            BreachGenesisTree.PointsHook = genesisHook;
        }

        context.Log($"multipliers: passive x{passive}, ascendancy x{ascendancy}, atlas x{atlas}, wildwood x{wildwood}, genesis x{genesis}");
        foreach (var player in global::Program.InGame.Keys.ToList())
            if (CanSend(player)) MarkPending(player);

        GameEvents.ClientReady.Add(context.Manifest.Id, async player =>
        {
            if (Volatile.Read(ref disposed) || !context.Lifetime.IsActive || !CanSend(player)) return;
            if (passive > 1 && ApplyLevelPoints(notifyOthers: true))
            {
                ConsumePending(player);
                await SafeSendAsync(player, () => global::Game.SendPassives(player), "passives");
            }
            if (atlas > 1 && HasModule(player, "Atlas"))
                await SafeSendAsync(player, () => SyncAtlas(player, "entering an area"), "Atlas points");
            if (genesis > 1 && HasModule(player, "Breach"))
                await SafeSendAsync(player, () => BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier"), "Genesis Tree");
        });
        GameEvents.LevelUp.Add(context.Manifest.Id, (player, _, _) =>
        {
            if (passive <= 1 || Volatile.Read(ref disposed) || !context.Lifetime.IsActive || !CanSend(player))
                return Task.CompletedTask;
            if (!ApplyLevelPoints(notifyOthers: true)) return Task.CompletedTask;
            ConsumePending(player);
            return SafeSendAsync(player, () => global::Game.SendPassives(player), "passives");
        });
        GameEvents.AreaTick.Add(context.Manifest.Id, _ => (ticking, _) =>
        {
            if (Volatile.Read(ref disposed) || !context.Lifetime.IsActive) return Task.CompletedTask;
            bool levels = passive > 1 && ApplyLevelPoints(notifyOthers: true);
            bool pending = ConsumePending(ticking);
            return levels || pending ? Refresh(ticking, levels) : Task.CompletedTask;
        });
    }

    void MarkPending(Player player) =>
        Interlocked.Exchange(ref pendingRefresh.GetOrCreateValue(player).Pending, 1);

    bool ConsumePending(Player player) =>
        pendingRefresh.TryGetValue(player, out var flag) && Interlocked.Exchange(ref flag.Pending, 0) != 0;

    bool ApplyLevelPoints(bool notifyOthers)
    {
        if (passive <= 1) return false;
        lock (stateLock)
        {
            if (disposed || !mod.Lifetime.IsActive) return false;
            int target = TargetLevelPoints;
            if (Progression.PassivePointsPerLevel == target) return false;
            Progression.PassivePointsPerLevel = target;
            appliedLevelPoints = target;
            appliedLevel = true;
        }
        if (notifyOthers)
            foreach (var online in global::Program.InGame.Keys)
                if (CanSend(online)) MarkPending(online);
        return true;
    }

    async Task Refresh(Player player, bool levels)
    {
        if (Volatile.Read(ref disposed) || !mod.Lifetime.IsActive || !CanSend(player)) return;
        if (levels || passive > 1 || ascendancy > 1 || wildwood > 1)
            await SafeSendAsync(player, () => global::Game.SendPassives(player), "passives");
        if (atlas > 1 && HasModule(player, "Atlas"))
            await SafeSendAsync(player, () => SyncAtlas(player, "mod reload"), "Atlas points");
        if (genesis > 1 && HasModule(player, "Breach"))
            await SafeSendAsync(player, () => BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier"), "Genesis Tree");
    }

    static async Task SyncAtlas(Player player, string reason)
    {
        if (!CanSend(player)) return;
        var data = global::Program.WorldOf(player).AccountData;
        if (AtlasModule.ExpectedAtlasPassivePoints(player, data) <= player.Character.AtlasPassivePoints) return;
        await AtlasModule.SyncAtlasPassivePoints(player, $"Passive Multiplier ({reason})");
    }

    static async Task SafeSendAsync(Player player, Func<Task> send, string what)
    {
        if (!CanSend(player)) return;
        try { await send(); }
        catch (Exception ex)
        {
            Console.WriteLine($"[mods] passivemultiplier: {what} refresh skipped: {ex.Message}");
        }
    }

    public void Dispose()
    {
        bool restoreLevels = false;
        lock (stateLock)
        {
            if (disposed) return;
            disposed = true;
            if (appliedLevel && Progression.PassivePointsPerLevel == appliedLevelPoints)
            {
                Progression.PassivePointsPerLevel = BaseLevelPoints;
                restoreLevels = true;
            }
            appliedLevel = false;
        }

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

        pendingRefresh.Clear();

        bool refreshPassives = restoreLevels || bookHook is not null || awardHook is not null || descendancyHook is not null;
        bool refreshGenesis = genesisHook is not null;
        if (!refreshPassives && !refreshGenesis) return;

        foreach (var player in global::Program.InGame.Keys.ToList())
        {
            if (!CanSend(player)) continue;
            if (refreshPassives)
                _ = SafeSendAsync(player, () => global::Game.SendPassives(player), "passives unload");
            if (refreshGenesis && HasModule(player, "Breach"))
                _ = SafeSendAsync(player, () => BreachGenesisTree.SyncStateAsync(player, "Passive Multiplier unloaded"), "Genesis Tree unload");
        }
    }
}
