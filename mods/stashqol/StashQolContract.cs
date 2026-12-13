using System.Globalization;

namespace LocalExile.Mods.StashQol;

/// <summary>
/// Shared constants, protocol identifiers, and custom affinity matching helpers for <c>stashqol</c>.
/// Compiled directly into both <c>stashqol.dll</c> (server) and <c>stashqol.Client.dll</c> (LECE client).
/// </summary>
public static class StashQolProtocol
{
    public const string ModId = "stashqol";
    public const string ChannelName = "stashqol";

    public const string RegexRollerUiPath = "Metadata/UI/Mods/StashQol/RegexRoller.ui";
    public const string PobImportUiPath = "Metadata/UI/Mods/StashQol/PobImport.ui";

    public const string RegexRollerWindowId = "stashqol_regex_roller";
    public const string PobImportWindowId = "stashqol_pob_import";

    public const string BulkUseKeybindId = "stashqol.bulk_use";
    public const string CustomAffinityRouteId = "stashqol.custom_affinity";

    public const string VendorButtonUiPath = "Metadata/UI/Mods/StashQol/VendorButton.ui";
    public const int MaxPobCharacters = 1024 * 1024;
    public const int ConfirmationSeconds = 12;

    public const int MaxRegexRollsHardCap = 2000;
    public const int RegexTimeoutMilliseconds = 50;
    public const int MaxBulkUseHardCap = 500;

    public const string StackedDeckMetadata = "Metadata/Items/DivinationCards/DivinationCardDeck";
    public const string OrbOfRegretMetadata = "Metadata/Items/Currency/CurrencyPassiveRefund";
    public const string OrbOfUnmakingMetadata = "Metadata/Items/Currency/CurrencyAtlasPassiveRefund";
    public const string ChaosOrbMetadata = "Metadata/Items/Currency/CurrencyRerollRare";

    /// <summary>Canonical 13-tier linear Blight oil upgrade chain (3-to-1 per tier).</summary>
    public static readonly IReadOnlyList<string> BlightOilTiers =
    [
        "Clear Oil",
        "Sepia Oil",
        "Amber Oil",
        "Verdant Oil",
        "Teal Oil",
        "Azure Oil",
        "Indigo Oil",
        "Violet Oil",
        "Crimson Oil",
        "Black Oil",
        "Opalescent Oil",
        "Silver Oil",
        "Golden Oil",
    ];
    public static bool SelfUse(string path) => path is
        StackedDeckMetadata or OrbOfRegretMetadata or OrbOfUnmakingMetadata;

    // Only intercept repeatable crafting currencies. Unknown stacks keep their native right click.
    public static bool Targeted(string path) => path is
        ChaosOrbMetadata or "Metadata/Items/Currency/CurrencyRerollMagic"
        or "Metadata/Items/Currency/CurrencyRerollSocketColours"
        or "Metadata/Items/Currency/CurrencyRerollSocketNumbers"
        or "Metadata/Items/Currency/CurrencyRerollSocketLinks"
        or "Metadata/Items/Currency/CurrencyModValues"
        or "Metadata/Items/Currency/CurrencyRerollImplicit"
        or "Metadata/Items/Currency/CurrencyArmourQuality"
        or "Metadata/Items/Currency/CurrencyWeaponQuality"
        or "Metadata/Items/Currency/CurrencyFlaskQuality"
        or "Metadata/Items/Currency/CurrencyMapQuality"
        or "Metadata/Items/Currency/CurrencyGemQuality";
}

