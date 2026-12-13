using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using Microsoft.Data.Sqlite;

namespace Necropolis;

public sealed record LockerCoffinEntry(
    long Id,
    Item Item,
    NecropolisCoffinData Data,
    string CreatedAt);

public sealed record RewardTrayEntry(
    long Id,
    Item Item,
    string CreatedAt);

public sealed record MorgueCraftOutcome(
    bool Success,
    string? Error,
    NecropolisCraftResult? Result,
    IReadOnlyList<RewardTrayEntry> TrayItems);

public sealed record MorgueOwner(
    string AccountKey,
    string AccountLabel,
    string League,
    string DbPath);

/// <summary>
/// Persistent Morgue service backed by isolated per-(Account, League) SQLite databases under
/// <c>data/mods/necropolis/</c>:
/// <list type="bullet">
/// <item><c>necropolis_coffin_locker</c> — persistent coffin storage synced with <c>NecropolisStorage1</c> (row 85).</item>
/// <item><c>necropolis_morgue_slots</c> — 64-slot (8x8) graveyard layout (<c>NecropolisGraveyardGraph</c>).</item>
/// <item><c>necropolis_reward_tray</c> — persistent output buffer for crafted items (including Split / Mirrored / Copy).</item>
/// <item><c>necropolis_auto_delete_filter</c> — per-account, per-league auto-delete filter rules.</item>
/// </list>
/// </summary>
public sealed class NecropolisMorgueService
{
    public const int MaxBatchLockerIds = 2000;
    public const int MaxFilterRules = 64;
    public const int MaxFilterRuleLength = 80;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    readonly string _dataRoot;
    readonly Action<NecropolisSettings>? _saveToWaypoint;
    readonly ConcurrentDictionary<string, Lock> _dbLocks = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _ensuredDbs = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<(string Account, string League), (bool Enabled, List<string> Rules, int MinItemLevel)> _autoDeleteCache = new();
    volatile NecropolisSettings _settings;

