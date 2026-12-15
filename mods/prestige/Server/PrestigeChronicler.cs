using System;
using System.Linq;
using System.Threading.Tasks;
using GameServer.Core.World;

internal static class PrestigeChronicler
{
    internal const string Area = "2_11_endgame_town";
    const string Actor = "Metadata/NPC/League/Prophecy/Navali";
    const string Name = "Navali, the Chronicler";

    internal static void Register(string owner, Func<Player, Task> preview)
    {
        GameEvents.PlayerEntered.Add(owner, Spawn);
        GameEvents.NpcTalk.Add(owner, async (player, _, npc) =>
        {
            if (player.Layout.Id != Area || !IsChronicler(npc)) return false;
            // The stock client gets the preview in chat. Close the actor's ordinary dialogue before handing over.
            await Program.WorldOf(player).NpcClose("prestige: open the Chronicler's record");
            await preview(player);
            return true;
        });
    }

    static bool IsChronicler(SpawnedNpc npc) => npc.Npc.Id == Actor && npc.Npc.Name == Name;

    internal static bool IsNearby(Player player)
    {
        if (player.Closed || player.Layout.Id != Area) return false;
        SpawnedNpc? npc;
        lock (player.Npcs) npc = player.Npcs.Values.FirstOrDefault(IsChronicler);
        return npc is not null && PlayerWalk.InWalkUpRange(player.Walk.Position(Game.AreaTime(player)),
            (npc.X, npc.Y), Game.NpcInteractionSize(npc));
    }

    static async Task Spawn(Player player)
    {
        if (player.Layout.Id != Area) return;
        lock (player.Npcs) if (player.Npcs.Values.Any(IsChronicler)) return;
        if (Game.Npcs.Find(Actor) is not { Supported: true, Id: Actor } navali)
            throw new InvalidOperationException("The Chronicler's stock Navali actor is unavailable.");

        var layout = player.Layout;
        var (x, y) = layout.Waypoint is { } waypoint ? (waypoint.GridX, waypoint.GridY) : layout.Anchor;
        var preferred = (X: x + 18, Y: y);
        const int size = Player.NpcBlockerSize;
        bool Floor(int cellX, int cellY) => layout.WalkableFor(cellX, cellY, size)
            && (Math.Abs(cellX - x) > size + 4 || Math.Abs(cellY - y) > size + 4);
        var blockers = player.StationaryBlockers;
        var at = CollisionEscape.Clear(preferred, layout.GridW, layout.GridH, Floor, blockers, size) ? preferred
            : CollisionEscape.Find(preferred, layout.GridW, layout.GridH, Floor, blockers, maxRadius: 32, moverSize: size)
                ?? throw new InvalidOperationException("There is no clear floor for the Chronicler near the Karui Shores waypoint.");
        await Game.SpawnNpc(player, navali with { Name = Name }, at.X, at.Y, MathF.PI);
    }
}