// The SDK tab Id is the inventory id, not the ordinal or the tab's textual database id.
public sealed record StashIdentity(int Index, uint Id, int Type, uint Mode, uint Flags, bool IsRemoveOnly);
public sealed record ItemLocation(uint InventoryId, uint ItemId, int GridX, int GridY, string MetadataPath);
public sealed record DepositAllRequest(StashIdentity Tab);
public sealed record VendorAllRequest(StashIdentity Tab, string? ConfirmationToken, Guid RequestId);
public sealed record InventorySortRequest(bool IncludeExpanded);
public sealed record UpgradeMapTiersRequest(StashIdentity Tab, int? SpecificTier, bool IncludeCorrupted);
public sealed record UpgradeBlightOilsRequest(StashIdentity Tab, string? StopAtTier);
public sealed record CaptureRequest(StashIdentity Tab, ItemLocation Target, string CurrencyMetadataPath, Guid RequestId);
public sealed record CaptureNotification(Guid RequestId, Guid Revision, string Name, string Currency, int Available);
public sealed record RollUntilRegexRequest(StashIdentity Tab, ItemLocation Target, Guid Revision,
    string CurrencyMetadataPath, string Pattern, int MaxRolls, bool IgnoreCase, bool MatchFullCard);
public sealed record BulkUseRequest(ItemLocation Hovered, ItemLocation? CursorSource, StashIdentity? Tab, int MaxActions);
public sealed record PobImportRequest(string Payload, bool AutoApplyOnLevelUp, bool ApplyImmediately);
public sealed record PobToggleAutoApplyRequest(bool Enabled);
public sealed record PobClearPlanRequest(bool Confirmed);
public sealed record StashQolToastNotification(string Feature, string Title, string Message,
    string Severity = "Info", string? ConfirmationToken = null, Guid? RequestId = null);
public sealed record CustomAffinityRouteRule(string Pattern, ushort TabIndex);
public sealed record CustomAffinitySyncNotification(IReadOnlyList<CustomAffinityRouteRule> Routes,
    IReadOnlyDictionary<uint, string> Classes, int MaxRegexRolls, bool VendorAllRequiresConfirmation,
    int BulkUseMaxActions, bool PobAutoApplyOnLevelUp, bool UpgradeCorruptedMaps, int PlanNodes, bool PlanAutoApply);

/// <summary>
/// Shared parser and matcher for custom stash affinity rules (<c>ClassOrMetadataOrBaseName=TabIndex</c>),
/// evaluated identically by server Deposit All and client Ctrl+Click (<c>IStashAffinityService</c>).
/// </summary>
public static class CustomAffinityMatcher
{
    public static bool TryParseEntry(string? raw, out CustomAffinityRouteRule rule)
    {
        rule = null!;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        int sep = raw.LastIndexOf('=');
        if (sep <= 0 || sep >= raw.Length - 1)
        {
            return false;
        }

        string pattern = raw[..sep].Trim();
        string tabText = raw[(sep + 1)..].Trim();
        if (pattern.Length == 0 || !ushort.TryParse(tabText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort tabIndex))
        {
            return false;
        }

        rule = new CustomAffinityRouteRule(NormalizePattern(pattern), tabIndex);
        return true;
    }