    public NecropolisMorgueService(
        NecropolisSettings? initialSettings = null,
        Action<NecropolisSettings>? saveToWaypoint = null,
        string? dataRootOverride = null)
    {
        _settings = NecropolisSettings.Clamp(initialSettings ?? new NecropolisSettings());
        _saveToWaypoint = saveToWaypoint;
        _dataRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(dataRootOverride)
            ? Path.Combine("data", "mods", "necropolis")
            : dataRootOverride);
    }

    public string DataRoot => _dataRoot;

    internal static byte[] GetAccessibleInventoryRows(Player player) =>
        global::Game.ExpandedInventoryGranted(player)
            ? [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory]
            : [PlayerInventories.MainInventory];

    internal static byte? TryFindFitInventoryRow(PlayerInventories inv, bool expanded, Item item) =>
        inv.Fits(PlayerInventories.MainInventory, item, global::Game.ShapeOf)
            ? PlayerInventories.MainInventory
            : (expanded && inv.Fits(PlayerInventories.ExpandedInventory, item, global::Game.ShapeOf)
                ? PlayerInventories.ExpandedInventory
                : null);

    internal static async Task AddStackedToInventoryAsync(
        PlayerInventories inv,
        IPlayer modPlayer,
        byte row,
        Item item,
        string logContext)
    {
        var placed = inv.AddStacked(row, item, global::Game.ShapeOf);
        var removed = placed.Changed.Select(i => i.Id).ToList();
        var added = placed.Changed.Concat(placed.Added).ToList();
        await modPlayer.Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), removed, added),
            logContext);
    }

    /// <summary>
    /// Resolves and verifies the authenticated account + league owner of <paramref name="player"/>.
    /// Rejects closed/leaving connections, bots (<c>!player.HasClient</c>), missing account identity,
    /// or character records that do not match the session account in <see cref="Saves"/>.
    /// </summary>
    public bool TryResolveOwner(Player? player, out MorgueOwner owner)
    {
        owner = default!;
        if (player is null || player.Closed || player.LeavingArea || !player.HasClient)
            return false;

        string? sessionAccount = player.Character.Account;
        if (string.IsNullOrWhiteSpace(sessionAccount))
            return false;

        string accountKey;
        string accountLabel;
        string league;

        if (Saves.IsOpen)
        {
            if (player.Character.Id is not { } charId || charId == Guid.Empty)
                return false;

            var store = new SqliteAccountStore(Saves.Db);
            var charRecord = store.GetCharacter(charId);
            if (charRecord is null || charRecord.HardcoreDeath is { PermanentlyDead: true })
                return false;

            var accountRecord = store.GetAccount(charRecord.AccountId);
            if (accountRecord is null)
                return false;

            if (!string.Equals(accountRecord.Name, sessionAccount.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(player.Character.Name) &&
                !string.Equals(charRecord.Name, player.Character.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            accountKey = charRecord.AccountId.ToString("N");
            accountLabel = accountRecord.Name;
            league = !string.IsNullOrWhiteSpace(charRecord.League)
                ? charRecord.League.Trim()
                : (!string.IsNullOrWhiteSpace(player.Character.League) ? player.Character.League.Trim() : LeagueCatalog.Standard);
        }
        else
        {
            accountLabel = sessionAccount.Trim();
            accountKey = accountLabel.ToLowerInvariant();
            league = !string.IsNullOrWhiteSpace(player.Character.League)
                ? player.Character.League.Trim()
                : LeagueCatalog.Standard;
        }

        string dbPath = BuildOwnerDbPath(_dataRoot, accountKey, accountLabel, league);
        owner = new MorgueOwner(accountKey, accountLabel, league, dbPath);
        return true;
    }

    public static string GetConnectionKey(Player player)
    {
        if (player.Character.Id is { } guid && guid != Guid.Empty)
            return guid.ToString("N");
        string acct = player.Character.Account?.Trim() ?? "";
        string league = player.Character.League?.Trim() ?? LeagueCatalog.Standard;
        return $"{acct}:{league}:{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(player)}";
    }

    internal static string BuildOwnerDbPath(string dataRoot, string accountKey, string accountLabel, string league)
    {
        string baseDir = Path.GetFullPath(dataRoot);
        string baseDirWithSep = baseDir.EndsWith(Path.DirectorySeparatorChar)
            ? baseDir
            : baseDir + Path.DirectorySeparatorChar;

        string accSegment = $"{SanitizePrefix(accountLabel, "account")}_{ShortHash(accountKey)}";
        string leagueSegment = $"{SanitizePrefix(league, "standard")}_{ShortHash(league)}";
        string fullPath = Path.GetFullPath(Path.Combine(baseDir, accSegment, $"{leagueSegment}.db"));

        if (!fullPath.StartsWith(baseDirWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved Morgue storage path escapes data/mods/necropolis.");

        return fullPath;
    }

    static string SanitizePrefix(string raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        Span<char> buf = stackalloc char[Math.Min(raw.Length, 32)];
        int len = 0;
        foreach (char ch in raw.Trim())
        {
            if (len >= buf.Length)
                break;
            buf[len++] = char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'
                ? char.ToLowerInvariant(ch)
                : '_';
        }

        string clean = len > 0 ? new string(buf[..len]).Trim('_', '-') : fallback;
        if (string.IsNullOrEmpty(clean))
            clean = fallback;

        if (clean is "con" or "prn" or "aux" or "nul" ||
            (clean.Length == 4 &&
             (clean.StartsWith("com", StringComparison.Ordinal) || clean.StartsWith("lpt", StringComparison.Ordinal)) &&
             char.IsAsciiDigit(clean[3])))
        {
            clean = "_" + clean;
        }

        return clean;
    }

    static string ShortHash(string canonical)
    {
        string normalized = canonical.Trim().ToLowerInvariant();
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(digest)[..10];
    }

    Lock GetDbLock(MorgueOwner owner) =>
        _dbLocks.GetOrAdd(owner.DbPath, static _ => new Lock());

    SqliteConnection OpenConnectionLocked(MorgueOwner owner)
    {
        string? dir = Path.GetDirectoryName(owner.DbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = owner.DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        conn.Open();
        try
        {
            using var pragma = conn.CreateCommand();
            pragma.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=FULL;
                PRAGMA busy_timeout=5000;
                """;
            pragma.ExecuteNonQuery();
            EnsureSchemaLocked(conn, owner.DbPath);
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    void EnsureSchemaLocked(SqliteConnection conn, string dbPath)
    {
        if (_ensuredDbs.ContainsKey(dbPath))
            return;

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS "necropolis_morgue_slots" (
                "slot_id" INTEGER PRIMARY KEY CHECK ("slot_id" >= 0 AND "slot_id" < 64),
                "item_json" TEXT NOT NULL,
                "updated_at" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS "necropolis_reward_tray" (
                "id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "item_json" TEXT NOT NULL,
                "created_at" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS "necropolis_coffin_locker" (
                "id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "coffin_json" TEXT NOT NULL,
                "corpse_level" INTEGER NOT NULL,
                "mod_id" TEXT NOT NULL,
                "corpse_type" TEXT NOT NULL,
                "created_at" TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS "necropolis_auto_delete_filter" (
                "id" INTEGER PRIMARY KEY CHECK ("id" = 1),
                "enabled" INTEGER NOT NULL DEFAULT 0,
                "rules_json" TEXT NOT NULL DEFAULT '[]',
                "min_item_level" INTEGER NOT NULL DEFAULT 0,
                "updated_at" TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
        _ensuredDbs[dbPath] = 0;
    }

    public static string SerializeItem(Item item) => JsonSerializer.Serialize(item, JsonOptions);

    public static Item? DeserializeItem(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        return JsonSerializer.Deserialize<Item>(json, JsonOptions);
    }

    // -------------------------------------------------------------------------
    // Settings (Waypoint + Memory; never written to world.db)
    // -------------------------------------------------------------------------

    public double GetAutoCollectRadius() => _settings.auto_collect_radius;

    public double GetAdjacencyEffectMultiplier() => _settings.adjacency_effect_multiplier;

    public bool GetShowHideoutWidget() => _settings.show_hideout_widget;

    public float GetToastDurationSec() => (float)_settings.toast_duration_sec;

    public void SetToastDurationSec(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0f || seconds > 10f)
            return;

        var next = NecropolisSettings.Clamp(_settings with { toast_duration_sec = seconds });
        if (next == _settings)
            return;
        _settings = next;
        _saveToWaypoint?.Invoke(next);
    }

    public bool GetAutoLootEnabled() => _settings.auto_collect_coffins;

    public void SetAutoLootEnabled(bool enabled)
    {
        var next = NecropolisSettings.Clamp(_settings with { auto_collect_coffins = enabled });
        if (next == _settings)
            return;
        _settings = next;
        _saveToWaypoint?.Invoke(next);
    }

    public (bool Enabled, IReadOnlyList<string> Rules, int MinItemLevel) GetAutoDeleteFilter(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return (false, [], 0);

        var cacheKey = (owner.AccountKey, owner.League);
        if (_autoDeleteCache.TryGetValue(cacheKey, out var cached))
            return (cached.Enabled, cached.Rules, cached.MinItemLevel);

        bool enabled = false;
        int minItemLevel = 0;
        List<string> rules = [];
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT enabled, rules_json, min_item_level
                FROM necropolis_auto_delete_filter
                WHERE id = 1
                LIMIT 1
                """;
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                enabled = reader.GetInt32(0) != 0;
                string json = reader.GetString(1);
                minItemLevel = Math.Clamp(reader.GetInt32(2), 0, 100);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try { rules = JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? []; }
                    catch (JsonException) { rules = []; }
                }
            }
        }

        var normalized = NormalizeFilterRules(rules);
        _autoDeleteCache[cacheKey] = (enabled, normalized, minItemLevel);
        return (enabled, normalized, minItemLevel);
    }

    public void SetAutoDeleteFilter(Player player, bool enabled, IReadOnlyList<string>? rules, int minItemLevel = 0)
    {
        if (!TryResolveOwner(player, out var owner))
            return;

        int clampedMinIlvl = Math.Clamp(minItemLevel, 0, 100);
        var normalized = NormalizeFilterRules(rules);
        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        string now = DateTimeOffset.UtcNow.ToString("O");

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO necropolis_auto_delete_filter (id, enabled, rules_json, min_item_level, updated_at)
                VALUES (1, $en, $json, $minIlvl, $now)
                ON CONFLICT(id) DO UPDATE SET
                    enabled = excluded.enabled,
                    rules_json = excluded.rules_json,
                    min_item_level = excluded.min_item_level,
                    updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$minIlvl", clampedMinIlvl);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
        }

        _autoDeleteCache[(owner.AccountKey, owner.League)] = (enabled, normalized, clampedMinIlvl);
    }

    static List<string> NormalizeFilterRules(IReadOnlyList<string>? rules)
    {
        if (rules is null || rules.Count == 0)
            return [];

        return rules
            .Where(r => !string.IsNullOrWhiteSpace(r) && r.Length <= MaxFilterRuleLength && !HasControlChars(r))
            .Select(NecropolisCoffinFilter.NormalizeRule)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxFilterRules)
            .ToList();
    }

    static bool HasControlChars(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
                return true;
        }
        return false;
    }

    // -------------------------------------------------------------------------
    // Coffin Locker (necropolis_coffin_locker + NecropolisStorage1 row 85 sync)
    // -------------------------------------------------------------------------

    public async Task<int> DeleteCoffinsBatchAsync(Player player, IReadOnlyList<long> lockerIds)
    {
        if (lockerIds.Count == 0 || !TryResolveOwner(player, out var owner))
            return 0;

        var distinctIds = lockerIds.Where(id => id > 0).Distinct().Take(MaxBatchLockerIds).ToList();
        if (distinctIds.Count == 0)
            return 0;

        int deleted = 0;
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM necropolis_coffin_locker WHERE id = $id";
            var pId = cmd.Parameters.Add("$id", SqliteType.Integer);

            foreach (long id in distinctIds)
            {
                pId.Value = id;
                deleted += cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        if (deleted > 0)
            await SyncNativeLockerInventoryAsync(player);

        return deleted;
    }

    public async Task<int> DeleteCoffinsByFilterAsync(
        Player player,
        IReadOnlyList<string> rules,
        Func<NecropolisCoffinData, string> formatModText)
    {
        var normalizedRules = NormalizeFilterRules(rules);
        if (normalizedRules.Count == 0 || !TryResolveOwner(player, out _))
            return 0;

        var coffins = GetLockerCoffins(player);
        var matchingIds = new List<long>();
        foreach (var entry in coffins)
        {
            string modText = formatModText(entry.Data);
            if (NecropolisCoffinFilter.MatchesAnyRule(entry.Data.CraftingModId, modText, normalizedRules))
                matchingIds.Add(entry.Id);
        }

        if (matchingIds.Count == 0)
            return 0;

        return await DeleteCoffinsBatchAsync(player, matchingIds);
    }

    public List<LockerCoffinEntry> GetLockerCoffins(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return [];

        var list = new List<LockerCoffinEntry>();
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, coffin_json, created_at
                FROM necropolis_coffin_locker
                ORDER BY id ASC
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string json = reader.GetString(1);
                string createdAt = reader.GetString(2);
                var item = DeserializeItem(json);
                if (item is not null && NecropolisCoffin.TryRead(item, out var data) && data is not null)
                    list.Add(new LockerCoffinEntry(id, item, data, createdAt));
            }
        }
        return list;
    }

    public long AddCoffinToLocker(Player player, Item coffin, NecropolisCoffinData data)
    {
        if (!TryResolveOwner(player, out var owner))
            return 0;

        string json = SerializeItem(coffin);
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO necropolis_coffin_locker
                    (coffin_json, corpse_level, mod_id, corpse_type, created_at)
                VALUES
                    ($json, $lvl, $mod, $type, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$lvl", data.CorpseLevel);
            cmd.Parameters.AddWithValue("$mod", data.CraftingModId);
            cmd.Parameters.AddWithValue("$type", data.CorpseType);
            cmd.Parameters.AddWithValue("$now", now);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public void AddCoffinsToLockerBatch(Player player, IReadOnlyList<(Item Coffin, NecropolisCoffinData Data)> items)
    {
        if (items.Count == 0 || !TryResolveOwner(player, out var owner))
            return;

        if (items.Count == 1)
        {
            AddCoffinToLocker(player, items[0].Coffin, items[0].Data);
            return;
        }

        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO necropolis_coffin_locker
                    (coffin_json, corpse_level, mod_id, corpse_type, created_at)
                VALUES
                    ($json, $lvl, $mod, $type, $now)
                """;
            var pJson = cmd.Parameters.Add("$json", SqliteType.Text);
            var pLvl = cmd.Parameters.Add("$lvl", SqliteType.Integer);
            var pMod = cmd.Parameters.Add("$mod", SqliteType.Text);
            var pType = cmd.Parameters.Add("$type", SqliteType.Text);
            var pNow = cmd.Parameters.Add("$now", SqliteType.Text);
            pNow.Value = now;

            foreach (var (coffin, data) in items)
            {
                pJson.Value = SerializeItem(coffin);
                pLvl.Value = data.CorpseLevel;
                pMod.Value = data.CraftingModId;
                pType.Value = data.CorpseType;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    LockerCoffinEntry? PopLockerCoffin(MorgueOwner owner, long? lockerId)
    {
        if (lockerId is <= 0)
            return null;

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var sel = conn.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = lockerId is long
                ? """
                  SELECT id, coffin_json, created_at
                  FROM necropolis_coffin_locker
                  WHERE id = $id
                  LIMIT 1
                  """
                : """
                  SELECT id, coffin_json, created_at
                  FROM necropolis_coffin_locker
                  ORDER BY id ASC
                  LIMIT 1
                  """;
            if (lockerId is long idVal)
                sel.Parameters.AddWithValue("$id", idVal);

            LockerCoffinEntry? entry = null;
            using (var reader = sel.ExecuteReader())
            {
                if (reader.Read())
                {
                    long id = reader.GetInt64(0);
                    string json = reader.GetString(1);
                    string created = reader.GetString(2);
                    var item = DeserializeItem(json);
                    if (item is not null && NecropolisCoffin.TryRead(item, out var data) && data is not null)
                        entry = new LockerCoffinEntry(id, item, data, created);
                }
            }

            if (entry is null)
                return null;

            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM necropolis_coffin_locker WHERE id = $id";
            del.Parameters.AddWithValue("$id", entry.Id);
            if (del.ExecuteNonQuery() == 0)
                return null;
            tx.Commit();
            return entry;
        }
    }

    public async Task<int> CollectCoffinsFromInventoryAsync(Player player) =>
        (await CollectCoffinsWithDetailsAsync(player)).Count;

    public async Task<List<NecropolisCoffinData>> CollectCoffinsWithDetailsAsync(
        Player player,
        Func<NecropolisCoffinData, bool>? shouldAutoDelete = null,
        List<NecropolisCoffinData>? deletedOut = null)
    {
        if (!TryResolveOwner(player, out _))
            return [];

        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        byte[] rows = GetAccessibleInventoryRows(player);

        var collected = new List<NecropolisCoffinData>();
        foreach (byte row in rows)
        {
            var toMove = new List<(uint ItemId, Item Item, NecropolisCoffinData Data)>();
            foreach (var entry in inv.Items(row))
            {
                if (NecropolisCoffin.TryRead(entry.Item, out var data) && data is not null)
                    toMove.Add((entry.Id, entry.Item, data));
            }
            if (toMove.Count == 0)
                continue;

            var removedIds = new List<uint>(toMove.Count);
            var batchItems = new List<(Item Coffin, NecropolisCoffinData Data)>(toMove.Count);
            foreach (var (itemId, item, data) in toMove)
            {
                if (inv.Remove(row, itemId) is not null)
                {
                    removedIds.Add(itemId);
                    if (shouldAutoDelete is not null && shouldAutoDelete(data))
                    {
                        deletedOut?.Add(data);
                    }
                    else
                    {
                        batchItems.Add((item, data));
                        collected.Add(data);
                    }
                }
            }

            if (batchItems.Count > 0)
                AddCoffinsToLockerBatch(player, batchItems);

            if (removedIds.Count > 0)
            {
                await modPlayer.Send(
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), removedIds, []),
                    $"0x00bf collect {removedIds.Count} coffins to Necropolis Locker");
            }
        }

        if (collected.Count > 0)
            await SyncNativeLockerInventoryAsync(player);

        return collected;
    }

    public async Task<(int Moved, bool InventoryFull)> WithdrawMultipleCoffinsToInventoryAsync(Player player, IReadOnlyList<long> lockerIds)
    {
        if (lockerIds.Count == 0 || !TryResolveOwner(player, out var owner))
            return (0, false);

        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        bool expanded = global::Game.ExpandedInventoryGranted(player);

        var distinctIds = lockerIds.Where(id => id > 0).Distinct().Take(MaxBatchLockerIds).ToList();
        if (distinctIds.Count == 0)
            return (0, false);

        var coffinsById = GetLockerCoffins(player).ToDictionary(c => c.Id);
        var toDelete = new List<long>(distinctIds.Count);
        var addedByRow = new Dictionary<byte, (List<uint> Removed, List<InventoryItem> Added)>();
        bool full = false;

        foreach (long id in distinctIds)
        {
            if (!coffinsById.TryGetValue(id, out var target))
                continue;

            byte? destRow = TryFindFitInventoryRow(inv, expanded, target.Item);
            if (destRow is not byte row)
            {
                full = true;
                break;
            }

            // Delete from DB atomically first so concurrent withdraws cannot duplicate the coffin.
            bool removedFromDb;
            lock (GetDbLock(owner))
            {
                using var conn = OpenConnectionLocked(owner);
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM necropolis_coffin_locker WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                removedFromDb = del.ExecuteNonQuery() > 0;
            }
            if (!removedFromDb)
                continue;

            coffinsById.Remove(id);
            toDelete.Add(id);

            var placed = inv.AddStacked(row, target.Item, global::Game.ShapeOf);
            if (!addedByRow.TryGetValue(row, out var list))
            {
                list = ([], []);
                addedByRow[row] = list;
            }
            foreach (var ch in placed.Changed)
            {
                list.Removed.Add(ch.Id);
                list.Added.Add(ch);
            }
            list.Added.AddRange(placed.Added);
        }

        if (toDelete.Count > 0)
        {
            foreach (var (row, (removed, added)) in addedByRow)
            {
                await modPlayer.Send(
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), removed, added),
                    $"0x00bf withdraw {toDelete.Count} coffins from Necropolis Locker");
            }

            await SyncNativeLockerInventoryAsync(player);
        }

        return (toDelete.Count, full);
    }

    public async Task<(int Moved, bool InventoryFull)> WithdrawCoffinsToInventoryAsync(Player player, long? lockerId)
    {
        if (lockerId is <= 0 || !TryResolveOwner(player, out var owner))
            return (0, false);

        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        bool expanded = global::Game.ExpandedInventoryGranted(player);

        int moved = 0;
        bool full = false;
        while (true)
        {
            var coffins = GetLockerCoffins(player);
            var target = lockerId is long id
                ? coffins.FirstOrDefault(c => c.Id == id)
                : coffins.FirstOrDefault();
            if (target is null)
                break;

            byte? destRow = TryFindFitInventoryRow(inv, expanded, target.Item);
            if (destRow is not byte row)
            {
                full = true;
                break;
            }

            var popped = PopLockerCoffin(owner, target.Id);
            if (popped is null)
                break;

            await AddStackedToInventoryAsync(inv, modPlayer, row, popped.Item, $"0x00bf withdraw coffin {popped.Id} from Necropolis Locker");
            moved++;

            if (lockerId is not null)
                break;
        }

        if (moved > 0)
            await SyncNativeLockerInventoryAsync(player);

        return (moved, full);
    }

    /// <summary>
    /// Mirrors up to 15 coffins from <c>necropolis_coffin_locker</c> into <c>NecropolisStorage1</c> (row 85, 6x5)
    /// so the native <c>0x7b</c> kind <c>0x51</c> locker window renders them with native tooltips.
    /// </summary>
    public async Task SyncNativeLockerInventoryAsync(Player player)
    {
        if (!TryResolveOwner(player, out _))
            return;

        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        const byte lockerRow = LeagueLockers.NecropolisRow;

        var existingIds = inv.Items(lockerRow).Select(i => i.Id).ToList();
        foreach (uint id in existingIds)
            inv.Remove(lockerRow, id);

        var coffins = GetLockerCoffins(player);
        var added = new List<InventoryItem>();
        foreach (var entry in coffins)
        {
            if (!inv.Fits(lockerRow, entry.Item, global::Game.ShapeOf))
                break;
            var placed = inv.AddStacked(lockerRow, entry.Item, global::Game.ShapeOf);
            added.AddRange(placed.Added);
        }

        if (existingIds.Count > 0 || added.Count > 0)
        {
            await modPlayer.Send(
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(lockerRow), inv.NextRevision(lockerRow), existingIds, added),
                $"0x00bf sync NecropolisStorage1 ({added.Count} coffins)");
        }
    }

    // -------------------------------------------------------------------------
    // 64-Graveyard Layout (necropolis_morgue_slots, isolated per Account + League)
    // -------------------------------------------------------------------------

    public Dictionary<int, (NecropolisCoffinData Data, Item Item)> GetGraves(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return new Dictionary<int, (NecropolisCoffinData, Item)>();

        var result = new Dictionary<int, (NecropolisCoffinData, Item)>();
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT slot_id, item_json FROM necropolis_morgue_slots ORDER BY slot_id ASC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                int slotId = reader.GetInt32(0);
                string json = reader.GetString(1);
                if ((uint)slotId >= NecropolisGraveyardGraph.GraveCount)
                    continue;
                var item = DeserializeItem(json);
                if (item is not null && NecropolisCoffin.TryRead(item, out var data) && data is not null)
                    result[slotId] = (data, item);
            }
        }
        return result;
    }

    void SaveGraveSlot(MorgueOwner owner, int slotId, Item item)
    {
        if (slotId is < 0 or >= NecropolisGraveyardGraph.GraveCount)
            throw new ArgumentOutOfRangeException(nameof(slotId));

        string json = SerializeItem(item);
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO necropolis_morgue_slots (slot_id, item_json, updated_at)
                VALUES ($slot, $json, $now)
                ON CONFLICT(slot_id) DO UPDATE SET
                    item_json = excluded.item_json,
                    updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$slot", slotId);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
        }
    }

    Item? DeleteGraveSlot(MorgueOwner owner, int slotId)
    {
        if (slotId is < 0 or >= NecropolisGraveyardGraph.GraveCount)
            return null;

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var sel = conn.CreateCommand();
            sel.Transaction = tx;
            sel.CommandText = "SELECT item_json FROM necropolis_morgue_slots WHERE slot_id = $slot";
            sel.Parameters.AddWithValue("$slot", slotId);
            string? json = sel.ExecuteScalar() as string;
            if (json is null)
                return null;

            using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM necropolis_morgue_slots WHERE slot_id = $slot";
            del.Parameters.AddWithValue("$slot", slotId);
            if (del.ExecuteNonQuery() == 0)
                return null;
            tx.Commit();
            return DeserializeItem(json);
        }
    }

    public async Task<(bool Ok, string Message)> BuryCoffinAsync(Player player, int slotId, long? lockerId = null)
    {
        if (!TryResolveOwner(player, out var owner))
            return (false, "Unable to verify account ownership for Morgue.");

        if ((uint)slotId >= NecropolisGraveyardGraph.GraveCount)
            return (false, $"Invalid grave slot {slotId}. Valid slots are 0..{NecropolisGraveyardGraph.GraveCount - 1}.");
        var node = NecropolisGraveyardGraph.GetNode(slotId);

        if (lockerId is <= 0)
            return (false, $"Invalid coffin id {lockerId}.");

        var graves = GetGraves(player);
        if (graves.ContainsKey(slotId))
            return (false, $"Grave slot #{slotId} ({node.X},{node.Y}) is already occupied.");

        // 1. Try locker first (explicit lockerId or first available).
        var fromLocker = PopLockerCoffin(owner, lockerId);
        if (fromLocker is not null)
        {
            SaveGraveSlot(owner, slotId, fromLocker.Item);
            await SyncNativeLockerInventoryAsync(player);
            return (true, $"Buried Lv.{fromLocker.Data.CorpseLevel} {fromLocker.Data.CorpseType} ({fromLocker.Data.CraftingModId}) in slot #{slotId} ({node.X},{node.Y}).");
        }

        if (lockerId is not null)
            return (false, $"Coffin #{lockerId} was not found in your Necropolis Locker.");

        // 2. Fallback: take the first Filled Coffin from MainInventory / ExpandedInventory.
        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        byte[] rows = GetAccessibleInventoryRows(player);

        foreach (byte row in rows)
        {
            foreach (var entry in inv.Items(row))
            {
                if (NecropolisCoffin.TryRead(entry.Item, out var data) && data is not null)
                {
                    if (inv.Remove(row, entry.Id) is not null)
                    {
                        SaveGraveSlot(owner, slotId, entry.Item);
                        await modPlayer.Send(
                            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [entry.Id], []),
                            $"0x00bf bury coffin in grave #{slotId}");
                        return (true, $"Buried Lv.{data.CorpseLevel} {data.CorpseType} ({data.CraftingModId}) in slot #{slotId} ({node.X},{node.Y}).");
                    }
                }
            }
        }

        return (false, "No Filled Coffins found in your Locker or Inventory.");
    }

    public async Task<int> AutoBuryAsync(Player player, int maxCount = 64)
    {
        if (!TryResolveOwner(player, out _))
            return 0;

        int boundedCount = Math.Clamp(maxCount, 1, NecropolisGraveyardGraph.GraveCount);
        await CollectCoffinsFromInventoryAsync(player);
        var graves = GetGraves(player);
        var emptyNodes = NecropolisGraveyardGraph.Nodes
            .Where(n => !graves.ContainsKey(n.SlotId))
            .OrderByDescending(n => n.AdjacentSlotIds.Count)
            .ThenBy(n => Math.Abs(n.X - 6) + Math.Abs(n.Y - 3))
            .ToList();

        int buried = 0;
        foreach (var node in emptyNodes)
        {
            if (buried >= boundedCount)
                break;
            var (ok, _) = await BuryCoffinAsync(player, node.SlotId, null);
            if (!ok)
                break;
            buried++;
        }
        return buried;
    }

    public async Task<(bool Ok, string Message)> UnburyCoffinAsync(Player player, int slotId)
    {
        if (!TryResolveOwner(player, out var owner))
            return (false, "Unable to verify account ownership for Morgue.");

        if ((uint)slotId >= NecropolisGraveyardGraph.GraveCount)
            return (false, $"Invalid grave slot {slotId}.");

        var item = DeleteGraveSlot(owner, slotId);
        if (item is null)
            return (false, $"Grave slot #{slotId} is empty.");

        if (NecropolisCoffin.TryRead(item, out var data) && data is not null)
        {
            AddCoffinToLocker(player, item, data);
            await SyncNativeLockerInventoryAsync(player);
            return (true, $"Returned Lv.{data.CorpseLevel} {data.CorpseType} ({data.CraftingModId}) from slot #{slotId} to Locker.");
        }

        return (true, $"Cleared slot #{slotId}.");
    }

    public async Task<int> ClearAllGravesAsync(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return 0;

        var graves = GetGraves(player);
        if (graves.Count == 0)
            return 0;

        string now = DateTimeOffset.UtcNow.ToString("O");
        int returned = 0;

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM necropolis_morgue_slots";
                delCmd.ExecuteNonQuery();
            }

            using (var insCmd = conn.CreateCommand())
            {
                insCmd.Transaction = tx;
                insCmd.CommandText = """
                    INSERT INTO necropolis_coffin_locker
                        (coffin_json, corpse_level, mod_id, corpse_type, created_at)
                    VALUES
                        ($json, $lvl, $mod, $type, $now)
                    """;
                var pJson = insCmd.Parameters.Add("$json", SqliteType.Text);
                var pLvl = insCmd.Parameters.Add("$lvl", SqliteType.Integer);
                var pMod = insCmd.Parameters.Add("$mod", SqliteType.Text);
                var pType = insCmd.Parameters.Add("$type", SqliteType.Text);
                var pNow = insCmd.Parameters.Add("$now", SqliteType.Text);
                pNow.Value = now;

                foreach (var (_, (data, item)) in graves.OrderBy(kv => kv.Key))
                {
                    pJson.Value = SerializeItem(item);
                    pLvl.Value = data.CorpseLevel;
                    pMod.Value = data.CraftingModId;
                    pType.Value = data.CorpseType;
                    insCmd.ExecuteNonQuery();
                    returned++;
                }
            }

            tx.Commit();
        }

        if (returned > 0)
            await SyncNativeLockerInventoryAsync(player);

        return returned;
    }

    public (CraftSummary? Summary, IReadOnlyList<BasePreviewEntry> TopBases) ComputePreview(
        Player player,
        string? overrideArchetype = null)
    {
        if (!TryResolveOwner(player, out _))
            return (null, []);

        var graves = GetGraves(player);
        if (graves.Count == 0)
            return (null, []);

        var dataMap = graves.ToDictionary(kv => kv.Key, kv => kv.Value.Data);
        var catalog = NecropolisCatalog.Current;
        var itemCatalog = global::Game.ItemsFor(player);
        var summary = NecropolisCraftingEngine.ComputeSummary(
            dataMap, catalog, overrideArchetype, _settings.adjacency_effect_multiplier);
        var topBases = NecropolisCraftingEngine.PreviewTopBases(summary, catalog, itemCatalog, 5);
        return (summary, topBases);
    }

    // -------------------------------------------------------------------------
    // Craft Execution & Reward Tray (necropolis_reward_tray, isolated per Account + League)
    // -------------------------------------------------------------------------

    public List<RewardTrayEntry> GetRewardTray(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return [];

        var list = new List<RewardTrayEntry>();
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, item_json, created_at FROM necropolis_reward_tray ORDER BY id ASC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string json = reader.GetString(1);
                string created = reader.GetString(2);
                var item = DeserializeItem(json);
                if (item is not null)
                    list.Add(new RewardTrayEntry(id, item, created));
            }
        }
        return list;
    }

    public MorgueCraftOutcome ExecuteMorgueCraft(Player player, string? overrideArchetype = null)
    {
        if (!TryResolveOwner(player, out var owner))
            return new MorgueCraftOutcome(false, "Unable to verify account ownership for Morgue.", null, []);

        if (player.PlayerLife <= 0)
            return new MorgueCraftOutcome(false, "Cannot execute craft while dead.", null, []);

        var existingTray = GetRewardTray(player);
        if (existingTray.Count > 0)
        {
            return new MorgueCraftOutcome(
                false,
                $"Reward Tray has {existingTray.Count} unclaimed item(s). Claim them first before crafting again.",
                null,
                existingTray);
        }

        var graves = GetGraves(player);
        if (graves.Count == 0)
        {
            return new MorgueCraftOutcome(false, "No coffins are buried in the 64-slot Morgue.", null, []);
        }

        var dataMap = graves.ToDictionary(kv => kv.Key, kv => kv.Value.Data);
        var catalog = NecropolisCatalog.Current;
        var itemsCatalog = global::Game.ItemsFor(player);
        var itemRolls = global::Game.RollsFor(player);
        var uniqueCatalog = global::Game.UniquesFor(player);

        var craftResult = NecropolisCraftingEngine.ExecuteCraft(
            dataMap, catalog, itemsCatalog, itemRolls, uniqueCatalog, Random.Shared,
            overrideArchetype, _settings.adjacency_effect_multiplier);

        string now = DateTimeOffset.UtcNow.ToString("O");
        var inserted = new List<RewardTrayEntry>(craftResult.Items.Count);

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();

            if (craftResult.PreservedSlotIds.Count == 0)
            {
                using var clearCmd = conn.CreateCommand();
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "DELETE FROM necropolis_morgue_slots";
                clearCmd.ExecuteNonQuery();
            }
            else
            {
                foreach (int slotId in dataMap.Keys)
                {
                    if (craftResult.PreservedSlotIds.Contains(slotId))
                        continue;
                    using var delSlot = conn.CreateCommand();
                    delSlot.Transaction = tx;
                    delSlot.CommandText = "DELETE FROM necropolis_morgue_slots WHERE slot_id = $slot";
                    delSlot.Parameters.AddWithValue("$slot", slotId);
                    delSlot.ExecuteNonQuery();
                }
            }

            foreach (var craftedItem in craftResult.Items)
            {
                string json = SerializeItem(craftedItem);
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO necropolis_reward_tray (item_json, created_at)
                    VALUES ($json, $now);
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$json", json);
                ins.Parameters.AddWithValue("$now", now);
                long trayId = Convert.ToInt64(ins.ExecuteScalar());
                inserted.Add(new RewardTrayEntry(trayId, craftedItem, now));
            }

            tx.Commit();
        }

        return new MorgueCraftOutcome(true, null, craftResult, inserted);
    }

    public async Task<(bool Claimed, string? Error)> ClaimRewardItemAsync(Player player, long trayId)
    {
        if (trayId <= 0)
            return (false, "Invalid reward item id.");

        if (!TryResolveOwner(player, out var owner))
            return (false, "Unable to verify account ownership for Morgue.");

        RewardTrayEntry? target = GetRewardTray(player).FirstOrDefault(e => e.Id == trayId);
        if (target is null)
            return (false, "That item is no longer in your Reward Tray.");

        var inv = global::Game.ItemsOf(player);
        var modPlayer = Program.PlayerOf(player);
        bool expanded = global::Game.ExpandedInventoryGranted(player);

        byte? destRow = TryFindFitInventoryRow(inv, expanded, target.Item);
        if (destRow is not byte row)
            return (false, "Inventory is full! Make room and try again.");

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var del = conn.CreateCommand();
            del.CommandText = "DELETE FROM necropolis_reward_tray WHERE id = $id";
            del.Parameters.AddWithValue("$id", trayId);
            if (del.ExecuteNonQuery() == 0)
                return (false, "That item was already claimed.");
        }

        await AddStackedToInventoryAsync(inv, modPlayer, row, target.Item, $"0x00bf claim Necropolis RewardTray item {trayId}");
        return (true, null);
    }

    public async Task<(int Claimed, int Remaining)> ClaimAllRewardsAsync(Player player)
    {
        if (!TryResolveOwner(player, out _))
            return (0, 0);

        var items = GetRewardTray(player);
        int claimed = 0;
        foreach (var entry in items)
        {
            var (ok, _) = await ClaimRewardItemAsync(player, entry.Id);
            if (!ok)
                break;
            claimed++;
        }
        int remaining = GetRewardTray(player).Count;
        return (claimed, remaining);
    }
}
