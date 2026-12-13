namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>
/// Who the Orbs of Siphoning are, compiled into both halves: Forbidden Crafting's own items, in its folder and under
/// their own names, so they live beside the separate Siphon Orb mod (siphon-orb) and never touch its items.
/// </summary>
public static class SiphonIdentity
{
    public const string Folder = "Metadata/Items/Currency/Mods/forbiddencrafting/";
    public const string EmptyId = Folder + "ForbiddenOrbOfSiphoning";
    public const string ChargedId = Folder + "ChargedForbiddenOrbOfSiphoning";
    public const string EmptyName = "Forbidden Orb of Siphoning";
    public const string ChargedName = "Charged " + EmptyName;
    public const string EmptyVisual = "FcForbiddenOrbOfSiphoning";
    public const string ChargedVisual = "FcChargedForbiddenOrbOfSiphoning";
    public const ushort EmptyHash16 = 0xFC16;
    public const ushort ChargedHash16 = 0xFC17;
}
