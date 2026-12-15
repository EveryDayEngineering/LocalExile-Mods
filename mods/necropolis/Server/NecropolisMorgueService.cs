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
/// <item><c>necropolis_coffin_locker</c> — persistent coffin storage.</item>
/// <item><c>necropolis_morgue_slots</c> — 64-slot (14x7) graveyard layout (<c>NecropolisGraveyardGraph</c>).</item>
/// <item><c>necropolis_reward_tray</c> — persistent output buffer for crafted items (including Split / Mirrored / Copy).</item>
/// <item><c>necropolis_auto_delete_filter</c> — per-account, per-league auto-delete filter rules.</item>
/// </list>
/// </summary>
public sealed class NecropolisMorgueService
{
    public const int MaxBatchLockerIds = 2000;
    public const int MaxFilterRules = 128;
    public const int MaxFilterRuleLength = 80;

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    readonly ConcurrentDictionary<string, (bool AutoCollect, float Duration)> _preferences = new();
    readonly ConcurrentDictionary<string, Lock> _dbLocks = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _ensuredDbs = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<(string Account, string League), (bool Enabled, List<string> Rules, int MinItemLevel)> _autoDeleteCache = new();
    readonly NecropolisSettings _settings;
    readonly string _dataRoot = Path.GetFullPath(Path.Combine("data", "mods", "necropolis"));

    public NecropolisMorgueService(NecropolisSettings? initialSettings = null)
    {
        _settings = NecropolisSettings.Clamp(initialSettings ?? new NecropolisSettings());
    }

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

