using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.SkipCampaign;

/// <summary>
/// Gateway-independent projection of LocalExile <c>CharacterCreatedContext</c> passed into
/// <see cref="SkipCampaignHandler.OnCharacterCreated"/>.
/// </summary>
public sealed record SkipCampaignCharacterCreatedInput(
    string Account,
    Guid CharacterId,
    string CharacterName,
    string League,
    bool Hardcore,
    bool Ssf,
    IReadOnlyDictionary<string, string> CreationOptions);

/// <summary>
/// Result of evaluating a brand-new character against <see cref="SkipCampaignHandler"/> before
/// Auth sends <c>S-&gt;C 0x15 / 0x13</c> and assigns the first area.
/// </summary>
public sealed record SkipCampaignCharacterCreatedEffect(
    bool Applied,
    string? StartingAreaId = null,
    int? StartingLevel = null,
    bool SuppressStartKit = false,
    string? DenialReason = null);

/// <summary>
/// Gateway-independent projection of LocalExile <c>CharacterSaves.LeagueCharacterInfo</c> used to verify
/// prior league completion while enforcing exact league, SSF, and Hardcore-death isolation.
/// </summary>
public sealed record SkipCampaignLeagueCharacterSnapshot(
    Guid Id,
    string Name,
    int Level,
    string League,
    string AreaId,
    string? LastTown,
    bool HardcoreDead = false,
    bool PermanentlyDead = false);

/// <summary>
/// Abstraction over LocalExile's <c>CharacterSaves.GetLeagueCharacters(account, league, includeDead)</c>.
/// </summary>
public interface ISkipCampaignEligibilitySource
{
    /// <summary>
    /// Lists characters owned by <paramref name="account"/> in exact <paramref name="league"/>,
    /// excluding dead Hardcore characters when <paramref name="includeDead"/> is <c>false</c>.
    /// </summary>
    IReadOnlyList<SkipCampaignLeagueCharacterSnapshot> GetLeagueCharacters(
        string account,
        string league,
        bool includeDead = false);
}

/// <summary>
/// Abstraction over LocalExile's <c>IPlayerWorld</c> progression facades so
/// <see cref="SkipCampaignHandler"/> can be tested deterministically without a live Gateway.
/// </summary>
public interface ISkipCampaignPlayerWorld
{
    Guid CharacterId { get; }
    string CharacterName { get; }
    string Account { get; }
    string League { get; }
    string CurrentAreaId { get; }
    int Level { get; }
    uint Gold { get; }
    ushort RefundPoints { get; }
    int AscendancyPointsEarned { get; }

    bool HasQuestFlag(string flag, bool earnedOnly = false);
    bool CanApplyProgression(out string? refusalReason);
    bool CanTravelTo(string areaId, out string? refusalReason);
    Task<bool> SetLevelAsync(int level, string? reason = null, CancellationToken cancellationToken = default);
    Task<int> GrantCampaignFlagsAsync(IEnumerable<string> flags, bool reconcileImportedPoints, CancellationToken cancellationToken = default);
    Task SetLeagueQuestFlagsAsync(IEnumerable<int> flags, CancellationToken cancellationToken = default);
    Task<int> GrantWaypointsAsync(IEnumerable<string> areaIds, string? reason = null, CancellationToken cancellationToken = default);
    Task<ushort> SetRefundPointsAsync(ushort points, CancellationToken cancellationToken = default);
    Task<int> AwardAscendancyAsync(IEnumerable<string> awardKeys, CancellationToken cancellationToken = default);
    Task<(long GoldGranted, uint TotalGold, bool ReceiptConfirmed)> GrantGoldIdempotentlyAsync(
        long delta,
        Guid characterId,
        string receiptKey,
        string? reason = null,
        CancellationToken cancellationToken = default);
    Task<bool> TravelToAsync(string areaId, string reason, CancellationToken cancellationToken = default);
    string? GetCharacterData(string key);
    bool ChangeCharacterData(string key, Func<string?, string?> change);
    bool RemoveCharacterData(string key);
}

