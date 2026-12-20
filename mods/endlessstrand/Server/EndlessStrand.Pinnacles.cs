using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: pinnacle bosses (design: es-pinnacles.md). Step 1: a dev portal from the hideout into the boss's real
// arena at the arena's own level, the arena kept inside the league (Loop's area guard), no Endless Strand death penalty
// there (Pacts, Rogue), and entry / boss death / player death logged. The fight itself is core's (AtlasBosses, ShaperFight).
public sealed partial class EndlessStrandMod
{
    sealed record Pinnacle(string Key, string Title, string Area, string Variety);

    static readonly Pinnacle[] Pinnacles =
    [
        new("shaper", "the Shaper", "MapWorldsShapersRealm", "Metadata/Monsters/AtlasBosses/TheShaperBoss"),
        new("elder", "the Elder", "MapWorldsElderArena", "Metadata/Monsters/AtlasBosses/TheElder/TheElder"),
    ];

    static Pinnacle? PinnacleArena(Player player) => Pinnacles.FirstOrDefault(b => b.Area == player.Layout.Id);
    static bool InPinnacle(Player player) => PinnacleArena(player) is not null;

    readonly Dictionary<string, uint> _pinnaclePortals = new();          // character -> its open hideout portal
    readonly HashSet<ulong> _pinnacleDead = new();                       // instances whose boss died (log once)

    async Task PinnacleDev(Player player, string[] args)
    {
        string key = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (Pinnacles.FirstOrDefault(b => b.Key == key) is not { } boss)
        {
            await player.Commands!.Reply($"Endless Strand: /strand pinnacle <{string.Join(" | ", Pinnacles.Select(b => b.Key))}>");
            return;
        }
        if (!Game.OwnHideout(player)) { await player.Commands!.Reply("Endless Strand: open a pinnacle portal from your hideout."); return; }
        if (AreaTransitionCatalog.HashOf(boss.Area) is null)
        {
            _mod.Log($"endlessstrand {Name(player)}: pinnacle {boss.Key}: area {boss.Area} has no transition hash");
            await player.Commands!.Reply($"Endless Strand: {boss.Area} can't be reached.");
            return;
        }
        var world = Program.WorldOf(player);
        uint old;
        lock (_pinnaclePortals) _pinnaclePortals.Remove(CharacterKey(player), out old);
        if (old != 0) { try { await world.RemovePortalAsync(old); } catch { } }
        var (px, py) = Program.PlayerOf(player).Position;
        var at = player.Layout.Near((px + 10, py));
        uint? portal = await world.SpawnPortalAsync(at.X, at.Y, boss.Area, new PortalOptions(NewInstance: true, SpawnReturnPortal: true));
        if (portal is > 0) lock (_pinnaclePortals) _pinnaclePortals[CharacterKey(player)] = portal.Value;
        _mod.Log($"endlessstrand {Name(player)}: pinnacle {boss.Key} portal to {boss.Area} at ({at.X}, {at.Y}): {(portal is > 0 ? $"object 0x{portal:x}" : "NOT CREATED")}");
        await Say(player, portal is > 0 ? $"A portal to {boss.Title} is open beside you." : $"The portal to {boss.Title} failed to open.", "Pinnacle");
    }

    void HookPinnacles(string id)
    {
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (PinnacleArena(player) is not { } boss) return;
            _mod.Log($"endlessstrand {Name(player)}: pinnacle {boss.Key} entered {player.Layout.Id} instance {player.InstanceNumber} level {AreaLevel(player)}");
            await Say(player, $"{boss.Title} waits here (level {AreaLevel(player)}). No Endless Strand death penalty in this arena.", "Pinnacle");
        });

        // Drops fires for every death (minion kills too): the boss's death, once per instance.
        GameEvents.Drops.Add(id, drops =>
        {
            var player = drops.Player;
            if (PinnacleArena(player) is not { } boss || drops.Monster.VarietyId != boss.Variety) return;
            lock (_pinnacleDead) { if (_pinnacleDead.Count > 200) _pinnacleDead.Clear(); if (!_pinnacleDead.Add(player.InstanceNumber)) return; }
            _mod.Log($"endlessstrand {Name(player)}: pinnacle {boss.Key} boss died, instance {player.InstanceNumber} level {drops.Monster.Level}");
            _ = Say(player, $"{boss.Title} is dead.", "Pinnacle");
        });

        GameEvents.PlayerDeath.Add(id, async ctx =>
        {
            if (PinnacleArena(ctx.Player) is not { } boss) return;
            _mod.Log($"endlessstrand {Name(ctx.Player)}: pinnacle {boss.Key} player died (no Endless Strand penalty)");
            await Task.CompletedTask;
        });
    }
}
