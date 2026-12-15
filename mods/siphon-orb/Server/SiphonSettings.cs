using GameServer.Modding;

namespace LocalExile.Mods.SiphonOrb;

/// <summary>
/// Runtime settings for <c>siphon-orb</c>, bound from <c>settings.json</c> (and user overrides in <c>data/mods/siphon-orb.json</c>).
/// </summary>
internal sealed record SiphonSettings
{
    public const int DefaultGrant = 5;
    public const double DefaultDropWeight = 25.0;
    public const int DefaultMinAreaLevel = 45;
    public const int DefaultMaxAreaLevel = 0;

    public static readonly IReadOnlyList<string> DefaultSources =
    [
        "MonsterKill",
        "Container",
        "Strongbox",
        "BossBonus",
        "MapCurrency",
    ];

    public static readonly IReadOnlyList<string> DefaultMonsterRarity =
    [
        "Normal",
        "Magic",
        "Rare",
        "Unique",
        "Boss",
    ];

    public static SiphonSettings Default => new();

    public IReadOnlyList<string> ChatCharacters { get; init; } = [];
    public int DefaultGrantCount { get; init; } = DefaultGrant;
    public bool AllowCrossSlotReplacement { get; init; } = true;
    public bool AllowCrossClassImbue { get; init; } = false;
    public bool PreserveExactRolledValues { get; init; } = true;
    public bool EnableNaturalDrops { get; init; } = true;
    public double DropWeight { get; init; } = DefaultDropWeight;
    public int MinAreaLevel { get; init; } = DefaultMinAreaLevel;
    public int MaxAreaLevel { get; init; } = DefaultMaxAreaLevel;
    public IReadOnlyList<string> Sources { get; init; } = DefaultSources;
    public IReadOnlyList<string> MonsterRarity { get; init; } = DefaultMonsterRarity;

    public SiphonSettings Normalized()
    {
        IReadOnlyList<string> chatCharacters = ChatCharacters is { Count: > 0 }
            ? [.. ChatCharacters.Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]
            : [];
        int grant = Math.Clamp(DefaultGrantCount, 1, SiphonProtocol.EmptyOrbMaxStack);
        double weight = double.IsFinite(DropWeight) && DropWeight > 0 ? Math.Clamp(DropWeight, 0.01, 100000.0) : DefaultDropWeight;
        int minArea = Math.Clamp(MinAreaLevel, 1, 100);
        int maxArea = MaxAreaLevel <= 0 ? 0 : Math.Clamp(MaxAreaLevel, minArea, 100);
        IReadOnlyList<string> sources = Sources is { Count: > 0 } ? Sources : DefaultSources;
        IReadOnlyList<string> rarities = MonsterRarity is { Count: > 0 } ? MonsterRarity : DefaultMonsterRarity;

        return this with
        {
            ChatCharacters = chatCharacters,
            DefaultGrantCount = grant,
            DropWeight = weight,
            MinAreaLevel = minArea,
            MaxAreaLevel = maxArea,
            Sources = sources,
            MonsterRarity = rarities,
        };
    }

    public DropSourceMask ResolveSources()
    {
        DropSourceMask mask = DropSourceMask.None;
        if (Sources is not null)
        {
            foreach (string raw in Sources)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                switch (raw.Trim().ToLowerInvariant())
                {
                    case "monsterkill": mask |= DropSourceMask.MonsterKill; break;
                    case "container": mask |= DropSourceMask.Container; break;
                    case "strongbox": mask |= DropSourceMask.Strongbox; break;
                    case "bossbonus": mask |= DropSourceMask.BossBonus; break;
                    case "mapcurrency": mask |= DropSourceMask.MapCurrency; break;
                    case "all": mask |= DropSourceMask.All; break;
                }
            }
        }

        return mask == DropSourceMask.None ? DropSourceMask.All : mask;
    }

    public DropMonsterFilter ResolveMonsterRarity()
    {
        DropMonsterFilter filter = DropMonsterFilter.None;
        if (MonsterRarity is not null)
        {
            foreach (string raw in MonsterRarity)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                switch (raw.Trim().ToLowerInvariant())
                {
                    case "normal": filter |= DropMonsterFilter.Normal; break;
                    case "magic": filter |= DropMonsterFilter.Magic; break;
                    case "rare": filter |= DropMonsterFilter.Rare; break;
                    case "unique": filter |= DropMonsterFilter.Unique; break;
                    case "boss": filter |= DropMonsterFilter.Boss; break;
                    case "all":
                    case "any": filter |= DropMonsterFilter.Any; break;
                }
            }
        }

        return filter == DropMonsterFilter.None ? DropMonsterFilter.Any : filter;
    }

    public static SiphonSettings Load(IModContext mod)
    {
        try
        {
            return mod.Settings<SiphonSettings>().Normalized();
        }
        catch (Exception ex)
        {
            mod.Log($"[siphon-orb] Failed to bind settings.json, using defaults: {ex.Message}");
            return Default;
        }
    }
}