/// <summary>
/// Pending one-time post-entry grant queued during <c>GameEvents.CharacterCreated</c> and consumed on first login.
/// </summary>
public sealed record SkipCampaignPendingGrant(
    Guid CharacterId,
    string CharacterName,
    string Account,
    string League,
    string StartingAreaId,
    int StartingLevel,
    SkipCampaignSettings SettingsSnapshot,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Result of running <see cref="SkipCampaignHandler.OnFirstEnterAsync"/> or <see cref="SkipCampaignHandler.ApplyDirectAsync"/>.
/// </summary>
public sealed record SkipCampaignFirstEnterResult(
    bool Applied,
    bool AlreadyFinalized,
    SkipCampaignAppliedNotice? Notice = null,
    string? DenialReason = null,
    string? TravelFailure = null,
    bool TravelInitiated = false,
    bool TravelRetried = false,
    string? TravelTargetAreaId = null);

/// <summary>
/// Core domain handler implementing opt-in Skip Campaign eligibility checks, <c>CharacterCreated</c>
/// starting-state overrides, versioned durable pending-grant snapshots, and staged idempotent
/// progression / atomic gold / retryable travel execution.
/// </summary>
public sealed class SkipCampaignHandler
{
    private sealed record DeniedEntry(string Reason, DateTimeOffset CreatedUtc);

    private const int CachePruneThreshold = 256;
    private static readonly TimeSpan CacheEntryTtl = TimeSpan.FromHours(24);

    private readonly ISkipCampaignEligibilitySource _eligibilitySource;
    private readonly Action<SkipCampaignPendingGrant>? _persistPending;
    private readonly Func<string, string>? _resolveAreaDisplayName;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<Guid, SkipCampaignPendingGrant> _pendingById = new();
    private readonly ConcurrentDictionary<Guid, DeniedEntry> _deniedById = new();
    private readonly ConcurrentDictionary<string, byte> _inProgress = new(StringComparer.OrdinalIgnoreCase);

    public SkipCampaignSettings Settings { get; }

    public SkipCampaignHandler(
        SkipCampaignSettings settings,
        ISkipCampaignEligibilitySource eligibilitySource,
        Action<string>? log = null,
        Action<SkipCampaignPendingGrant>? persistPending = null,
        Func<string, string>? resolveAreaDisplayName = null)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _eligibilitySource = eligibilitySource ?? throw new ArgumentNullException(nameof(eligibilitySource));
        _log = log;
        _persistPending = persistPending;
        _resolveAreaDisplayName = resolveAreaDisplayName;
    }

    public bool HasPendingGrant(Guid characterId) => _pendingById.ContainsKey(characterId);

    /// <summary>Why a character that opted in was denied, once: for its first in-game arrival.</summary>
    public string? TakeDenial(Guid characterId) =>
        _deniedById.TryRemove(characterId, out DeniedEntry? entry) ? entry.Reason : null;

    /// <summary>
    /// Evaluates <c>GameEvents.CharacterCreated</c> options and league eligibility. When approved,
    /// records a versioned pending one-time post-entry grant snapshot (in memory and via <c>persistPending</c>)
    /// and returns <c>StartingAreaId</c>, <c>StartingLevel</c>, and <c>SuppressStartKit = true</c>.
    /// </summary>
    public SkipCampaignCharacterCreatedEffect OnCharacterCreated(SkipCampaignCharacterCreatedInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!SkipCampaignProtocol.IsOptInEnabled(input.CreationOptions))
        {
            return new SkipCampaignCharacterCreatedEffect(Applied: false);
        }

        if (!Settings.Enabled)
        {
            return Deny(input, "Skip Campaign is disabled.");
        }

        if (Settings.RequireLeagueCompletion && !HasCompletedCampaignInLeague(input.Account, input.CharacterId, input.CharacterName, input.League))
        {
            return Deny(input, $"Requires a living campaign-completed character (level {Settings.CompletionMinLevel}+, in Karui Shores, or in endgame maps) in league '{input.League}'.");
        }

        string startingArea = ResolveStartingArea(Settings);
        int startingLevel = Math.Clamp(Settings.StartingLevel, 1, 100);
        SkipCampaignSettings immutableSnapshot = Settings with
        {
            StartingAreaId = startingArea,
            StartingLevel = startingLevel,
            StartingGold = Math.Clamp(Settings.StartingGold, 0, 10_000_000),
            RefundPoints = (ushort)Math.Clamp(Settings.RefundPoints, (ushort)0, (ushort)255),
        };

        var grant = new SkipCampaignPendingGrant(
            CharacterId: input.CharacterId,
            CharacterName: input.CharacterName,
            Account: input.Account,
            League: input.League,
            StartingAreaId: startingArea,
            StartingLevel: startingLevel,
            SettingsSnapshot: immutableSnapshot,
            CreatedUtc: DateTimeOffset.UtcNow);

        if (!string.IsNullOrWhiteSpace(input.CharacterName))
        {
            _persistPending?.Invoke(grant);
        }

        if (input.CharacterId != Guid.Empty)
        {
            PruneStaleCachesIfNeeded();
            _pendingById[input.CharacterId] = grant;
        }

        _log?.Invoke($"[skip-campaign] Approved for '{input.CharacterName}' ({input.Account}/{input.League}) -> {startingArea} Lv.{startingLevel} (SuppressStartKit=true).");
        return new SkipCampaignCharacterCreatedEffect(
            Applied: true,
            StartingAreaId: startingArea,
            StartingLevel: startingLevel,
            SuppressStartKit: true);
    }

    private SkipCampaignCharacterCreatedEffect Deny(SkipCampaignCharacterCreatedInput input, string reason)
    {
        _log?.Invoke($"[skip-campaign] Denied for '{input.CharacterName}' ({input.Account}/{input.League}): {reason}");
        if (input.CharacterId != Guid.Empty)
        {
            PruneStaleCachesIfNeeded();
            _deniedById[input.CharacterId] = new DeniedEntry(reason, DateTimeOffset.UtcNow);
        }

        return new SkipCampaignCharacterCreatedEffect(Applied: false, DenialReason: reason);
    }

    /// <summary>
    /// Clears any persisted pending-travel marker once the character enters the approved destination area.
    /// </summary>
    public static bool ClearPendingTravelIfArrived(ISkipCampaignPlayerWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        string? pendingArea = GetPendingTravelArea(world);
        if (pendingArea is null)
        {
            return false;
        }

        if (string.Equals(world.CurrentAreaId, pendingArea, StringComparison.OrdinalIgnoreCase))
        {
            return world.RemoveCharacterData(SkipCampaignProtocol.PendingTravelCharacterDataKey);
        }

        return false;
    }

    /// <summary>
    /// Applies one-time campaign progression on the character's first in-game arrival.
    /// Checks both in-memory queued grants and persisted versioned JSON <see cref="SkipCampaignProtocol.PendingCharacterDataKey"/>
    /// so grants survive a Gateway restart or mod reload using the immutable approved snapshot.
    /// </summary>
    public async Task<SkipCampaignFirstEnterResult> OnFirstEnterAsync(
        ISkipCampaignPlayerWorld world,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(world);
        ClearPendingTravelIfArrived(world);

        SkipCampaignPendingGrant? pending = ResolvePendingGrant(world);
        if (pending is null)
        {
            bool persisted = IsPersistedFinalized(world);
            return new SkipCampaignFirstEnterResult(Applied: false, AlreadyFinalized: persisted);
        }

        return await ApplyGrantAsync(world, pending, raiseLevelAndTravel: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Vanilla-client fallback (<c>/skipcampaign apply</c>): validates travel eligibility before any mutation,
    /// applies the exact same staged idempotent progression and atomic gold credit, raises character level if below
    /// <c>StartingLevel</c>, and travels the player to <c>StartingAreaId</c>. If progression already finalized but
    /// travel previously failed or was interrupted, retries travel ONLY without re-granting progression or gold.
    /// </summary>
    public async Task<SkipCampaignFirstEnterResult> ApplyDirectAsync(
        ISkipCampaignPlayerWorld world,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(world);
        ClearPendingTravelIfArrived(world);

        if (IsPersistedFinalized(world))
        {
            string? pendingTravelArea = GetPendingTravelArea(world);
            if (pendingTravelArea is null)
            {
                return new SkipCampaignFirstEnterResult(
                    Applied: false,
                    AlreadyFinalized: true,
                    DenialReason: "Campaign skip has already been applied to this character.");
            }

            return await RetryPendingTravelAsync(world, pendingTravelArea, cancellationToken).ConfigureAwait(false);
        }

        if (!Settings.Enabled)
        {
            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: false,
                DenialReason: "Skip Campaign is disabled in settings.");
        }

        if (Settings.RequireLeagueCompletion &&
            !HasCompletedCampaignInLeague(world.Account, world.CharacterId, world.CharacterName, world.League))
        {
            string reason = $"Requires a living campaign-completed character (level {Settings.CompletionMinLevel}+, in Karui Shores, or in endgame maps) in league '{world.League}'.";
            return new SkipCampaignFirstEnterResult(Applied: false, AlreadyFinalized: false, DenialReason: reason);
        }

        SkipCampaignPendingGrant? existingPending = ResolvePendingGrant(world);
        string startingArea = existingPending is not null
            ? existingPending.StartingAreaId
            : ResolveStartingArea(Settings);
        int startingLevel = existingPending is not null
            ? Math.Clamp(existingPending.StartingLevel, 1, 100)
            : Math.Clamp(Settings.StartingLevel, 1, 100);

        // Unconditionally validate player eligibility (alive, connected, not Hardcore-blocked, saves open)
        // even when already standing in the destination area.
        if (!world.CanApplyProgression(out string? applyRefusal))
        {
            string detail = string.IsNullOrWhiteSpace(applyRefusal) ? "character is not eligible right now" : applyRefusal;
            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: false,
                DenialReason: $"Cannot apply campaign skip right now: {detail}.");
        }

        // Pre-flight travel eligibility BEFORE mutating progression/gold so a restricted character
        // does not consume the one-time skip or mutate state while unable to travel.
        bool needsTravel = !string.Equals(world.CurrentAreaId, startingArea, StringComparison.OrdinalIgnoreCase);
        if (needsTravel && !world.CanTravelTo(startingArea, out string? refusal))
        {
            string detail = string.IsNullOrWhiteSpace(refusal) ? "cannot travel right now" : refusal;
            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: false,
                DenialReason: $"Cannot apply campaign skip right now: {detail}.");
        }

        SkipCampaignPendingGrant grant = existingPending ?? new SkipCampaignPendingGrant(
            CharacterId: world.CharacterId,
            CharacterName: world.CharacterName,
            Account: world.Account,
            League: world.League,
            StartingAreaId: startingArea,
            StartingLevel: startingLevel,
            SettingsSnapshot: Settings with
            {
                StartingAreaId = startingArea,
                StartingLevel = startingLevel,
                StartingGold = Math.Clamp(Settings.StartingGold, 0, 10_000_000),
                RefundPoints = (ushort)Math.Clamp(Settings.RefundPoints, (ushort)0, (ushort)255),
            },
            CreatedUtc: DateTimeOffset.UtcNow);

        // Persist the approved direct-apply snapshot BEFORE mutating progression/gold so any interruption
        // retains deterministic recovery with the same approved settings snapshot.
        if (existingPending is null)
        {
            string encoded = EncodePendingRecord(grant);
            world.ChangeCharacterData(SkipCampaignProtocol.PendingCharacterDataKey, _ => encoded);
        }

        return await ApplyGrantAsync(world, grant, raiseLevelAndTravel: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SkipCampaignFirstEnterResult> RetryPendingTravelAsync(
        ISkipCampaignPlayerWorld world,
        string targetAreaId,
        CancellationToken cancellationToken)
    {
        string lockKey = BuildCharacterLockKey(world.CharacterId, world.CharacterName);
        if (!_inProgress.TryAdd(lockKey, 1))
        {
            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: true,
                DenialReason: "Campaign skip travel is already in progress for this character.");
        }

        try
        {
            if (string.Equals(world.CurrentAreaId, targetAreaId, StringComparison.OrdinalIgnoreCase))
            {
                world.RemoveCharacterData(SkipCampaignProtocol.PendingTravelCharacterDataKey);
                return new SkipCampaignFirstEnterResult(
                    Applied: false,
                    AlreadyFinalized: true,
                    DenialReason: "Campaign skip has already been applied to this character.");
            }

            if (!world.CanTravelTo(targetAreaId, out string? refusal))
            {
                string detail = string.IsNullOrWhiteSpace(refusal) ? "cannot travel right now" : refusal;
                return new SkipCampaignFirstEnterResult(
                    Applied: false,
                    AlreadyFinalized: true,
                    TravelFailure: $"Cannot travel to '{FormatAreaName(targetAreaId)}' yet: {detail}. Run /skipcampaign apply again once ready.",
                    TravelTargetAreaId: targetAreaId);
            }

            bool travelled = await world.TravelToAsync(targetAreaId, "skip-campaign", cancellationToken).ConfigureAwait(false);
            if (!travelled)
            {
                return new SkipCampaignFirstEnterResult(
                    Applied: false,
                    AlreadyFinalized: true,
                    TravelFailure: $"Could not travel to '{FormatAreaName(targetAreaId)}'. Run /skipcampaign apply again once ready.",
                    TravelTargetAreaId: targetAreaId);
            }

            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: true,
                TravelInitiated: true,
                TravelRetried: true,
                TravelTargetAreaId: targetAreaId);
        }
        finally
        {
            _inProgress.TryRemove(lockKey, out _);
        }
    }

    /// <summary>
    /// Encodes a versioned JSON pending-grant snapshot using <see cref="Utf8JsonWriter"/> (zero STJ type cache).
    /// </summary>
    public static string EncodePendingRecord(SkipCampaignPendingGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        SkipCampaignSettings cfg = grant.SettingsSnapshot;
        var buffer = new ArrayBufferWriter<byte>(384);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", SkipCampaignProtocol.PendingRecordSchemaVersion);
            w.WriteString("characterId", grant.CharacterId == Guid.Empty ? string.Empty : grant.CharacterId.ToString("D"));
            w.WriteString("characterName", grant.CharacterName ?? string.Empty);
            w.WriteString("account", grant.Account ?? string.Empty);
            w.WriteString("league", grant.League ?? string.Empty);
            w.WriteString("startingAreaId", grant.StartingAreaId);
            w.WriteNumber("startingLevel", Math.Clamp(grant.StartingLevel, 1, 100));
            w.WriteBoolean("grantCampaignPassiveBooks", cfg.GrantCampaignPassiveBooks);
            w.WriteBoolean("grantAscendancyTrials", cfg.GrantAscendancyTrials);
            w.WriteNumber("startingGold", Math.Clamp(cfg.StartingGold, 0, 10_000_000));
            w.WriteNumber("refundPoints", Math.Clamp(cfg.RefundPoints, (ushort)0, (ushort)255));
            w.WriteString("createdUtc", grant.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Encodes a durable per-character starting-gold deposit receipt written atomically alongside gold credit.
    /// </summary>
    public static string EncodeGoldReceipt(Guid characterId, long amountGranted, DateTimeOffset grantedUtc)
    {
        var buffer = new ArrayBufferWriter<byte>(160);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 1);
            w.WriteString("characterId", characterId == Guid.Empty ? string.Empty : characterId.ToString("D"));
            w.WriteNumber("amount", amountGranted);
            w.WriteString("utc", grantedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string EncodePendingMarker(string startingAreaId, int startingLevel) =>
        string.Create(CultureInfo.InvariantCulture, $"{startingAreaId}|{startingLevel}");

    public static bool TryDecodePendingMarker(string? raw, out string startingAreaId, out int startingLevel)
    {
        startingAreaId = SkipCampaignProtocol.DefaultStartingAreaId;
        startingLevel = SkipCampaignProtocol.DefaultStartingLevel;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                string? area = ReadString(doc.RootElement, "startingAreaId");
                if (!string.IsNullOrWhiteSpace(area))
                {
                    startingAreaId = area.Trim();
                }

                int lvl = ReadInt32(doc.RootElement, "startingLevel", startingLevel);
                startingLevel = Math.Clamp(lvl, 1, 100);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        int sep = trimmed.IndexOf('|');
        if (sep < 0)
        {
            startingAreaId = trimmed;
            return true;
        }

        string legacyArea = trimmed[..sep].Trim();
        if (legacyArea.Length > 0)
        {
            startingAreaId = legacyArea;
        }

        if (int.TryParse(trimmed[(sep + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            startingLevel = Math.Clamp(parsed, 1, 100);
        }

        return true;
    }

    private bool TryDecodePendingRecord(string? raw, ISkipCampaignPlayerWorld world, out SkipCampaignPendingGrant? grant, out bool identityMismatch)
    {
        grant = null;
        identityMismatch = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (!trimmed.StartsWith('{'))
        {
            if (!TryDecodePendingMarker(trimmed, out string legacyArea, out int legacyLevel))
            {
                return false;
            }

            grant = new SkipCampaignPendingGrant(
                CharacterId: world.CharacterId,
                CharacterName: world.CharacterName,
                Account: world.Account,
                League: world.League,
                StartingAreaId: legacyArea,
                StartingLevel: legacyLevel,
                SettingsSnapshot: Settings with
                {
                    StartingAreaId = legacyArea,
                    StartingLevel = legacyLevel,
                },
                CreatedUtc: DateTimeOffset.UtcNow);
            return true;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            int schemaVersion = ReadInt32(root, "schemaVersion", 0);
            if (schemaVersion <= 0 || schemaVersion > SkipCampaignProtocol.PendingRecordSchemaVersion)
            {
                return false;
            }

            string? storedIdText = ReadString(root, "characterId");
            Guid storedId = Guid.TryParse(storedIdText, out Guid parsedId) ? parsedId : Guid.Empty;
            string storedName = ReadString(root, "characterName") ?? string.Empty;
            string storedAccount = ReadString(root, "account") ?? string.Empty;
            string storedLeague = ReadString(root, "league") ?? string.Empty;

            if (storedId != Guid.Empty && world.CharacterId != Guid.Empty && storedId != world.CharacterId)
            {
                identityMismatch = true;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(storedName) &&
                !string.IsNullOrWhiteSpace(world.CharacterName) &&
                !string.Equals(storedName, world.CharacterName, StringComparison.OrdinalIgnoreCase))
            {
                identityMismatch = true;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(storedLeague) &&
                !string.IsNullOrWhiteSpace(world.League) &&
                !string.Equals(storedLeague, world.League, StringComparison.OrdinalIgnoreCase))
            {
                identityMismatch = true;
                return false;
            }

            string areaId = ReadString(root, "startingAreaId")?.Trim() is { Length: > 0 } a
                ? a
                : SkipCampaignProtocol.DefaultStartingAreaId;
            int level = Math.Clamp(ReadInt32(root, "startingLevel", SkipCampaignProtocol.DefaultStartingLevel), 1, 100);
            bool grantBooks = ReadBool(root, "grantCampaignPassiveBooks", Settings.GrantCampaignPassiveBooks);
            bool grantAsc = ReadBool(root, "grantAscendancyTrials", Settings.GrantAscendancyTrials);
            long gold = Math.Clamp(ReadInt64(root, "startingGold", Settings.StartingGold), 0, 10_000_000);
            ushort refunds = (ushort)Math.Clamp(ReadInt32(root, "refundPoints", Settings.RefundPoints), 0, 255);
            DateTimeOffset createdUtc = DateTimeOffset.TryParse(
                ReadString(root, "createdUtc"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsedUtc)
                ? parsedUtc
                : DateTimeOffset.UtcNow;

            SkipCampaignSettings snapshot = Settings with
            {
                StartingAreaId = areaId,
                StartingLevel = level,
                GrantCampaignPassiveBooks = grantBooks,
                GrantAscendancyTrials = grantAsc,
                StartingGold = gold,
                RefundPoints = refunds,
            };

            grant = new SkipCampaignPendingGrant(
                CharacterId: world.CharacterId != Guid.Empty ? world.CharacterId : storedId,
                CharacterName: !string.IsNullOrWhiteSpace(world.CharacterName) ? world.CharacterName : storedName,
                Account: !string.IsNullOrWhiteSpace(world.Account) ? world.Account : storedAccount,
                League: !string.IsNullOrWhiteSpace(world.League) ? world.League : storedLeague,
                StartingAreaId: areaId,
                StartingLevel: level,
                SettingsSnapshot: snapshot,
                CreatedUtc: createdUtc);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<SkipCampaignFirstEnterResult> ApplyGrantAsync(
        ISkipCampaignPlayerWorld world,
        SkipCampaignPendingGrant pending,
        bool raiseLevelAndTravel,
        CancellationToken cancellationToken)
    {
        string lockKey = BuildCharacterLockKey(world.CharacterId, world.CharacterName);
        if (!_inProgress.TryAdd(lockKey, 1))
        {
            // Concurrent loser MUST NOT delete _pendingById or PendingCharacterDataKey; only the active owner removes them.
            return new SkipCampaignFirstEnterResult(
                Applied: false,
                AlreadyFinalized: IsPersistedFinalized(world),
                DenialReason: "Campaign skip is already in progress for this character.");
        }

        try
        {
            if (IsPersistedFinalized(world))
            {
                _pendingById.TryRemove(pending.CharacterId, out _);
                world.RemoveCharacterData(SkipCampaignProtocol.PendingCharacterDataKey);
                return new SkipCampaignFirstEnterResult(Applied: false, AlreadyFinalized: true);
            }

            SkipCampaignSettings cfg = pending.SettingsSnapshot;
            bool needsTravel = raiseLevelAndTravel &&
                !string.Equals(world.CurrentAreaId, pending.StartingAreaId, StringComparison.OrdinalIgnoreCase);

            // Stage 1: Progression (independently idempotent on retry)
            if (!world.CanApplyProgression(out string? eligibilityError))
            {
                return new SkipCampaignFirstEnterResult(
                    Applied: false,
                    AlreadyFinalized: false,
                    DenialReason: $"Campaign skip paused ({eligibilityError ?? "character unavailable"}); pending recovery retained.");
            }

            if (raiseLevelAndTravel && world.Level < pending.StartingLevel)
            {
                bool leveled = await world.SetLevelAsync(pending.StartingLevel, "skip-campaign", cancellationToken).ConfigureAwait(false);
                if (!leveled || world.Level < pending.StartingLevel)
                {
                    _log?.Invoke($"[skip-campaign] SetLevelAsync({pending.StartingLevel}) failed for '{world.CharacterName}' (actual level={world.Level}); retaining pending recovery.");
                    return new SkipCampaignFirstEnterResult(
                        Applied: false,
                        AlreadyFinalized: false,
                        DenialReason: $"Could not set character level to {pending.StartingLevel}; pending skip retained for retry.");
                }
            }

            List<string> questFlags = BuildQuestFlagList(cfg);
            int flagsApplied = 0;
            if (questFlags.Count > 0)
            {
                // Waypoint's passive budget is consumed at login. Its source marker survives normalization.
                bool imported = world.GetCharacterData("pob.source") is not null;
                flagsApplied = await world.GrantCampaignFlagsAsync(questFlags, imported, cancellationToken).ConfigureAwait(false);
            }

            List<int> leagueFlags = BuildLeagueQuestFlagList(cfg);
            if (leagueFlags.Count > 0)
            {
                await world.SetLeagueQuestFlagsAsync(leagueFlags, cancellationToken).ConfigureAwait(false);
            }

            IReadOnlyList<string> waypoints = cfg.CampaignWaypoints ?? SkipCampaignProtocol.DefaultCampaignWaypoints;
            int waypointsGranted = waypoints.Count > 0
                ? await world.GrantWaypointsAsync(waypoints, "skip-campaign", cancellationToken).ConfigureAwait(false)
                : 0;

            ushort desiredRefunds = Math.Max(world.RefundPoints, cfg.RefundPoints);
            ushort refundPoints = desiredRefunds != world.RefundPoints
                ? await world.SetRefundPointsAsync(desiredRefunds, cancellationToken).ConfigureAwait(false)
                : world.RefundPoints;

            int ascendancyBefore = world.AscendancyPointsEarned;
            int ascendancyDelta = 0;
            IReadOnlyList<string> awardKeys = cfg.AscendancyAwardKeys ?? SkipCampaignProtocol.DefaultAscendancyAwardKeys;
            if (cfg.GrantAscendancyTrials && awardKeys.Count > 0)
            {
                int ascendancyAfter = await world.AwardAscendancyAsync(awardKeys, cancellationToken).ConfigureAwait(false);
                ascendancyDelta = Math.Max(0, ascendancyAfter - ascendancyBefore);
            }

            // Stage 2: Gold credit with atomic per-character receipt (cannot double-grant on interruption/retry)
            long goldGranted = 0;
            uint totalGold = world.Gold;
            if (cfg.StartingGold > 0)
            {
                bool receiptConfirmed;
                (goldGranted, totalGold, receiptConfirmed) = await world.GrantGoldIdempotentlyAsync(
                    cfg.StartingGold,
                    world.CharacterId,
                    SkipCampaignProtocol.GoldReceiptCharacterDataKey,
                    "skip-campaign",
                    cancellationToken).ConfigureAwait(false);
                if (!receiptConfirmed)
                {
                    _log?.Invoke($"[skip-campaign] Gold credit receipt could not be confirmed for '{world.CharacterName}'; retaining pending recovery.");
                    return new SkipCampaignFirstEnterResult(
                        Applied: false,
                        AlreadyFinalized: false,
                        DenialReason: "Could not commit starting gold receipt; pending skip retained for retry.");
                }
            }

            // Stage 3: Finalize durable markers (record pending travel before finalizing so interrupted travel can retry safely)
            if (needsTravel)
            {
                world.ChangeCharacterData(SkipCampaignProtocol.PendingTravelCharacterDataKey, _ => pending.StartingAreaId);
            }

            world.ChangeCharacterData(SkipCampaignProtocol.FinalizedCharacterDataKey, _ => "1");
            world.RemoveCharacterData(SkipCampaignProtocol.PendingCharacterDataKey);
            _pendingById.TryRemove(pending.CharacterId, out _);

            string areaName = FormatAreaName(pending.StartingAreaId);
            var notice = new SkipCampaignAppliedNotice(
                CharacterName: world.CharacterName,
                League: string.IsNullOrWhiteSpace(world.League) ? pending.League : world.League,
                StartingAreaId: pending.StartingAreaId,
                StartingLevel: world.Level,
                WaypointsGranted: waypointsGranted,
                QuestFlagsApplied: flagsApplied,
                RefundPoints: refundPoints,
                AscendancyPointsEarned: ascendancyDelta,
                GoldGranted: goldGranted,
                TotalGold: totalGold,
                StartingAreaName: areaName,
                CharacterId: world.CharacterId == Guid.Empty ? null : world.CharacterId.ToString("D"));

            _log?.Invoke($"[skip-campaign] Applied progression for '{world.CharacterName}' (Lv.{world.Level}): {flagsApplied} quest flags, {waypointsGranted} waypoints, {refundPoints} refund pts, +{ascendancyDelta} ascendancy pts, +{goldGranted} gold (total {totalGold}).");

            // Stage 4: Travel (separately tracked; failed travel keeps PendingTravelCharacterDataKey for safe retry)
            bool travelInitiated = false;
            string? travelFailure = null;
            if (needsTravel)
            {
                travelInitiated = await world.TravelToAsync(pending.StartingAreaId, "skip-campaign", cancellationToken).ConfigureAwait(false);
                if (!travelInitiated)
                {
                    travelFailure = $"Could not travel to '{areaName}'. Run /skipcampaign apply again once ready to retry travel (progression and gold will not be granted again).";
                }
            }

            return new SkipCampaignFirstEnterResult(
                Applied: true,
                AlreadyFinalized: false,
                Notice: notice,
                TravelFailure: travelFailure,
                TravelInitiated: travelInitiated,
                TravelTargetAreaId: needsTravel ? pending.StartingAreaId : null);
        }
        finally
        {
            _inProgress.TryRemove(lockKey, out _);
        }
    }

    private SkipCampaignPendingGrant? ResolvePendingGrant(ISkipCampaignPlayerWorld world)
    {
        if (world.CharacterId != Guid.Empty &&
            _pendingById.TryGetValue(world.CharacterId, out SkipCampaignPendingGrant? pending))
        {
            if ((string.IsNullOrWhiteSpace(pending.CharacterName) ||
                 string.Equals(pending.CharacterName, world.CharacterName, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(pending.League) ||
                 string.Equals(pending.League, world.League, StringComparison.OrdinalIgnoreCase)))
            {
                return pending;
            }

            _pendingById.TryRemove(world.CharacterId, out _);
        }

        string? persisted = world.GetCharacterData(SkipCampaignProtocol.PendingCharacterDataKey);
        if (TryDecodePendingRecord(persisted, world, out SkipCampaignPendingGrant? decoded, out bool identityMismatch))
        {
            return decoded;
        }

        if (identityMismatch)
        {
            world.RemoveCharacterData(SkipCampaignProtocol.PendingCharacterDataKey);
        }

        return null;
    }

    private static List<string> BuildQuestFlagList(SkipCampaignSettings cfg)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var flags = new List<string>();

        void Add(string? flag)
        {
            if (!string.IsNullOrWhiteSpace(flag))
            {
                string trimmed = flag.Trim();
                if (seen.Add(trimmed))
                {
                    flags.Add(trimmed);
                }
            }
        }

        void AddRange(IEnumerable<string>? source)
        {
            if (source is null) return;
            foreach (string flag in source)
            {
                Add(flag);
            }
        }

        AddRange(cfg.KitavaPenaltyQuestFlags ?? SkipCampaignProtocol.DefaultKitavaPenaltyQuestFlags);
        if (cfg.GrantCampaignPassiveBooks)
        {
            AddRange(cfg.CampaignPassiveBookQuestFlags ?? SkipCampaignProtocol.DefaultCampaignPassiveBookQuestFlags);
            AddRange(cfg.CampaignRefundBookQuestFlags ?? SkipCampaignProtocol.DefaultCampaignRefundBookQuestFlags);
        }

        if (cfg.GrantAscendancyTrials)
        {
            AddRange(cfg.LabyrinthTrialQuestFlags ?? SkipCampaignProtocol.DefaultLabyrinthTrialQuestFlags);
            AddRange(SkipCampaignProtocol.DefaultLabyrinthTrackerQuestFlags);
            IReadOnlyList<string> awardKeys = cfg.AscendancyAwardKeys ?? SkipCampaignProtocol.DefaultAscendancyAwardKeys;
            foreach (string awardKey in awardKeys)
            {
                Add(SkipCampaignProtocol.LabyrinthCompletionFlagForAwardKey(awardKey));
            }
        }

        return flags;
    }

    private static List<int> BuildLeagueQuestFlagList(SkipCampaignSettings cfg)
    {
        var seen = new HashSet<int>();
        var flags = new List<int>();

        void Add(int flag)
        {
            if (flag > 0 && seen.Add(flag))
            {
                flags.Add(flag);
            }
        }

        Add(SkipCampaignProtocol.LillyHideoutLeagueQuestFlag);
        if (cfg.GrantAscendancyTrials)
        {
            foreach (int trialFlag in SkipCampaignProtocol.DefaultLabyrinthTrialLeagueQuestFlags)
            {
                Add(trialFlag);
            }
        }

        return flags;
    }

    private bool HasCompletedCampaignInLeague(string account, Guid characterId, string characterName, string league)
    {
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(league))
        {
            return false;
        }

        IReadOnlyList<SkipCampaignLeagueCharacterSnapshot> chars =
            _eligibilitySource.GetLeagueCharacters(account, league, includeDead: false);

        foreach (SkipCampaignLeagueCharacterSnapshot candidate in chars)
        {
            if ((characterId != Guid.Empty && candidate.Id == characterId) ||
                string.Equals(candidate.Name, characterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.Equals(candidate.League, league, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (candidate.HardcoreDead || candidate.PermanentlyDead)
            {
                continue;
            }

            if (IsCampaignCompleted(candidate))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCampaignCompleted(SkipCampaignLeagueCharacterSnapshot character)
    {
        int minLevel = Math.Max(1, Settings.CompletionMinLevel);
        if (character.Level >= minLevel)
        {
            return true;
        }

        return IsEndgameAreaId(character.LastTown) || IsEndgameAreaId(character.AreaId);
    }

    private static bool IsEndgameAreaId(string? areaId)
    {
        if (string.IsNullOrWhiteSpace(areaId))
        {
            return false;
        }

        string trimmed = areaId.Trim();
        return string.Equals(trimmed, SkipCampaignProtocol.DefaultStartingAreaId, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("MapWorlds", StringComparison.OrdinalIgnoreCase);
    }

    private void PruneStaleCachesIfNeeded()
    {
        if (_pendingById.Count >= CachePruneThreshold)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow - CacheEntryTtl;
            foreach (KeyValuePair<Guid, SkipCampaignPendingGrant> kv in _pendingById)
            {
                if (kv.Value.CreatedUtc < cutoff)
                {
                    _pendingById.TryRemove(kv.Key, out _);
                }
            }
        }

        if (_deniedById.Count >= CachePruneThreshold)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow - CacheEntryTtl;
            foreach (KeyValuePair<Guid, DeniedEntry> kv in _deniedById)
            {
                if (kv.Value.CreatedUtc < cutoff)
                {
                    _deniedById.TryRemove(kv.Key, out _);
                }
            }
        }
    }

    private string FormatAreaName(string areaId)
    {
        if (_resolveAreaDisplayName is not null)
        {
            string resolved = _resolveAreaDisplayName(areaId);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return SkipCampaignProtocol.FormatAreaDisplayName(areaId);
    }

    private static string ResolveStartingArea(SkipCampaignSettings settings) =>
        string.IsNullOrWhiteSpace(settings.StartingAreaId)
            ? SkipCampaignProtocol.DefaultStartingAreaId
            : settings.StartingAreaId.Trim();

    public static bool IsPersistedFinalized(ISkipCampaignPlayerWorld world) =>
        string.Equals(world.GetCharacterData(SkipCampaignProtocol.FinalizedCharacterDataKey), "1", StringComparison.Ordinal);

    public static string? GetPendingTravelArea(ISkipCampaignPlayerWorld world)
    {
        string? raw = world.GetCharacterData(SkipCampaignProtocol.PendingTravelCharacterDataKey);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static string BuildCharacterLockKey(Guid characterId, string characterName) =>
        characterId != Guid.Empty
            ? characterId.ToString("N")
            : characterName.Trim();

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static int ReadInt32(JsonElement obj, string name, int defaultValue) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int value)
            ? value
            : defaultValue;

    private static long ReadInt64(JsonElement obj, string name, long defaultValue) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long value)
            ? value
            : defaultValue;

    private static bool ReadBool(JsonElement obj, string name, bool defaultValue) =>
        obj.TryGetProperty(name, out JsonElement el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean()
            : defaultValue;
}
