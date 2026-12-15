namespace LocalExile.Mods.ForbiddenCrafting;

/// <summary>The mod's currency items: what the server registers (ItemCatalog overlay) and what the client half's
/// datpatch appends. The type hash is the client's own: BaseItemTypes.HASH32 = MurmurHash2 of the Id, which Waypoint's
/// DatPatchMerger computes for an appended row and <see cref="ItemCatalog.ComputeHash32"/> computes here.</summary>
public sealed record Currency(string Key, string Id, string Name, string VisualId, ushort VisualHash16, ushort MaxStack,
    string Action, bool HoldsMod)
{
    public uint TypeHash => ItemCatalog.ComputeHash32(Id);
}

public static class Currencies
{
    public const string Folder = "Metadata/Items/Currency/Mods/forbiddencrafting/";

    // HASH16 keys checked free against the stock 3.29.3 ItemVisualIdentity rows and Siphon Orb's (0xD501, 0xD502).
    public static readonly Currency Empowerment = new("empowerment", Folder + "OrbOfEmpowerment", "Orb of Empowerment",
        "FcOrbOfEmpowerment", 0xFC01, 20, "reroll_mod_values", HoldsMod: false);
    public static readonly Currency Awakening = new("awakening", Folder + "OrbOfAwakening", "Orb of Awakening",
        "FcOrbOfAwakening", 0xFC03, 20, "reroll_mod_values", HoldsMod: false);
    public static readonly Currency ImplicitSiphoning = new("siphoning", Folder + "OrbOfImplicitSiphoning", "Orb of Implicit Siphoning",
        "FcOrbOfImplicitSiphoning", 0xFC06, 20, "reroll_implicit_mod", HoldsMod: false);
    public static readonly Currency ChargedImplicitSiphoning = new("charged", Folder + "ChargedOrbOfImplicitSiphoning",
        "Charged Orb of Implicit Siphoning", "FcChargedOrbOfImplicitSiphoning", 0xFC07, 1, "reroll_mod_values", HoldsMod: true);
    public static readonly Currency Necropolis = new("necropolis", Folder + "NecropolisOrb", "Necropolis Orb",
        "FcNecropolisOrb", 0xFC0B, 20, "reroll_mod_values", HoldsMod: false);
    public static readonly Currency Rune = new("rune", Folder + "RuneOrb", "Rune Orb",
        "FcRuneOrb", 0xFC0C, 20, "reroll_mod_values", HoldsMod: false);
    public static readonly Currency Labyrinth = new("labyrinth", Folder + "LabyrinthOrb", "Labyrinth Orb",
        "FcLabyrinthOrb", 0xFC14, 20, "labyrinth_enchant", HoldsMod: false);
    public static readonly Currency Scourge = new("scourge", Folder + "ScourgeOrb", "Scourge Orb",
        "FcScourgeOrb", 0xFC0E, 20, "reroll_mod_values", HoldsMod: false);

    // 0xFC0F, 0xFC10 and 0xFC12 are stock 3.29.3 visuals; 0xFC11 and 0xFC13 are free.
    public static readonly Currency UniqueSiphoning = new("unique", Folder + "OrbOfUniqueSiphoning", "Orb of Unique Siphoning",
        "FcOrbOfUniqueSiphoning", 0xFC11, 20, "reroll_mod_values", HoldsMod: false);
    public static readonly Currency ChargedUniqueSiphoning = new("chargedunique", Folder + "ChargedOrbOfUniqueSiphoning",
        "Charged Orb of Unique Siphoning", "FcChargedOrbOfUniqueSiphoning", 0xFC13, 1, "reroll_mod_values", HoldsMod: true);

    // Orb of Siphoning (0.5.13): Siphon Orb's stack and client action; Id, names, visuals: SiphonIdentity.
    public static readonly Currency Siphon = new("siphon", SiphonIdentity.EmptyId, SiphonIdentity.EmptyName,
        SiphonIdentity.EmptyVisual, SiphonIdentity.EmptyHash16, 20, "remove_random_mod", HoldsMod: false);
    public static readonly Currency ChargedSiphon = new("chargedsiphon", SiphonIdentity.ChargedId, SiphonIdentity.ChargedName,
        SiphonIdentity.ChargedVisual, SiphonIdentity.ChargedHash16, 1, "remove_random_mod", HoldsMod: true);
    public static readonly Currency[] All = [Empowerment, Awakening, ImplicitSiphoning, ChargedImplicitSiphoning, Necropolis, Rune, Labyrinth, Scourge,
        UniqueSiphoning, ChargedUniqueSiphoning, Siphon, ChargedSiphon];

    public static Currency? Of(uint typeHash) => All.FirstOrDefault(c => c.TypeHash == typeHash);

    static readonly IReadOnlyList<string> Plain = ["Base", "Usable", "Stack"];
    static readonly IReadOnlyList<string> WithMods = ["Base", "Usable", "Stack", "LocalStats", "Mods"];

    /// <summary>The server half of a currency item, as Siphon Orb registers its own (stackable currency, class row 30).</summary>
    public static ItemCatalog.BaseType BaseType(Currency c) => new(
        Row: -1, Id: c.Id, Name: c.Name, Hash: c.TypeHash, Width: 1, Height: 1, VisualIdentity: c.VisualHash16,
        Components: c.HoldsMod ? WithMods : Plain, MaxCharges: 0, Class: "StackableCurrency", Stance: 0xFF, DropLevel: 1,
        MaxStack: c.MaxStack, FullStackRow: -1)
    {
        GroundSize = 1, ModDomain = 43, ClassRow = 30, Unmodifiable = false,
        CanBeFractured = false, CanBeMirrored = false, CanBeCorrupted = false,
    };
}
