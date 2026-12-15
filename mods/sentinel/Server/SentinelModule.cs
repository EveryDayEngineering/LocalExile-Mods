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

    public void Load(IModuleContext module)
    {
        var choices = module.Settings<Choices>();
        string id = module.Manifest.Id;
        SentinelItems.DropRate = choices.DropRate;
        SentinelDeploy.UnlockAllSlots = choices.UnlockAllSlots;
        SentinelDeploy.EmpowermentScale = choices.EmpowermentScale;
        SentinelDeploy.RewardChanceScale = choices.RewardChanceScale;
        module.Log($"Sentinel loaded (drop rate ×{choices.DropRate:0.##}, empowerment ×{choices.EmpowermentScale:0.##})");

        module.Lifetime.Own(new Cleanup(() =>
        {
            SentinelDeploy.Clear();
            SentinelItems.Clear();
        }));

        // Items: drops, and the Sentinel slots (inventory row 72) taking only Sentinels, each type in its own slot.
        GameEvents.Drops.Add(id, SentinelItems.Drops);
        GameEvents.InventoryRefusal.Add(id, SentinelItems.Refusal);
        GameEvents.InventoryPlacementRefusal.Add(id, SentinelItems.PlacementRefusal);

        // Deploying: the SentinelRules HUD, the drones, empowerment and its rewards.
        SentinelDeploy.Register(id, module);
    }
}