    // Leave the source row intact if another request won the race or placement fails.
    // Acquire the host save lock before the per-owner lock on all cross-store transfers.
    PlayerInventories.Stacking? TransferToInventory(Player player, MorgueOwner owner, PlayerInventories inv,
        byte row, Item item, long id, bool reward)
    {
        return Saves.Atomically(() =>
        {
            lock (GetDbLock(owner))
            {
                using var conn = OpenConnectionLocked(owner);
                using var tx = conn.BeginTransaction();
                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = reward
                    ? "DELETE FROM necropolis_reward_tray WHERE id = $id"
                    : "DELETE FROM necropolis_coffin_locker WHERE id = $id";
                del.Parameters.AddWithValue("$id", id);
                if (del.ExecuteNonQuery() != 1) return null;

                var placed = inv.AddStacked(row, item, global::Game.ShapeOf);
                if (placed.Left != 0) return null;
                Saves.FlushSession(player.Character.Name!, owner.AccountLabel, owner.League);
                tx.Commit();
                return placed;
            }
        });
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

        if (!Saves.IsOpen || player.Character.Id is not { } charId || charId == Guid.Empty ||
            string.IsNullOrWhiteSpace(player.Character.Account) || string.IsNullOrWhiteSpace(player.Character.League))
            return false;

        var store = new SqliteAccountStore(Saves.Db);
        var character = store.GetCharacter(charId);
        if (character is null || character.HardcoreDeath is { PermanentlyDead: true } ||
            !string.Equals(character.Name, player.Character.Name, StringComparison.Ordinal) ||
            !string.Equals(character.League, player.Character.League, StringComparison.Ordinal) ||
            store.GetAccount(character.AccountId) is not { } account ||
            !string.Equals(account.Name, player.Character.Account, StringComparison.Ordinal))
            return false;

        string key = account.Id.ToString("N");
        string league = character.League;
        string leagueKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(league)));
        owner = new MorgueOwner(key, account.Name, league, Path.Combine(_dataRoot, key, leagueKey + ".db"));
        return true;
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
        try
        {
            conn.Open();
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
            CREATE TABLE IF NOT EXISTS necropolis_preferences (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                auto_collect INTEGER,
                toast_duration REAL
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

    internal (bool AutoCollect, float Duration) GetPreferences(MorgueOwner owner)
    {
        if (_preferences.TryGetValue(owner.DbPath, out var prefs))
            return prefs;
        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT auto_collect, toast_duration FROM necropolis_preferences WHERE id = 1";
            using var reader = cmd.ExecuteReader();
            bool found = reader.Read();
            return _preferences[owner.DbPath] = (
                found && !reader.IsDBNull(0) ? reader.GetBoolean(0) : _settings.auto_collect_coffins,
                found && !reader.IsDBNull(1) ? reader.GetFloat(1) : (float)_settings.toast_duration_sec);
        }
    }

    internal void SetPreferences(Player player, bool? autoCollect = null, float? duration = null)
    {
        if (!TryResolveOwner(player, out var owner) ||
            (duration is float d && (!float.IsFinite(d) || d is < 0 or > 10)))
            return;

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO necropolis_preferences (id, auto_collect, toast_duration)
                VALUES (1, $auto, $duration)
                ON CONFLICT(id) DO UPDATE SET
                    auto_collect = COALESCE(excluded.auto_collect, auto_collect),
                    toast_duration = COALESCE(excluded.toast_duration, toast_duration)
                """;
            cmd.Parameters.AddWithValue("$auto", (object?)autoCollect ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$duration", duration is float seconds
                ? Math.Round(seconds * 2, MidpointRounding.AwayFromZero) / 2 : DBNull.Value);
            cmd.ExecuteNonQuery();
            _preferences.TryRemove(owner.DbPath, out _);
        }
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
            var normalized = NormalizeFilterRules(rules);
            _autoDeleteCache[cacheKey] = (enabled, normalized, minItemLevel);
            return (enabled, normalized, minItemLevel);
        }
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
            _autoDeleteCache[(owner.AccountKey, owner.League)] = (enabled, normalized, clampedMinIlvl);
        }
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
    // Coffin Locker (necropolis_coffin_locker)
    // -------------------------------------------------------------------------

    public int DeleteCoffinsBatch(Player player, IReadOnlyList<long> lockerIds)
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

        return deleted;
    }

    public int DeleteCoffinsByFilter(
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

        return matchingIds.Chunk(MaxBatchLockerIds).Sum(ids => DeleteCoffinsBatch(player, ids));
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

    internal void AddCoffinsToLockerBatch(MorgueOwner owner, IReadOnlyList<(Item Coffin, NecropolisCoffinData Data)> items)
    {
        if (items.Count == 0) return;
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

    public async Task<int> CollectCoffinsFromInventoryAsync(Player player) =>
        (await CollectCoffinsWithDetailsAsync(player)).Count;

    public async Task<List<NecropolisCoffinData>> CollectCoffinsWithDetailsAsync(
        Player player,
        Func<NecropolisCoffinData, bool>? shouldAutoDelete = null,
        List<NecropolisCoffinData>? deletedOut = null,
        bool firstOnly = false)
    {
        if (!TryResolveOwner(player, out var owner))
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
                {
                    toMove.Add((entry.Id, entry.Item, data));
                    if (firstOnly) break;
                }
            }
            if (toMove.Count == 0)
                continue;

            var removedIds = new List<uint>(toMove.Count);
            Saves.Atomically(() =>
            {
                var batch = new List<(Item Coffin, NecropolisCoffinData Data)>(toMove.Count);
                foreach (var (itemId, item, data) in toMove)
                {
                    if (inv.Remove(row, itemId) is not { } removed) continue;
                    if (removed.Item != item)
                        throw new InvalidOperationException("Coffin changed during collection.");
                    removedIds.Add(itemId);
                    if (shouldAutoDelete?.Invoke(data) == true)
                        deletedOut?.Add(data);
                    else
                    {
                        batch.Add((item, data));
                        collected.Add(data);
                    }
                }
                Saves.FlushSession(player.Character.Name!, owner.AccountLabel, owner.League);
                AddCoffinsToLockerBatch(owner, batch);
            });

            if (removedIds.Count > 0)
            {
                await modPlayer.Send(
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), removedIds, []),
                    $"0x00bf collect {removedIds.Count} coffins to Necropolis Locker");
                if (firstOnly) break;
            }
        }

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
        int moved = 0;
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

            if (TransferToInventory(player, owner, inv, row, target.Item, id, reward: false) is not { } placed)
                continue;
            moved++;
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

        if (moved > 0)
        {
            foreach (var (row, (removed, added)) in addedByRow)
            {
                await modPlayer.Send(
                    InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), removed, added),
                    $"0x00bf withdraw {moved} coffins from Necropolis Locker");
            }
        }

        return (moved, full);
    }

    // -------------------------------------------------------------------------
    // 64-Graveyard Layout (necropolis_morgue_slots, isolated per Account + League)
    // -------------------------------------------------------------------------

    public Dictionary<int, (NecropolisCoffinData Data, Item Item)> GetGraves(Player player)
    {
        if (!TryResolveOwner(player, out var owner))
            return new Dictionary<int, (NecropolisCoffinData, Item)>();

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            return ReadGraves(conn);
        }
    }

    static Dictionary<int, (NecropolisCoffinData Data, Item Item)> ReadGraves(SqliteConnection conn, SqliteTransaction? tx = null)
    {
        var result = new Dictionary<int, (NecropolisCoffinData, Item)>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT slot_id, item_json FROM necropolis_morgue_slots ORDER BY slot_id ASC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int slotId = reader.GetInt32(0);
            string json = reader.GetString(1);
            var item = DeserializeItem(json);
            if (item is not null && NecropolisCoffin.TryRead(item, out var data) && data is not null)
                result[slotId] = (data, item);
            else
                throw new InvalidDataException($"Unreadable coffin in grave {slotId}.");
        }
        return result;
    }

    // The destination and source change in one SQLite transaction, including across reloads.
    public async Task<(bool Ok, string Message)> BuryCoffinAsync(Player player, int slotId, long? lockerId = null)
    {
        if ((uint)slotId >= NecropolisGraveyardGraph.GraveCount || lockerId is <= 0 ||
            !TryResolveOwner(player, out var owner))
            return (false, "Invalid grave, coffin or account.");

        if (lockerId is null && GetLockerCoffins(player).Count == 0)
        {
            if (GetGraves(player).ContainsKey(slotId))
                return (false, $"Grave slot #{slotId} is already occupied.");
            await CollectCoffinsWithDetailsAsync(player, firstOnly: true);
            if (!TryResolveOwner(player, out var current) || current != owner)
                return (false, "Morgue session ended.");
        }

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT id, coffin_json FROM necropolis_coffin_locker
                WHERE $id IS NULL OR id = $id ORDER BY id LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$id", (object?)lockerId ?? DBNull.Value);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read() || DeserializeItem(reader.GetString(1)) is not { } item ||
                !NecropolisCoffin.TryRead(item, out var data) || data is null)
                return (false, "No matching Filled Coffin in the locker.");

            long id = reader.GetInt64(0);
            reader.Close();
            cmd.Parameters["$id"].Value = id;
            cmd.Parameters.AddWithValue("$slot", slotId);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            cmd.CommandText = """
                INSERT INTO necropolis_morgue_slots (slot_id, item_json, updated_at)
                SELECT $slot, coffin_json, $now FROM necropolis_coffin_locker WHERE id = $id
                ON CONFLICT(slot_id) DO NOTHING
                """;
            if (cmd.ExecuteNonQuery() != 1)
                return (false, $"Grave slot #{slotId} is already occupied.");
            cmd.CommandText = "DELETE FROM necropolis_coffin_locker WHERE id = $id";
            if (cmd.ExecuteNonQuery() != 1)
                return (false, "Coffin no longer available.");
            tx.Commit();
            return (true, $"Buried Lv.{data.CorpseLevel} {data.CorpseType} ({data.CraftingModId}) in slot #{slotId}.");
        }
    }

    public int ReturnGraves(Player player, int? slotId = null)
    {
        if (slotId is < 0 or >= NecropolisGraveyardGraph.GraveCount || !TryResolveOwner(player, out var owner))
            return 0;

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$slot", (object?)slotId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            cmd.CommandText = """
                INSERT INTO necropolis_coffin_locker (coffin_json, corpse_level, mod_id, corpse_type, created_at)
                SELECT item_json,
                       json_extract(item_json, '$.contentData."necropolis.corpse_level"'),
                       json_extract(item_json, '$.contentData."necropolis.crafting_mod_id"'),
                       json_extract(item_json, '$.contentData."necropolis.corpse_type"'), $now
                FROM necropolis_morgue_slots WHERE $slot IS NULL OR slot_id = $slot ORDER BY slot_id
                """;
            int returned = cmd.ExecuteNonQuery();
            cmd.CommandText = "DELETE FROM necropolis_morgue_slots WHERE $slot IS NULL OR slot_id = $slot";
            if (cmd.ExecuteNonQuery() != returned)
                throw new InvalidOperationException("Inconsistent grave transfer.");
            tx.Commit();
            return returned;
        }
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

        var catalog = NecropolisCatalog.Current;
        var itemsCatalog = global::Game.ItemsFor(player);
        var itemRolls = global::Game.RollsFor(player);
        var uniqueCatalog = global::Game.UniquesFor(player);

        lock (GetDbLock(owner))
        {
            using var conn = OpenConnectionLocked(owner);
            using var tx = conn.BeginTransaction();
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = "SELECT 1 FROM necropolis_reward_tray LIMIT 1";
            if (check.ExecuteScalar() is not null)
                return new(false, "Claim the existing rewards before crafting again.", null, []);

            var graves = ReadGraves(conn, tx);
            if (graves.Count == 0)
                return new(false, "No coffins are buried in the Morgue.", null, []);

            var dataMap = graves.ToDictionary(kv => kv.Key, kv => kv.Value.Data);
            var craftResult = NecropolisCraftingEngine.ExecuteCraft(
                dataMap, catalog, itemsCatalog, itemRolls, uniqueCatalog, Random.Shared,
                overrideArchetype, _settings.adjacency_effect_multiplier);
            string now = DateTimeOffset.UtcNow.ToString("O");
            var inserted = new List<RewardTrayEntry>(craftResult.Items.Count);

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
            return new MorgueCraftOutcome(true, null, craftResult, inserted);
        }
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

        if (TransferToInventory(player, owner, inv, row, target.Item, trayId, reward: true) is not { } placed)
            return (false, "Reward unavailable or inventory full.");

        await modPlayer.Send(
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), placed.RemovedIds, placed.AddedItems),
            $"0x00bf claim Necropolis RewardTray item {trayId}");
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
