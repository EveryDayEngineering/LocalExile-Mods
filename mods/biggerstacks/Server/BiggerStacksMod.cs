using GameServer.Core;
using GameServer.Modding;

namespace LocalExile.Mods.BiggerStacks;

/// <summary>
/// Raises per-cell stack limits with LocalExile's existing runtime <see cref="ItemCatalog.RegisterOverlay"/> catalog
/// overlays for ordinary stackable item types in the player inventory and normal stash tabs. Divination cards (a set is
/// a full stack), gold, microtransactions and types that become another item when full are left alone, as are item
/// types whose live stack size is at or above the configured cutoff. Special stash tabs keep their own limits.
/// </summary>
public sealed class BiggerStacksMod : IMod, IDisposable
{
    sealed record Choices(int MaxStack, int BelowStack);

    readonly List<IDisposable> overlays = [];

    public void Load(IModContext mod)
    {
        var choices = mod.Settings<Choices>();
        int maxStack = Math.Clamp(choices.MaxStack, 2, ushort.MaxValue);
        int belowStack = Math.Clamp(choices.BelowStack, 2, ushort.MaxValue);
        if (global::Program.Items is not { } items
            || !ClientTables.Has("CurrencyItems") || !ClientTables.Has("BaseItemTypes") || !ClientTables.Has("ItemClasses"))
        {
            mod.Log("stacks: item tables unavailable");
            return;
        }
        var bases = ClientTables.Table("BaseItemTypes");
        var classes = ClientTables.Table("ItemClasses");
        // Collect all base types before calling RegisterOverlay so ItemCatalog does not rebuild its snapshot per item.
        var pending = new List<ItemCatalog.BaseType>();
        foreach (var row in ClientTables.Table("CurrencyItems"))
        {
            if (row.LongOrNull("BaseItemTypesKey") is not long baseKey || baseKey < 0 || baseKey >= bases.Count) continue;
            var baseRow = bases[(int)baseKey];
            string? id = baseRow.Text("Id");
            if (string.IsNullOrEmpty(id) || id.Contains("LocalExile", StringComparison.OrdinalIgnoreCase)) continue;
            string cls = baseRow.LongOrNull("ItemClassesKey") is long classKey && classKey >= 0 && classKey < classes.Count
                ? classes[(int)classKey].Text("Id") ?? "" : "";
            if (cls is "DivinationCard" or "Gold" or "Microtransaction" or "InstanceLocalItem") continue;
            if (row.BoolOrNull("IsGold") == true || row.LongOrNull("FullStack_BaseItemTypesKey") is not null) continue;
            int stock = row.Int("StackSize");
            if (stock <= 1 || stock >= belowStack) continue;
            if (items.ById(id) is not { } type || !type.Components.Contains("Stack") || type.BecomesWhenFull) continue;
            int target = Math.Clamp(Math.Max(stock, maxStack), 1, ushort.MaxValue);
            if (target <= type.MaxStack) continue;
            pending.Add(type with { MaxStack = (ushort)target });
        }
        foreach (var updated in pending)
            overlays.Add(ItemCatalog.RegisterOverlay(mod.Manifest.Id, updated));
        mod.Log($"stacks: {pending.Count} item type(s) below {belowStack} raised to {maxStack} per cell (catalog overlays)");
    }

    public void Dispose()
    {
        if (overlays.Count == 0) return;
        var active = overlays.ToArray();
        overlays.Clear();
        foreach (var overlay in active) overlay.Dispose();
    }
}
