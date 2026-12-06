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

    public const string SlotDepositAllId = "stashqol.deposit_all";
    public const string SlotSortInventoryId = "stashqol.sort_inventory";
    public const string SlotRegexRollerId = "stashqol.regex_roller";
    public const string SlotPobImportId = "stashqol.pob_import";
    public const string SlotVendorAllId = "stashqol.vendor_all";
    public const string SlotUpgradeMapsId = "stashqol.upgrade_maps";
    public const string SlotUpgradeOilsId = "stashqol.upgrade_oils";

    public const int MainInventoryWidth = 12;
    public const int MainInventoryHeight = 5;
    public const int MaxRegexRollsHardCap = 2000;
    public const int RegexTimeoutMilliseconds = 50;
    public const int MaxBulkUseHardCap = 500;
    public const ushort BlightMaxStackSize = 5000;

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
}

/// <summary>Deposits eligible main-inventory items into affinity tabs (or fallback tab).</summary>
public sealed record DepositAllRequest(
    int? FallbackTabIndex,
    bool RespectAffinities = true);

/// <summary>Vendors eligible items in the specified personal stash tab via <c>VendorQuote</c>.</summary>
public sealed record VendorAllRequest(
    int TabIndex,
    bool Confirmed = false);

/// <summary>Sorts and deterministically bin-packs the character's 12×5 main inventory.</summary>
public sealed record InventorySortRequest(
    bool IncludeExpanded = false);

/// <summary>Upgrades 3-to-1 normal group-0 maps inside the specified Map Stash tab.</summary>
public sealed record UpgradeMapTiersRequest(
    int MapTabIndex,
    int? SpecificTier = null,
    bool IncludeCorrupted = false);

/// <summary>Cascades 3-to-1 upgrades across the 13-tier Blight oil chain in the Blight Stash tab.</summary>
public sealed record UpgradeBlightOilsRequest(
    int BlightTabIndex,
    string? StopAtTier = null);

/// <summary>Rolls a currency item onto a target item until its rendered modifiers match <paramref name="Pattern"/>.</summary>
public sealed record RollUntilRegexRequest(
    uint TargetInventoryId,
    uint TargetItemId,
    int TargetGridX,
    int TargetGridY,
    string CurrencyMetadataPath,
    string Pattern,
    int MaxRolls = 200,
    bool IgnoreCase = true,
    bool MatchFullCard = false);

/// <summary>Executes bulk stack use triggered by <c>Ctrl+Shift+RMB</c> on a hovered inventory or stash item.</summary>
public sealed record BulkUseRequest(
    uint HoveredInventoryId,
    uint HoveredItemId,
    int HoveredGridX,
    int HoveredGridY,
    string HoveredMetadataPath,
    uint HoveredStackSize,
    uint? CursorSourceInventoryId = null,
    uint? CursorItemId = null,
    string? CursorMetadataPath = null,
    uint CursorStackSize = 0,
    int MaxActions = 200);

/// <summary>Imports a PoB passive tree plan (Base64/zlib, XML, or node list) and optionally applies connected nodes.</summary>
public sealed record PobImportRequest(
    string Payload,
    bool AutoApplyOnLevelUp = true,
    bool ApplyImmediately = true);

/// <summary>Toggles automatic passive allocation on <c>GameEvents.LevelUp</c>.</summary>
public sealed record PobToggleAutoApplyRequest(bool Enabled);

/// <summary>Clears any stored PoB passive plan for the active character.</summary>
public sealed record PobClearPlanRequest();

/// <summary>Server-to-client QoL execution summary displayed via <c>IToastService</c> and open dialog status labels.</summary>
public sealed record StashQolToastNotification(
    string Feature,
    string Title,
    string Message,
    string Severity = "Info",
    int AffectedCount = 0,
    bool RequiresConfirmation = false,
    int? PendingTabIndex = null);

/// <summary>One custom stash affinity rule routing matching items to a zero-based personal stash tab index.</summary>
public sealed record CustomAffinityRouteRule(
    string Pattern,
    ushort TabIndex);

/// <summary>Server-to-client sync of configured custom stash affinity routes for <c>IStashAffinityService</c>.</summary>
public sealed record CustomAffinitySyncNotification(
    IReadOnlyList<CustomAffinityRouteRule> Routes);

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

    public static ushort? FindMatch(
        IReadOnlyList<CustomAffinityRouteRule> rules,
        string? metadataPath,
        string? baseName,
        string? itemClass = null)
    {
        if (rules.Count == 0)
        {
            return null;
        }

        string path = (metadataPath ?? string.Empty).Replace('\\', '/');
        string? gearClass = ClassifyGear(path, itemClass);

        for (int i = 0; i < rules.Count; i++)
        {
            CustomAffinityRouteRule rule = rules[i];
            if (MatchesRule(rule.Pattern, path, baseName, itemClass, gearClass))
            {
                return rule.TabIndex;
            }
        }

        return null;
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