    public static string NormalizePattern(string pattern)
    {
        string trimmed = pattern.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "HELMET" or "HELMETS" or "HELMS" => "Helmets",
            "BODYARMOUR" or "BODYARMOURS" or "BODY_ARMOURS" or "BODY ARMOUR" or "BODY ARMOURS" or "CHEST" => "Body Armours",
            "GLOVE" or "GLOVES" => "Gloves",
            "BOOT" or "BOOTS" => "Boots",
            "BELT" or "BELTS" => "Belts",
            "RING" or "RINGS" => "Rings",
            "AMULET" or "AMULETS" => "Amulets",
            "WEAPON" or "WEAPONS" => "Weapons",
            "SHIELD" or "SHIELDS" => "Shields",
            "QUIVER" or "QUIVERS" => "Quivers",
            "JEWEL" or "JEWELS" => "Jewels",
            "FLASK" or "FLASKS" => "Flasks",
            _ => trimmed,
        };
    }

    public static IEnumerable<ushort> Matches(
        IReadOnlyList<CustomAffinityRouteRule> rules,
        string? metadataPath,
        string? baseName,
        string? itemClass = null)
    {
        if (rules.Count == 0) yield break;
        string path = (metadataPath ?? string.Empty).Replace('\\', '/');
        string? gearClass = ClassifyGear(path, itemClass);

        for (int i = 0; i < rules.Count; i++)
        {
            CustomAffinityRouteRule rule = rules[i];
            if (MatchesRule(rule.Pattern, path, baseName, itemClass, gearClass))
            {
                yield return rule.TabIndex;
            }
        }
    }

    private static bool MatchesRule(
        string pattern,
        string normalizedPath,
        string? baseName,
        string? itemClass,
        string? gearClass)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        // 1. Metadata path prefix or exact match.
        if (pattern.StartsWith("Metadata/", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath.StartsWith(pattern, StringComparison.OrdinalIgnoreCase);
        }

        // 2. Canonical gear category match (works on both client and server).
        if (gearClass is not null && string.Equals(gearClass, pattern, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 3. Exact server ItemClass match (for example "AbyssJewel", "Two Hand Swords").
        if (!string.IsNullOrWhiteSpace(itemClass) && string.Equals(itemClass, pattern, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 4. Exact BaseName match.
        if (!string.IsNullOrWhiteSpace(baseName) && string.Equals(baseName, pattern, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string? ClassifyGear(string path, string? itemClass)
    {
        if (path.Contains("/Helmets/", StringComparison.OrdinalIgnoreCase)) return "Helmets";
        if (path.Contains("/BodyArmours/", StringComparison.OrdinalIgnoreCase)) return "Body Armours";
        if (path.Contains("/Gloves/", StringComparison.OrdinalIgnoreCase)) return "Gloves";
        if (path.Contains("/Boots/", StringComparison.OrdinalIgnoreCase)) return "Boots";
        if (path.Contains("/Belts/", StringComparison.OrdinalIgnoreCase)) return "Belts";
        if (path.Contains("/Rings/", StringComparison.OrdinalIgnoreCase)) return "Rings";
        if (path.Contains("/Amulets/", StringComparison.OrdinalIgnoreCase)) return "Amulets";
        if (path.Contains("/Weapons/", StringComparison.OrdinalIgnoreCase)) return "Weapons";
        if (path.Contains("/Shields/", StringComparison.OrdinalIgnoreCase)) return "Shields";
        if (path.Contains("/Quivers/", StringComparison.OrdinalIgnoreCase)) return "Quivers";
        if (path.Contains("/Jewels/", StringComparison.OrdinalIgnoreCase)) return "Jewels";
        if (path.Contains("/Flasks/", StringComparison.OrdinalIgnoreCase)) return "Flasks";

        if (!string.IsNullOrWhiteSpace(itemClass))
        {
            if (itemClass.Contains("Helmet", StringComparison.OrdinalIgnoreCase)) return "Helmets";
            if (itemClass.Contains("Body Armour", StringComparison.OrdinalIgnoreCase)) return "Body Armours";
            if (itemClass.Contains("Glove", StringComparison.OrdinalIgnoreCase)) return "Gloves";
            if (itemClass.Contains("Boot", StringComparison.OrdinalIgnoreCase)) return "Boots";
            if (itemClass.Contains("Belt", StringComparison.OrdinalIgnoreCase)) return "Belts";
            if (itemClass.Contains("Ring", StringComparison.OrdinalIgnoreCase)) return "Rings";
            if (itemClass.Contains("Amulet", StringComparison.OrdinalIgnoreCase)) return "Amulets";
            if (itemClass.Contains("Shield", StringComparison.OrdinalIgnoreCase)) return "Shields";
            if (itemClass.Contains("Quiver", StringComparison.OrdinalIgnoreCase)) return "Quivers";
            if (itemClass.Contains("Jewel", StringComparison.OrdinalIgnoreCase)) return "Jewels";
            if (itemClass.Contains("Flask", StringComparison.OrdinalIgnoreCase)) return "Flasks";
        }

        return null;
    }
}
