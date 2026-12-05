using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Cosmetic Drops: with it on, an account owns no cosmetics (microtransactions) or bought hideouts it has not unlocked.
/// They unlock directly on monster kills and strongboxes. Target farming: each cosmetic has a source that fits it
/// (cosmetics.json: a boss, league content, a map tileset, strongboxes) and unlocks from kills there. Random unlocks:
/// monsters, bosses, and strongboxes also have a chance to unlock a random missing cosmetic or hideout (weighted by
/// shop price). Hybrid (the default) does both.
/// Free things stay owned (vanilla free hideout props, hideout NPCs/benches, default and campaign hideouts, and the
/// invisible effects). Every unlocked cosmetic comes with 100 copies by default. Worn cosmetics the account does not
/// own are only hidden: the saves keep them, so turning the mod off brings them back.
/// </summary>
public sealed class CosmeticDropsMod : IMod
{
    sealed record Choices(bool Enabled = true, string Mode = "hybrid", TargetChoices? Target = null, BoxChoices? Box = null,
        OwnershipChoices? Ownership = null, NoticeChoices? Notices = null, bool TestCommands = true);
    sealed record TargetChoices(int Pinnacle = 4, int MapBoss = 50, int Rare = 1500, int Magic = 8000, int Normal = 30000,
        int Strongbox = 25, double LeagueMonsters = 3.0, bool OnlyNew = true, bool FallbackUnbuilt = true, bool TilesetForOtherMaps = true,
        Dictionary<string, double>? Sources = null, Dictionary<string, string>? Moves = null);
    sealed record BoxChoices(int Bosses = 20, int Rare = 800, int Magic = 5000, int Normal = 20000, int Strongbox = 10, bool OnlyNew = true,
        bool Hideouts = true, bool PriceWeights = true, double PriceStrength = 1.0);
    sealed record OwnershipChoices(bool BoughtHideouts = true, bool FoundHideouts = true, bool Decorations = true, bool MysteryBoxes = false,
        bool UpgradeScrolls = false, bool ShopConsumables = false, bool Fireworks = true, double ConsumableWeight = 0.10, double PortraitWeight = 0.15,
        bool ExpiredPets = false, bool KeepShopGrants = false, int Copies = 100, int PetCopies = 100, int WeaponEffectCopies = 100, int InvisibleCopies = 100, int NonStackableCopies = 1, string[]? AlwaysOwned = null,
        string[]? AlwaysOwnedKinds = null, int DecorationsMin = 100, int DecorationsMax = 100);
    sealed record NoticeChoices(bool Chat = true, bool Overlay = true, bool Sound = true, bool InGame = true);

    sealed record Source(string Id, string Label, string Kind, string[] Match, string? Fallback);
    sealed class Cosmetic
    {
        public int Index; public uint Hash; public string Name = ""; public string Kind = ""; public string Set = "";
        public string? Source; public int Weight = 8; public int Copies = 1; public bool Always; public int Value;
    }
    sealed record Hideout(int Row, string Name, string Kind, string Source, int Weight, int Value);
    sealed class Save
    {
        public HashSet<uint> Cosmetics { get; set; } = [];
        public HashSet<int> Hideouts { get; set; } = [];
        /// <summary>How many of each stackable cosmetic (hideout decorations) the account has.</summary>
        public Dictionary<uint, int> Counts { get; set; } = [];
    }

    const int HideoutCode = 1_000_000;
    const uint LocalShopIds = 0x100000;

    Choices _c = new();
    TargetChoices T => _c.Target ?? new();
    BoxChoices B => _c.Box ?? new();
    OwnershipChoices O => _c.Ownership ?? new();
    NoticeChoices N => _c.Notices ?? new();
    bool Targeting => _c.Mode is "hybrid" or "target";
    bool Boxes => _c.Mode is "hybrid" or "box";

