using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: the Monastery of the Keepers (core Breach module: Genesis Tree, Ailith, Wombgift Locker) kept inside
// the league. Reached from a HUD square in the hideout (client v41, MonasteryRequest); in the Monastery the same square
// takes you home (its waypoint stays closed, Loop's TravelRefusal). Unlock stays core's live rule (LQF 636 on the first
// Breach/Hive completed). Nothing else about Breach changes here.
public sealed partial class EndlessStrandMod
{
    const string MonasteryArea = "ChayulaLeague";   // WorldAreas#1923 (WaypointCatalog.ChayulaHub)
    const int MonasteryUnlockedFlag = 636;          // BreachHub.LqfLeagueAreaUnlocked (ChayulaLeagueAreaUnlocked)

    static bool InMonastery(Player player) => player.Layout.Id == MonasteryArea;
    static bool MonasteryOpen(Player player) => player.Character.LeagueQuestFlags.Contains(MonasteryUnlockedFlag);
    // HUD square (StrandState "mon"): 0 none, 1 hideout (unlocked), 2 in the Monastery (go home), 3 hideout (locked).
    static int MonasteryHud(Player player) => InMonastery(player) ? 2 : !Game.OwnHideout(player) ? 0 : MonasteryOpen(player) ? 1 : 3;

    async Task MonasteryFromTracker(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null || player.PlayerLife == 0) return;
        if (InMonastery(player))
        {
            _mod.Log($"endlessstrand {Name(player)}: monastery: back to the hideout");
            await Game.WarpToHideout(player, "Endless Strand: back from the Monastery");
            return;
        }
        if (!Game.OwnHideout(player)) return;
        if (!MonasteryOpen(player))
        {
            _mod.Log($"endlessstrand {Name(player)}: monastery: locked (no LQF {MonasteryUnlockedFlag})");
            await Say(player, "Complete a Breach (Breach Pact) to unlock the Monastery of the Keepers.", "Genesis Tree");
            return;
        }
        if (AreaTransitionCatalog.HashOf(MonasteryArea) is not { } hash)
        {
            _mod.Log($"endlessstrand {Name(player)}: monastery: {MonasteryArea} has no transition hash");
            return;
        }
        _mod.Log($"endlessstrand {Name(player)}: monastery: travelling to {MonasteryArea}");
        await Game.ChangeArea(player, new PendingTransfer(hash, 0, false, AtSpawn: true), "Endless Strand HUD: Monastery of the Keepers");
    }

    void HookMonastery(string id)
    {
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (!InMonastery(player)) return;
            _mod.Log($"endlessstrand {Name(player)}: monastery entered instance {player.InstanceNumber}");
            await PushState(player);
        });
    }
}
