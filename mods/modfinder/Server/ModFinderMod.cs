using GameServer.Modding;

// Mod Finder runs in the client (Client/, a LECE plugin) and needs nothing from the server. This half only tells a player
// where to find it, or that LECE is missing when no button is there.
public sealed class ModFinderMod : IMod
{
    public void Load(IModContext mod) =>
        GameEvents.Command(mod.Manifest.Id, "modfinder", "/modfinder (where the Mod Finder is and how to use it)", (player, _) => player.Commands!.Reply(
            "Mod Finder: open the inventory and press the Mod Finder button above your items, then Add Stat. "
            + "Matching magic and rare gear in the inventory and stash gets a border. No button there? The mod needs LECE (LocalExile Client Extender)."));
}
