using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

// Auto Identify: magic, rare and unique items drop already identified (each one on or off in the mod's settings).
// GameEvents.GroundItemPreparing runs on every newly generated ground item (kills, chests, strongboxes, league
// encounters) before the client sees it. Items a player drops are not touched.
public sealed class AutoIdentify : IMod
{
    public sealed record Choices(bool Magic, bool Rare, bool Unique);

    public void Load(IModContext mod)
    {
        var choices = mod.Settings<Choices>();
        GameEvents.GroundItemPreparing.Add(mod.Manifest.Id, (player, item) =>
        {
            if (item.Identified) return item;
            bool identify = item.Rarity switch
            {
                ItemRarity.Magic => choices.Magic,
                ItemRarity.Rare => choices.Rare,
                ItemRarity.Unique => choices.Unique,
                _ => false,
            };
            return identify ? item with { Identified = true } : item;
        });
        mod.Log($"auto identify: magic {choices.Magic}, rare {choices.Rare}, unique {choices.Unique}");
    }
}
