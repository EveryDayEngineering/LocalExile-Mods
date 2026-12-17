using GameServer.Modding;

namespace GameServer.Mods.Sentinel;

/// <summary>
/// Sentinel league (3.18.0): Stalker, Pandemonium and Apex Sentinels that drop from monsters, sit in the Sentinel slots
/// and deploy from the league's HUD (ruleset SentinelRules) to empower enemies for more rewards.
/// </summary>
public sealed class SentinelModule : IModule
{
    sealed record Choices(double DropRate, bool UnlockAllSlots, double EmpowermentScale, double RewardChanceScale);

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    /// <summary>The league category the league's areas are played in: the client's "SentinelLake" (its name table maps
    /// Sentinel to 44 and SentinelLake to 51). The client takes a Sentinel into the Sentinel slots, and shows its
    /// inventory's Sentinel section, only in an instance of category 51. No Topologies row and only the Sentinel Locker's
    /// object type carry it, so the levels are the ones of category 60.</summary>
    const int SentinelLake = 51;

    public void Load(IModuleContext module)
    {
        var choices = module.Settings<Choices>();
        string id = module.Manifest.Id;
        SentinelItems.DropRate = choices.DropRate;
        SentinelController.UnlockAllSlots = choices.UnlockAllSlots;
        SentinelDeploy.EmpowermentScale = choices.EmpowermentScale;
        SentinelDeploy.RewardChanceScale = choices.RewardChanceScale;
        module.Log($"Sentinel loaded (drop rate ×{choices.DropRate:0.##}, empowerment ×{choices.EmpowermentScale:0.##})");

        module.Lifetime.Own(new Cleanup(() =>
        {
            SentinelDeploy.Clear();
            SentinelCaches.Clear();
            SentinelController.Clear();
            SentinelItems.Clear();
            SentinelAssembly.Clear();
            SentinelModText.Clear();
        }));

        InstanceEvents.LeagueCategory.Add(id, _ => SentinelLake);

        // Items: drops, and the Sentinel slots (inventory row 72) taking only Sentinels, each type in its own slot.
        GameEvents.InventoryRefusal.Add(id, SentinelItems.Refusal);
        GameEvents.CurrencyRefusal.Add(id, SentinelItems.CurrencyRefusal);
        GameEvents.InventoryPlacementRefusal.Add(id, SentinelItems.PlacementRefusal);
        GameEvents.InventoryPick.Add(id, SentinelItems.RefusedPick);
        GameEvents.RowHoldsItems.Add(id, (player, row) => row == SentinelItems.DroneRow && SentinelDeploy.Locked(player));
        SentinelUniques.Register(id, module);
        SentinelClientMods.Register(id, module);

        // Sentinel Caches in the league's areas; the first one a character opens holds the Controller.
        SentinelCaches.Register(id);

        // The Sentinel Controller: its power tree, Sentinel Power and the Sentinel slots it unlocks.
        SentinelController.Register(id, module);

        // Deploying: the SentinelRules HUD, the drones, empowerment and its rewards. Its Drops handler runs before
        // SentinelItems.Drops so the Megalomaniac's "no drops" cancellation suppresses the Sentinel drop too.
        SentinelDeploy.Register(id, module);
        GameEvents.Drops.Add(id, SentinelItems.Drops);

        // The Sentinel Assembly: Power Cores combine two Sentinels, Recombinators two items of one class.
        SentinelAssembly.Register(id);
    }
}