    readonly List<Source> _sources = [];
    readonly List<Cosmetic> _cosmetics = [];
    readonly Dictionary<uint, Cosmetic> _byHash = [];
    // Non-DNT, non-wearable MtxTypes not in cosmetics.json (vanilla free hideout props, NPCs, benches, stash tabs)
    // that should stay owned by default; all other uncatalogued / [DNT] / [UNUSED] MTX stay locked.
    readonly HashSet<uint> _freeUncatalogued = [];
    // Per-instance / stat-tracking MTX (MtxTypes.__col17 == true or listed in StatisticTrackingMicrotransactions),
    // such as Toad Idols, Heart of the Grove, Tracking Scrolls, Mannequins, and stat-tracking Map Devices/Rings.
    // The client displays each copy of these as a separate unstacked tile, so cap them at NonStackableCopies (default 1).
    readonly HashSet<uint> _nonStackable = [];
    readonly List<Hideout> _hideouts = [];
    readonly Dictionary<int, Hideout> _hideoutByRow = [];
    readonly Dictionary<string, string> _areaNames = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Save> _saves = new(StringComparer.OrdinalIgnoreCase);
    string _folder = "";
    string _savesFolder = "";
    Action<string> _log = _ => { };

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _c = mod.Settings<Choices>();
        _log = mod.Log;
        // What the mod writes lives outside its own folder: the server reloads a mod whenever a file in its folder
        // changes, so saving an unlock there reloaded the mod (three times on one Cosmetic Cache).
        _folder = Path.GetFullPath(Path.Combine("data", "mods", id));
        _savesFolder = Path.Combine(_folder, "saves");
        Directory.CreateDirectory(_savesFolder);
        MoveOldSaves(Path.Combine(mod.Folder, "saves"));
        MoveOldSaves(Path.GetFullPath(Path.Combine("data", "moddata", id, "saves")));
        LoadCatalog(Path.Combine(mod.Folder, "cosmetics.json"));
        LoadFreeUncatalogued();
        LoadOtherMods(mod.Folder);
        WriteChime(Path.Combine(_folder, "unlock.wav"));
        if (ClientTables.TableOrNull("WorldAreas") is { } areas)
            foreach (var a in areas)
                if (a.TextOrNull("Id") is { } aid && a.TextOrNull("Name") is { } aname) _areaNames.TryAdd(aid, aname);
        mod.Log($"{_cosmetics.Count} cosmetics and {_hideouts.Count} hideouts from {_sources.Count} sources; mode {_c.Mode}{(_c.Enabled ? "" : " (off: everything owned)")}");

