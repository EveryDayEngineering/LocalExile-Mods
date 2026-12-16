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
        if (!ClientTables.Has("CurrencyItems") || !ClientTables.Has("BaseItemTypes") || !ClientTables.Has("ItemClasses"))
        {
            mod.Log("stacks: item tables unavailable");
            return;
        }
        var bases = ClientTables.Table("BaseItemTypes");
        var classes = ClientTables.Table("ItemClasses");
        int count = 0;
        foreach (var row in ClientTables.Table("CurrencyItems"))
        {
            if (row.LongOrNull("BaseItemTypesKey") is not long baseKey || baseKey < 0 || baseKey >= bases.Count) continue;
            var baseRow = bases[(int)baseKey];
            string? id = baseRow.Text("Id");
            if (string.IsNullOrEmpty(id) || id.Contains("LocalExile", StringComparison.OrdinalIgnoreCase)) continue;
            string cls = baseRow.LongOrNull("ItemClassesKey") is long classKey && classKey >= 0 && classKey < classes.Count
                ? classes[(int)classKey].Text("Id") ?? "" : "";
            if (cls is "DivinationCard" or "Gold" or "Microtransaction" or "InstanceLocalItem") continue;
            if (row.LongOrNull("FullStack_BaseItemTypesKey") is not null) continue;
            int stock = row.Int("StackSize");
            if (stock <= 1 || stock >= belowStack) continue;
            int target = Math.Clamp(Math.Max(stock, maxStack), 1, ushort.MaxValue);
            if (target == stock) continue;
            if (global::Program.Items.ById(id) is not { } type) continue;
            overlays.Add(ItemCatalog.RegisterOverlay(mod.Manifest.Id, type with { MaxStack = (ushort)target }));
            count++;
        }
        mod.Log($"stacks: {count} item type(s) below {belowStack} raised to {maxStack} per cell (catalog overlays)");
    }

    public void Dispose()
    {
        foreach (var overlay in overlays) overlay.Dispose();
        overlays.Clear();
    }
}
