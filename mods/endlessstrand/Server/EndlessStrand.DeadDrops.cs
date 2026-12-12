using GameServer.Modding;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// Endless Strand: dead drops land as Fuel (design, Dec 8). Items that do nothing in the Strand (the Loop's opening ignores the
// map device, so scarabs, vessels, fragments and maps are dead; Harbinger shards have no combine in core) are swapped for a
// Fuel stack (Rogue's Marker) right before they reach the ground, from every source (kills, strongboxes, Ritual, chests).
// Any future scarab boost can't put a scarab in the Strand either. Kept as items: splinters (Melt takes them),
// essences, regular currency. Melt still handles what is already in the stash.
public sealed partial class EndlessStrandMod
{
    const bool DeadDropsToFuel = true;
    const int DeadScarabFuel = 10, DeadFragmentFuel = 10, DeadMapFuel = 5, DeadShardFuel = 1;   // vessels use MeltFixed (15 / 5)

    void HookDeadDrops(string id)
    {
        GameEvents.GroundItemPreparing.Add(id, (player, item) =>
        {
            if (!DeadDropsToFuel || !IsStrand(player) || ForgeCatalog(player) is not { } items || items.ByHash(item.TypeHash) is not { } t) return item;
            int fuel = DeadFuel(t, Math.Max(1, (int)item.StackSize));
            if (fuel <= 0 || items.Find(FuelBase) is not { Supported: true } ft || ft.Id != FuelBase) return item;
            int stack = Math.Clamp(fuel, 1, Math.Max(1, (int)ft.MaxStack));
            _mod.Log($"endlessstrand {Name(player)}: dead drop {t.Name} x{Math.Max(1, (int)item.StackSize)} -> {stack} Fuel");
            return ItemCatalog.Create(ft) with { StackSize = (ushort)stack };
        });
    }

    int DeadFuel(ItemCatalog.BaseType t, int n)
    {
        string id = t.Id;
        if (id == FuelBase) return 0;
        if (HarbingerShardBases.Contains(id)) return DeadShardFuel;                      // per drop, stacks are small
        if (MeltFixed.FirstOrDefault(m => m.Base == id).Fuel is int fx && fx > 0) return fx * n;   // Blood-filled / Ritual Vessel
        if (id.Contains("/Scarabs/", StringComparison.Ordinal)) return DeadScarabFuel * n;
        if (t.Class == "MapFragment") return DeadFragmentFuel * n;
        if (t.Class == "Map") return DeadMapFuel * n;
        return 0;
    }
}
