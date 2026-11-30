using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameServer.Core.Protocol.Instance;

public static class ChroniclerTests
{
    public static void Run()
    {
        const string owner = "test-prestige-chronicler";
        Program.Skills ??= new SkillCatalog("data");
        var previousCatalogue = Game.Npcs;
        var previousLogic = Program.GameLogicOrNull;
        try
        {
            StationaryCollision.LoadStationaryCollisionData();
            HideoutCatalog.LoadGameData();
            Game.Npcs = NpcCatalog.Load();
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());

            int previews = 0;
            PrestigeChronicler.Register(owner, _ => { previews++; return Task.CompletedTask; });
            var league = new LeagueRuntime(new("chronicler-test", "Standard", false, false), new HashSet<string> { owner });
            var enter = GameEvents.PlayerEntered.Subscribers(league).Single(s => s.Owner == owner).Run;
            var click = GameEvents.NpcTalk.Subscribers(league).Single(s => s.Owner == owner).Run;

            // Only the waypoint and one nearby patch of floor exist. The preferred cell east of the waypoint is blocked.
            var layout = new AreaLayout(1, PrestigeChronicler.Area, 100, 100, 10, 10,
                (x, y) => x == 50 && y == 50 || x is >= 60 and <= 64 && y is >= 57 and <= 61, [])
            { Waypoint = new WaypointObject(50, 50) };
            var player = new Player(layout, 1, 1);
            player.Connection.LockstepClient = false;
            var stock = Game.Npcs.Find("Metadata/NPC/League/Prophecy/Navali") ?? throw new Exception("Navali missing from client data");
            var original = new SpawnedNpc(stock, 10, 10);
            const uint originalId = 1000;
            player.Npcs.Add(originalId, original);
            enter(player).GetAwaiter().GetResult();
            enter(player).GetAwaiter().GetResult();
            var chronicler = player.Npcs.Single(kv => kv.Key != originalId);
            Check(layout.Walkable!(chronicler.Value.X, chronicler.Value.Y) && (chronicler.Value.X, chronicler.Value.Y) != (50, 50),
                "Chronicler should stand on clear floor beside the waypoint");
            Check(!PrestigeChronicler.IsNearby(player), "standing near ordinary Navali must not authorize prestige");
            Check(!click(player, originalId, original).GetAwaiter().GetResult() && previews == 0, "ordinary Navali keeps her click");

            player.Walk.Teleport(chronicler.Value.X - 2, chronicler.Value.Y, Game.AreaTime(player));
            Check(PrestigeChronicler.IsNearby(player), "standing beside the Chronicler must enable the choice");
            player.TalkingTo = chronicler.Key;
            Check(click(player, chronicler.Key, chronicler.Value).GetAwaiter().GetResult() && previews == 1 && player.TalkingTo == 0,
                "Chronicler click should close stock dialogue and open the prestige choices exactly once");
            player.Walk.Teleport(90, 90, Game.AreaTime(player));
            Check(!PrestigeChronicler.IsNearby(player), "walking away must revoke confirmation");

            var elsewhere = new Player(layout with { Id = "1_1_town" }, 2, 1);
            enter(elsewhere).GetAwaiter().GetResult();
            Check(elsewhere.Npcs.Count == 0 && !click(elsewhere, chronicler.Key, chronicler.Value).GetAwaiter().GetResult(),
                "another town must have no Chronicler or prestige dialogue");

            var impassable = new Player(layout with { Walkable = (_, _) => false }, 3, 1);
            try { enter(impassable).GetAwaiter().GetResult(); }
            catch (InvalidOperationException e) when (e.Message.Contains("no clear floor", StringComparison.Ordinal)) { }
            Check(impassable.Npcs.Count == 0 && !PrestigeChronicler.IsNearby(impassable), "never place the Chronicler inside a wall");
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            Game.Npcs = previousCatalogue;
            Program.SetGameLogic(previousLogic!);
        }
    }

    static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
    }
}