        GameEvents.OwnedCosmetics.Add(id, OwnedCosmetics);
        GameEvents.OwnedHideouts.Add(id, OwnedHideouts);
        GameEvents.Drops.Add(id, Drops);
        GameEvents.ChestDrops.Add(id, Chests);
        GameEvents.Command(id, "cosmetics",
            "/cosmetics (what you own) | where <name> | sources | source <id> | owned [words] | missing [source] | give <name> | roll [n] | unlock <name>|all | lock <name>|all",
            Command);
    }

    /// <summary>The unlock chime (four rising bell notes, 1.6 s) the overlay plays, written by the mod itself: a copied .wav can
    /// arrive damaged, and this needs no file shipped. Rewritten when it is not the right size.</summary>
    // Saves made by 1.0.0 (in the mod's own folder): copied once to the new place; the old files stay as they were.
    void MoveOldSaves(string old)
    {
        try
        {
            if (!Directory.Exists(old)) return;
            foreach (string file in Directory.GetFiles(old, "*.json"))
            {
                string to = Path.Combine(_savesFolder, Path.GetFileName(file));
                if (!File.Exists(to)) { File.Copy(file, to); _log($"carried over the saved unlocks in {Path.GetFileName(file)}"); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"old saves not carried over: {e.Message}"); }
    }

    void WriteChime(string file)
    {
        const int rate = 44100, frames = 70560;
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length == 44 + frames * 2) return;
            (double Start, double Hz)[] notes = [(0.0, 1318.5), (0.12, 1760.0), (0.24, 2093.0), (0.36, 2637.0)];
            using var w = new BinaryWriter(File.Create(file));
            w.Write("RIFF"u8); w.Write(36 + frames * 2); w.Write("WAVE"u8); w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(frames * 2);
            for (int i = 0; i < frames; i++)
            {
                double t = (double)i / rate, v = 0;
                foreach (var (start, hz) in notes)
                    if (t >= start)
                    {
                        double u = t - start, env = Math.Exp(-u * 3.2) * Math.Min(1, u * 80);
                        v += env * (Math.Sin(2 * Math.PI * hz * u) + 0.35 * Math.Sin(2 * Math.PI * hz * 2.01 * u) + 0.15 * Math.Sin(2 * Math.PI * hz * 3.02 * u));
                    }
                w.Write((short)(Math.Clamp(v * 0.22, -1, 1) * 32000));
            }
        }
        catch (Exception e) { _log($"the chime was not written: {e.Message}"); }
    }

    // ---- The catalogue (tools/make_cosmetics.py) ----

    /// <summary>Cosmetics other mods add to the game (Body Aura's body auras): each mod folder beside this one may have a
    /// cosmeticdrops.json with a "cosmetics" list in cosmetics.json's form. Only the ones the game data has (that mod's
    /// content applied) and this catalog does not are added; they drop like the rest.</summary>
    void LoadOtherMods(string ownFolder)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(ownFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent is null || !Directory.Exists(parent)) return;
        var known = new HashSet<uint>();
        try { foreach (var r in Game.Mtx.Owned) known.Add(r.MtxTypeHash); } catch (Exception) { }
        foreach (string dir in Directory.GetDirectories(parent).Order(StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.Combine(dir, "cosmeticdrops.json");
            if (Path.GetFullPath(dir).Equals(Path.GetFullPath(ownFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) continue;
            int added = 0, absent = 0;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var e in doc.RootElement.GetProperty("cosmetics").EnumerateArray())
                {
                    uint hash = e.GetProperty("hash").GetUInt32();
                    if (_byHash.ContainsKey(hash)) continue;
                    if (known.Count > 0 && !known.Contains(hash)) { absent++; continue; }
                    var c = new Cosmetic
                    {
                        Index = _cosmetics.Count, Hash = hash, Name = e.GetProperty("name").GetString() ?? "",
                        Kind = e.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "",
                        Set = e.TryGetProperty("set", out var st) ? st.GetString() ?? "" : "",
                        Source = e.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.String ? src.GetString() : null,
                        Weight = e.TryGetProperty("weight", out var w) ? w.GetInt32() : 8,
                        Copies = e.TryGetProperty("copies", out var cp) ? cp.GetInt32() : 1,
                        Always = e.TryGetProperty("always", out var al) && al.GetBoolean(),
                        Value = e.TryGetProperty("value", out var v) ? v.GetInt32() : 0,
                    };
                    _cosmetics.Add(c);
                    _byHash.TryAdd(c.Hash, c);
                    added++;
                }
            }
            catch (Exception ex) { _log($"{file}: not read: {ex.Message}"); continue; }
            _log($"{Path.GetFileName(dir)}: {added} more cosmetic(s) drop" + (absent > 0 ? $" ({absent} not in the game data: start the game with the play button first)" : ""));
        }
    }

    void LoadCatalog(string file)
    {
        if (!File.Exists(file)) { _log("cosmetics.json is missing: nothing is locked"); return; }
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        foreach (var s in root.GetProperty("sources").EnumerateArray())
            _sources.Add(new(s.GetProperty("id").GetString()!, s.GetProperty("label").GetString()!, s.GetProperty("kind").GetString()!,
                [.. s.GetProperty("match").EnumerateArray().Select(m => m.GetString()!)],
                s.TryGetProperty("fallback", out var f) ? f.GetString() : null));
        foreach (var e in root.GetProperty("cosmetics").EnumerateArray())
        {
            var c = new Cosmetic
            {
                Index = _cosmetics.Count, Hash = e.GetProperty("hash").GetUInt32(), Name = e.GetProperty("name").GetString() ?? "",
                Kind = e.GetProperty("kind").GetString() ?? "", Set = e.TryGetProperty("set", out var st) ? st.GetString() ?? "" : "",
                Source = e.TryGetProperty("source", out var src) ? src.GetString() : null,
                Weight = e.TryGetProperty("weight", out var w) ? w.GetInt32() : 8,
                Copies = e.TryGetProperty("copies", out var cp) ? cp.GetInt32() : 1,
                Always = e.TryGetProperty("always", out var al) && al.GetBoolean(),
                Value = e.TryGetProperty("value", out var v) ? v.GetInt32() : 0,
            };
            _cosmetics.Add(c);
            _byHash.TryAdd(c.Hash, c);
        }
        foreach (var h in root.GetProperty("hideouts").EnumerateArray())
        {
            var hideout = new Hideout(h.GetProperty("row").GetInt32(), h.GetProperty("name").GetString() ?? "", h.GetProperty("kind").GetString() ?? "",
                h.GetProperty("source").GetString() ?? "", h.GetProperty("weight").GetInt32(),
                h.TryGetProperty("value", out var hv) ? hv.GetInt32() : 0);
            _hideouts.Add(hideout);
            _hideoutByRow[hideout.Row] = hideout;
        }
    }

    void LoadFreeUncatalogued()
    {
        _freeUncatalogued.Clear();
        _nonStackable.Clear();
        if (ClientTables.TableOrNull("MtxTypes") is { } table)
        {
            bool hasPerInstance = table.HasColumn("__col17");
            foreach (var row in table)
            {
                uint hash = row.UInt("HASH32");
                if (hash == 0) continue;
                if (hasPerInstance && row.BoolOrNull("__col17") == true)
                    _nonStackable.Add(hash);
                if (_byHash.ContainsKey(hash)) continue;
                string name = row.TextOrNull("Name") ?? "";
                if (name.StartsWith("[DNT", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("[UNUSED", StringComparison.OrdinalIgnoreCase)) continue;
                string mid = row.TextOrNull("Id") ?? "";
                if (mid.StartsWith("Metadata/Items/Hideout/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/HideoutNPCs/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/HideoutInteractables/", StringComparison.OrdinalIgnoreCase)
                    || mid.StartsWith("Metadata/Items/MicrotransactionCurrency/", StringComparison.OrdinalIgnoreCase)
                    || mid.Equals("Metadata/Items/Account/HideoutMusicPlayer", StringComparison.OrdinalIgnoreCase))
                    _freeUncatalogued.Add(hash);
            }
        }
        if (ClientTables.TableOrNull("StatisticTrackingMicrotransactions") is { } trackers
            && ClientTables.TableOrNull("MtxTypeGameSpecific") is { } specific
            && trackers.HasColumn("MtxTypeGameSpecific"))
        {
            foreach (var row in trackers)
                if (row.IntOrNull("MtxTypeGameSpecific") is { } idx && specific.Row(idx) is { } gs)
                {
                    uint hash = gs.UInt("HASH32");
                    if (hash != 0) _nonStackable.Add(hash);
                }
        }
    }

    Source? SourceById(string id) => _sources.FirstOrDefault(s => s.Id == id);

    /// <summary>Where a cosmetic drops now: a move from the settings, else its own source, else (content the server does not
    /// run) its fallback.</summary>
    string? SourceOf(Cosmetic c)
    {
        if (T.Moves is { Count: > 0 } moves && (moves.TryGetValue(c.Name, out var to) || moves.TryGetValue(c.Set, out to))) return to;
        return Resolve(c.Source);
    }

    string? Resolve(string? source) =>
        source is not null && T.FallbackUnbuilt && SourceById(source) is { Fallback: { } fb } ? fb : source;

    int CopiesOf(Cosmetic c, Save? save = null) => c.Kind == "Account" ? 1
        : _nonStackable.Contains(c.Hash) ? Math.Clamp(O.NonStackableCopies, 1, 127)
        : c.Kind == "Hideout Item"
            ? (save is not null && save.Cosmetics.Contains(c.Hash)
                ? Math.Clamp(Math.Max(save.Counts.GetValueOrDefault(c.Hash), O.DecorationsMin), 1, 127)
                : 1)
        : c.Always ? Math.Clamp(O.InvisibleCopies, 1, 127)
        : c.Kind == "Pet" ? Math.Clamp(O.PetCopies, 1, 127)
        : c.Kind is "Weapon Effect" or "Weapon Added Effect" ? Math.Clamp(O.WeaponEffectCopies, 1, 127)
        : Math.Clamp(Math.Max(O.Copies, c.Copies), 1, 127);

    /// <summary>Whether the account owns this cosmetic whatever it unlocked: the invisible ones, the always-owned names and kinds,
    /// decorations when they are not locked, mystery boxes when they do not drop.</summary>
    bool Free(Cosmetic c) => c.Always
        || O.AlwaysOwned?.Contains(c.Name, StringComparer.OrdinalIgnoreCase) == true
        || (O.AlwaysOwnedKinds ?? ["Account"]).Contains(c.Kind, StringComparer.OrdinalIgnoreCase)
        || (!O.Decorations && c.Kind == "Hideout Item");

    bool Droppable(Cosmetic c) => !Free(c) && (O.MysteryBoxes || !c.Name.Contains("Mystery Box", StringComparison.OrdinalIgnoreCase))
        && (O.UpgradeScrolls || !IsUpgradeScroll(c))
        && (O.ShopConsumables || !IsShopConsumable(c))
        && (O.Fireworks || !IsFirework(c))
        && (c.Kind != "Consumable" || O.ConsumableWeight > 0)
        && (c.Kind is not ("Social Frame" or "Portrait") || O.PortraitWeight > 0)
        && (O.ExpiredPets || !IsExpiredPet(c));

    /// <summary>The shop's upgrade and convert scrolls (consumables that change another cosmetic: "Pet Upgrade Scroll",
    /// "Goddess Set Upgrade Scroll" ...): nothing to use them on here, so by default they don't drop.</summary>
    static bool IsUpgradeScroll(Cosmetic c) => c.Kind == "Consumable" && c.Name.Contains("Scroll", StringComparison.OrdinalIgnoreCase);

    /// <summary>Store-only / non-cosmetic service consumables (Stash Tabs, Tencent inventory expansions, Revive Coins,
    /// Salvage Fragments, Premium Messages, Passive Skill Refunds, etc.) that do nothing in LocalExile.</summary>
    static bool IsShopConsumable(Cosmetic c)
    {
        if (c.Kind != "Consumable") return false;
        string n = c.Name;
        return n.Contains("Tencent", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(" Tab", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Tab Temporary", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Salvage", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Revive Coin", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Premium Message", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Passive Skill Refund", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Gift Wrapping", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Grandmaster Export", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Recover Cosmetic", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Bowl Box", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Soul Box", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Firework consumables ("Classic Fireworks", "Gore Fireworks", "Win Fireworks", etc.).</summary>
    static bool IsFirework(Cosmetic c) => c.Kind == "Consumable" && c.Name.Contains("Fireworks", StringComparison.OrdinalIgnoreCase);

    /// <summary>"... Premium Expired Pet": a premium pet's lapsed copy; by default it doesn't drop.</summary>
    static bool IsExpiredPet(Cosmetic c) => c.Kind == "Pet" && c.Name.Contains("Expired", StringComparison.OrdinalIgnoreCase);

    bool Locked(Hideout h) => h.Kind == "bought" ? O.BoughtHideouts : O.FoundHideouts;

    // ---- Saves: per account, in the mod's saves folder ----

    static string AccountOf(Player player) => player.Character.Account ?? Program.PlayerOf(player).Character;

    Save SaveOf(Player player) => _saves.GetOrAdd(AccountOf(player), account =>
    {
        try
        {
            string file = SaveFile(account);
            if (File.Exists(file) && JsonSerializer.Deserialize<Save>(File.ReadAllText(file)) is { } s) return s;
        }
        catch (Exception e) { _log($"the save of {account} is not readable ({e.Message}): starting empty"); }
        return new Save();
    });

    string SaveFile(string account) => Path.Combine(_savesFolder, string.Concat(account.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')) + ".json");

    void Write(Player player)
    {
        var save = SaveOf(player);
        try
        {
            Directory.CreateDirectory(_savesFolder);
            string json;
            lock (save) json = JsonSerializer.Serialize(save);
            File.WriteAllText(SaveFile(AccountOf(player)), json);
        }
        catch (Exception e) { _log($"save not written: {e.Message}"); }
    }

    // ---- The hooks: what the account owns ----

    IReadOnlyList<InstanceMicrotransactions.Record> OwnedCosmetics(Player player, IReadOnlyList<InstanceMicrotransactions.Record> all)
    {
        if (!_c.Enabled || _cosmetics.Count == 0) return all;
        // A player the server drives (a bot, or a Player bots copy of one of your characters) owns what it wears: only
        // the copy's worn picks reach it, and those are the original's.
        if (!player.HasClient) return all;
        var save = SaveOf(player);
        var owned = new List<InstanceMicrotransactions.Record>(all.Count);
        lock (save)
            foreach (var r in all)
            {
                // The offline shop's grants (and what its mystery boxes gave).
                if (r.Id >= LocalShopIds && r.Id < GameEvents.ModCosmeticIds) { if (O.KeepShopGrants) owned.Add(r); continue; }
                if (!_byHash.TryGetValue(r.MtxTypeHash, out var c))
                {
                    if (_freeUncatalogued.Contains(r.MtxTypeHash)) owned.Add(r);
                    continue;
                }
                if (!Free(c) && !save.Cosmetics.Contains(c.Hash)) continue;
                owned.Add(r);
                int copies = CopiesOf(c, save);
                for (int k = 1; k < copies; k++) owned.Add(r with { Id = CopyId(c, k) });
            }
        return owned;
    }

    static uint CopyId(Cosmetic c, int k) => GameEvents.ModCosmeticIds + (uint)c.Index * 128 + (uint)k;

    IReadOnlyList<byte> OwnedHideouts(Player player, IReadOnlyList<byte> rows)
    {
        if (!_c.Enabled) return rows;
        var save = SaveOf(player);
        lock (save) return [.. rows.Where(r => !_hideoutByRow.TryGetValue(r, out var h) || !Locked(h) || save.Hideouts.Contains(r))];
    }

    // ---- Unlocking ----

    async Task Unlock(Player player, Cosmetic c, string how)
    {
        var save = SaveOf(player);
        bool fresh, decoration = c.Kind == "Hideout Item", stackableDecoration = decoration && !_nonStackable.Contains(c.Hash);
        int had, now, gained = 0;
        lock (save)
        {
            fresh = save.Cosmetics.Add(c.Hash);
            had = fresh ? 0 : CopiesOf(c, save);
            // Stackable hideout decorations come several at a time, and more of one you have add up (127 at most).
            // Non-stackable / stat-tracking decorations render one tile per copy in the client, so keep them at NonStackableCopies.
            if (stackableDecoration)
            {
                int lo = Math.Clamp(O.DecorationsMin, 1, 127), hi = Math.Clamp(Math.Max(O.DecorationsMax, O.DecorationsMin), 1, 127);
                gained = Random.Shared.Next(lo, hi + 1);
                save.Counts[c.Hash] = Math.Min(127, save.Counts.GetValueOrDefault(c.Hash) + gained);
            }
            now = CopiesOf(c, save);
        }
        if (fresh || stackableDecoration) Write(player);
        if (Game.Mtx.ByHash(c.Hash) is { } record)
        {
            if (fresh) await Program.Send(player, InstanceMicrotransactions.RecordUpsert(record, false, false, N.InGame), $"cosmeticdrops: unlocked {c.Name}");
            for (int k = Math.Max(1, had); k < now; k++)
                await Program.Send(player, InstanceMicrotransactions.RecordUpsert(record with { Id = CopyId(c, k) }, false, false, false), $"cosmeticdrops: copy {k} of {c.Name}");
        }
        string title = stackableDecoration ? $"Decoration{(gained == 1 ? "" : "s")}: {c.Name} x{gained}{(now > gained ? $" ({now} in all)" : "")}"
            : fresh ? $"Cosmetic unlocked: {c.Name}{(now > 1 ? $" (x{now})" : "")}" : $"Already owned: {c.Name}";
        await Notice(player, title, $"{c.Kind} - {how}", $"LocalExileCosmetic{c.Index}");
    }

    async Task Unlock(Player player, Hideout h, string how)
    {
        var save = SaveOf(player);
        bool fresh;
        lock (save) fresh = save.Hideouts.Add(h.Row);
        if (fresh) Write(player);
        await Program.Send(player, InstanceMicrotransactions.Hideouts(GameEvents.HideoutsOwnedBy(player, HideoutRows())), $"cosmeticdrops: unlocked {h.Name}");
        await Notice(player, fresh ? $"Hideout unlocked: {h.Name}" : $"Already owned: {h.Name}", $"Hideout - {how}", $"LocalExileHideout{h.Row}");
    }

    static byte[] HideoutRows() => HideoutCatalog.OwnedRows;

    async Task Notice(Player player, string title, string detail, string? banner = null)
    {
        if (N.Chat) await Program.PlayerOf(player).Tell($"* {title} ({detail})");
        if (N.Overlay && AppDomain.CurrentDomain.GetData("localexile.qol.toast") is Action<Player, string, string?> toast)
            toast(player, $"{title}\n{detail}", N.Sound ? Path.Combine(_folder, "unlock.wav") : null);
    }

    void Say(Player player, string text) => _ = Task.Run(async () =>
    {
        try { await Program.PlayerOf(player).Tell(text); } catch (Exception e) { _log($"not told: {e.Message}"); }
    });

    // ---- Drops ----

    string AreaId(Player player) => Game.MapRunOf(player)?.Area.Id ?? player.Layout.Id;
    string AreaName(Player player) => Game.MapRunOf(player)?.Area.Name ?? _areaNames.GetValueOrDefault(player.Layout.Id, player.Layout.Id);

    /// <summary>The sources this kill can drop from, each with its chance (1 in X, after the source's multiplier).</summary>
    List<(Source Source, double OneIn)> SourcesFor(Player player, MonsterInfo monster)
    {
        var found = new List<(Source, double)>();
        string variety = monster.VarietyId, areaId = AreaId(player), areaName = AreaName(player);
        bool inMap = Game.MapRunOf(player) is { Atlas: true };
        bool boss = monster.Rarity == MonsterRarity.Unique;
        double ByRarity() => monster.Rarity switch
        {
            MonsterRarity.Unique => T.MapBoss, MonsterRarity.Rare => T.Rare, MonsterRarity.Magic => T.Magic, _ => T.Normal,
        };
        bool tileset = false;
        foreach (var s in _sources)
        {
            double oneIn = s.Kind switch
            {
                "boss" when boss && s.Match.Any(m => variety.Contains(m, StringComparison.OrdinalIgnoreCase)) => T.Pinnacle,
                "monster" when s.Match.Any(m => variety.Contains(m, StringComparison.OrdinalIgnoreCase)) => ByRarity() / Math.Max(0.01, T.LeagueMonsters),
                "area" when s.Match.Any(m => areaId.Contains(m, StringComparison.OrdinalIgnoreCase) || areaName.Contains(m, StringComparison.OrdinalIgnoreCase)) => ByRarity(),
                "mapboss" when boss && inMap => T.MapBoss,
                _ => 0,
            };
            if (oneIn <= 0) continue;
            if (s.Kind == "area" && s.Id != "delve") tileset = true;
            found.Add((s, oneIn / Multiplier(s.Id)));
        }
        // A map no tileset's words name still has one, chosen by its name.
        if (!tileset && inMap && T.TilesetForOtherMaps)
        {
            var tilesets = _sources.Where(s => s.Kind == "area" && s.Id != "delve").ToList();
            if (tilesets.Count > 0)
            {
                var s = tilesets[(int)(StableHash(areaId) % (uint)tilesets.Count)];
                found.Add((s, ByRarity() / Multiplier(s.Id)));
            }
        }
        return [.. found.Where(f => !double.IsInfinity(f.Item2) && f.Item2 > 0)];
    }

    double Multiplier(string source) => T.Sources is { } m && m.TryGetValue(source, out double x) ? Math.Max(0, x) : 1.0;

    static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (char ch in s) h = (h ^ ch) * 16777619;
        return h;
    }

    /// <summary>One cosmetic or hideout of this source, by weight (only ones not owned, when the setting says): the Charges code
    /// a Sealed Cosmetic carries, or 0 for none.</summary>
    int PickFrom(Player player, string? source, bool onlyNew, Random rng, bool hideouts = true, bool priced = false)
    {
        var save = SaveOf(player);
        var pool = new List<(int Code, int Weight)>();
        lock (save)
        {
            int decorationCap = Math.Min(127, O.DecorationsMin >= 100 ? O.DecorationsMin : 127);
            foreach (var c in _cosmetics)
                if (Droppable(c) && (source is null || SourceOf(c) == source) && !(onlyNew && save.Cosmetics.Contains(c.Hash)
                    && (c.Kind != "Hideout Item" || Math.Max(save.Counts.GetValueOrDefault(c.Hash), O.DecorationsMin) >= decorationCap)))
                    pool.Add((c.Index + 1, Weigh(c.Weight, c.Value, priced, c.Kind)));
            if (hideouts)
                foreach (var h in _hideouts)
                    if (Locked(h) && (source is null || Resolve(h.Source) == source) && !(onlyNew && save.Hideouts.Contains(h.Row)))
                        pool.Add((HideoutCode + h.Row, Weigh(h.Weight, h.Value, priced)));
        }
        if (pool.Count == 0) return 0;
        int at = rng.Next(pool.Sum(p => p.Weight));
        foreach (var (code, weight) in pool) { if (at < weight) return code; at -= weight; }
        return pool[^1].Code;
    }

    /// <summary>A pick's weight: its kind's (scaled down for consumables and portrait frames), and from a random drop
    /// also its price (shop points; unpriced supporter/challenge items use a neutral 150-point baseline so they do not
    /// overwhelm shop armour/weapon/portal/pet skins).</summary>
    int Weigh(int weight, int value, bool priced, string? kind = null)
    {
        double kindMult = kind switch
        {
            "Consumable" => Math.Max(0, O.ConsumableWeight),
            "Social Frame" or "Portrait" => Math.Max(0, O.PortraitWeight),
            _ => 1.0,
        };
        if (kindMult <= 0) return 0;
        double w = Math.Max(1, weight) * 100 * kindMult;
        if (priced && B.PriceWeights)
        {
            int effectiveValue = value > 0 ? value : 150;
            w *= Math.Pow(100.0 / (100 + effectiveValue), Math.Max(0, B.PriceStrength));
        }
        return Math.Max(1, (int)Math.Round(w));
    }

    string NameOf(int code) => code >= HideoutCode
        ? _hideoutByRow.TryGetValue(code - HideoutCode, out var h) ? h.Name + " (hideout)" : "a hideout"
        : code > 0 && code <= _cosmetics.Count ? _cosmetics[code - 1].Name : "a cosmetic";

    void Drops(DropRoll d)
    {
        if (!_c.Enabled || _cosmetics.Count == 0) return;
        var player = d.Player;
        var rng = Random.Shared;
        double quantity = Math.Max(0, d.Quantity);
        if (Targeting)
            foreach (var (source, oneIn) in SourcesFor(player, d.Monster))
            {
                if (rng.NextDouble() * oneIn >= quantity) continue;
                int code = PickFrom(player, source.Id, T.OnlyNew, rng);
                if (code == 0) continue;
                _ = Task.Run(() => UnlockCode(player, code, $"from {source.Label}"));
            }
        if (Boxes)
        {
            int oneIn = d.Monster.Rarity switch { MonsterRarity.Unique => B.Bosses, MonsterRarity.Rare => B.Rare, MonsterRarity.Magic => B.Magic, _ => B.Normal };
            if (oneIn > 0 && rng.NextDouble() * oneIn < quantity)
            {
                int code = PickFrom(player, null, B.OnlyNew, rng, hideouts: B.Hideouts, priced: true);
                if (code != 0) _ = Task.Run(() => UnlockCode(player, code, $"from {d.Monster.Name}"));
            }
        }
    }

    async Task UnlockCode(Player player, int code, string how)
    {
        try
        {
            if (code >= HideoutCode && _hideoutByRow.TryGetValue(code - HideoutCode, out var h)) await Unlock(player, h, how);
            else if (code > 0 && code <= _cosmetics.Count) await Unlock(player, _cosmetics[code - 1], how);
        }
        catch (Exception e) { _log($"unlock failed: {e.Message}"); }
    }

    void Chests(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        if (!_c.Enabled || !kind.EndsWith("strongbox", StringComparison.Ordinal)) return;
        var rng = Random.Shared;
        if (Targeting && T.Strongbox > 0 && rng.Next(Math.Max(1, (int)(T.Strongbox / Multiplier("strongboxes")))) == 0)
        {
            int code = PickFrom(player, "strongboxes", T.OnlyNew, rng);
            if (code == 0) code = PickFrom(player, TilesetHere(player), T.OnlyNew, rng);
            if (code != 0) _ = Task.Run(() => UnlockCode(player, code, "from a strongbox"));
        }
        if (Boxes && B.Strongbox > 0 && rng.Next(B.Strongbox) == 0)
        {
            int code = PickFrom(player, null, B.OnlyNew, rng, hideouts: B.Hideouts, priced: true);
            if (code != 0) _ = Task.Run(() => UnlockCode(player, code, "from a strongbox"));
        }
    }

    /// <summary>The tileset of the area the player is in (a strongbox there falls back to it).</summary>
    string? TilesetHere(Player player)
    {
        string areaId = AreaId(player), areaName = AreaName(player);
        return _sources.FirstOrDefault(s => s.Kind == "area" && s.Id != "delve"
            && s.Match.Any(m => areaId.Contains(m, StringComparison.OrdinalIgnoreCase) || areaName.Contains(m, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    // ---- /cosmetics ----

    async Task Command(Player player, string[] args)
    {
        var who = Program.PlayerOf(player);
        string what = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        string rest = string.Join(' ', args.Skip(1));
        var save = SaveOf(player);
        switch (what)
        {
            case "":
            {
                int lockable, owned, hl, ho;
                lock (save)
                {
                    lockable = _cosmetics.Count(c => !Free(c));
                    owned = _cosmetics.Count(c => !Free(c) && save.Cosmetics.Contains(c.Hash));
                    hl = _hideouts.Count(Locked);
                    ho = _hideouts.Count(h => Locked(h) && save.Hideouts.Contains(h.Row));
                }
                await who.Tell($"Cosmetic Drops ({(_c.Enabled ? _c.Mode : "off")}): {owned} of {lockable} cosmetics, {ho} of {hl} hideouts. /cosmetics where <name> tells where one drops.");
                return;
            }
            case "where":
            {
                var hits = _cosmetics.Where(c => c.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
                var hh = _hideouts.Where(h => h.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
                if (rest.Length == 0 || hits.Count + hh.Count == 0) { await who.Tell("No cosmetic or hideout by that name."); return; }
                foreach (var c in hits)
                    await who.Tell($"{c.Name} ({c.Kind}): {(Free(c) ? "always owned" : SourceById(SourceOf(c) ?? "")?.Label ?? "nowhere")}{(save.Cosmetics.Contains(c.Hash) ? ", owned" : "")}");
                foreach (var h in hh)
                    await who.Tell($"{h.Name} (hideout): {(Locked(h) ? SourceById(Resolve(h.Source) ?? "")?.Label ?? "nowhere" : "always owned")}{(save.Hideouts.Contains(h.Row) ? ", owned" : "")}");
                return;
            }
            case "sources":
            {
                var counts = _cosmetics.Where(Droppable).GroupBy(c => SourceOf(c) ?? "").ToDictionary(g => g.Key, g => g.Count());
                await who.Tell("Cosmetic Drops sources (id: cosmetics): " + string.Join(", ", _sources.Where(s => counts.ContainsKey(s.Id))
                    .Select(s => $"{s.Id} {counts[s.Id]}")));
                return;
            }
            case "source" or "missing":
            {
                string id = rest.Length > 0 ? rest.ToLowerInvariant() : what == "missing" ? TilesetHere(player) ?? "" : "";
                var list = _cosmetics.Where(c => Droppable(c) && (id.Length == 0 || SourceOf(c) == id)).ToList();
                List<Cosmetic> missing;
                lock (save) missing = [.. list.Where(c => !save.Cosmetics.Contains(c.Hash))];
                await who.Tell($"{(id.Length > 0 ? SourceById(id)?.Label ?? id : "Everywhere")}: {list.Count - missing.Count} of {list.Count} owned. Missing: " +
                    string.Join(", ", missing.Take(15).Select(c => c.Name)) + (missing.Count > 15 ? $" and {missing.Count - 15} more" : ""));
                return;
            }
            case "owned":
            {
                List<string> names;
                lock (save) names = [.. _cosmetics.Where(c => save.Cosmetics.Contains(c.Hash) && c.Name.Contains(rest, StringComparison.OrdinalIgnoreCase)).Select(c => c.Name)];
                await who.Tell($"{names.Count} owned{(rest.Length > 0 ? $" like \"{rest}\"" : "")}: " + string.Join(", ", names.Take(25)) + (names.Count > 25 ? " ..." : ""));
                return;
            }
        }
        if (!_c.TestCommands) { await who.Tell("Test commands are off in Cosmetic Drops' settings."); return; }
        switch (what)
        {
            case "give" or "unlock" when rest.Equals("all", StringComparison.OrdinalIgnoreCase):
                lock (save) { foreach (var c in _cosmetics) save.Cosmetics.Add(c.Hash); foreach (var h in _hideouts) save.Hideouts.Add(h.Row); }
                Write(player);
                await who.Tell("Every cosmetic and hideout unlocked. Change area (or log in again) to see all of them.");
                return;
            case "lock" when rest.Equals("all", StringComparison.OrdinalIgnoreCase):
                lock (save) { save.Cosmetics.Clear(); save.Hideouts.Clear(); }
                Write(player);
                player.Character.WornCosmetics = null;
                await Game.SendWornCosmetics(player, "cosmetics locked");
                await who.Tell("Every cosmetic and hideout locked again. Log in again to clear the panels.");
                return;
            case "give" or "unlock" or "lock":
            {
                int code = Find(rest);
                if (code == 0) { await who.Tell("No cosmetic or hideout by that name (/cosmetics where <name>)."); return; }
                if (what == "lock")
                {
                    lock (save) { if (code >= HideoutCode) save.Hideouts.Remove(code - HideoutCode); else save.Cosmetics.Remove(_cosmetics[code - 1].Hash); }
                    Write(player);
                    player.Character.WornCosmetics = null;
                    await Game.SendWornCosmetics(player, "cosmetic locked");
                    await who.Tell($"Locked again: {NameOf(code)}.");
                    return;
                }
                await UnlockCode(player, code, "a test command");
                return;
            }
            case "roll" or "cache":
            {
                int n = Math.Clamp(int.TryParse(rest, out int k) ? k : 1, 1, 20);
                int unlocked = 0;
                for (int i = 0; i < n; i++)
                {
                    int code = PickFrom(player, null, B.OnlyNew, Random.Shared, hideouts: B.Hideouts, priced: true);
                    if (code == 0) break;
                    await UnlockCode(player, code, "a random roll");
                    unlocked++;
                }
                if (unlocked == 0) await who.Tell("You already own every cosmetic this can unlock.");
                return;
            }
        }
        await who.Tell("/cosmetics | where <name> | sources | source <id> | missing [source] | owned [words] | give <name>|all | roll [n] | lock <name>|all");
    }

    int Find(string name)
    {
        if (name.Length == 0) return 0;
        var c = _cosmetics.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? _cosmetics.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (c is not null) return c.Index + 1;
        var h = _hideouts.FirstOrDefault(x => x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return h is null ? 0 : HideoutCode + h.Row;
    }
}
