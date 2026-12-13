using GameServer.Storage;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.SpectreManager;

/// <summary>Remembers every monster type the player raises as a spectre, corpse-item spectres included, and lays a
/// spectral corpse of a chosen one at the player's feet (/spectres), to raise again with the player's own gem.</summary>
public sealed class SpectreManagerMod : IMod, IDisposable
{
    sealed record Choices(string Scope);

    const string LibraryKey = "spectremanager.spectres";
    const string ImportedKey = "spectremanager.imported";
    // Stored corpse items, by monster type: a JSON object of counts, beside the library.
    const string ItemsKey = "spectremanager.items";
    const string FavoritesKey = "spectremanager.favorites"; // JSON list of monster types, shown first
    // The character's own scope choice (window settings, /spectres scope); without one the mod setting applies.
    const string ScopeKey = "spectremanager.scope";
    // The game's own bank of recently raised spectres (Summons.cs), a list of MonsterVarieties ids: imported once per character.
    const string GameBankKey = "Game.SpectreBank";
    const double CheckSeconds = 1;

    static readonly Lock Gate = new();
    string _defaultScope = SpectreBook.CharacterScope;
    readonly NativeBridgeProtocol _bridge = new();
    // Per player: seconds since the last check, and the spectres (summon ids) seen alive then.
    readonly Dictionary<Player, (double Since, HashSet<uint> Seen)> _watch = new(ReferenceEqualityComparer.Instance);
    // Per player: Raise Spectre's limit (0: no usable gem) and whether in town, as last sent.
    readonly Dictionary<Player, (int Limit, bool Town)> _raise = new(ReferenceEqualityComparer.Instance);

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _defaultScope = mod.Settings<Choices>().Scope;
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => Check(player, seconds) ? Push(player) : Task.CompletedTask));
        GameEvents.Command(id, "spectres",
            "/spectres [filter] lists the library; /spectres <number or name> spawns that spectre's corpse at your feet; /spectres forget <number>; /spectres fav <number> lists it first (again: not); /spectres scope character|account; /spectres panel opens the window (LECE)",
            (player, args) => Run(player, args));
        // The client half (LECE): its panel talks over the host ruleset channel.
        GameEvents.Packet(InstanceRulesets.ActionId).Add(id, (player, message) => _bridge.TryHandleRulesetActionAsync(player, message, OnRequest));
        GameEvents.CorpseRaisable.Add(id, (player, corpse, _) =>
        {
            lock (Gate)
                return _owners.TryGetValue(corpse, out var owner) && !ReferenceEquals(player, owner) ? false : null;
        });
        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.Remove(player);
            // Corpses laid and not raised stay behind: used up, so their items are back for next time.
            lock (Gate)
            {
                foreach (var l in _laid.GetValueOrDefault(player, []))
                {
                    l.Corpse.CorpseConsumed = true;
                    _owners.Remove(l.Corpse);
                }
                _saves.Remove(player);
                _placing.Remove(player);
                _laid.Remove(player);
                _watch.Remove(player);
                _raise.Remove(player);
            }
            return Task.CompletedTask;
        });
    }

    readonly Dictionary<Player, (Guid Account, string League, string Owner, SpectreSave File)> _saves = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<SpawnedMonster, Player> _owners = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<Player> _placing = new(ReferenceEqualityComparer.Instance);
    volatile bool _disposed;

    T Edit<T>(Player player, Func<ISavedData, ISavedData, string, T> edit)
    {
        (Guid Account, string League, string Owner, SpectreSave File) save;
        lock (Gate)
        {
            if (!_saves.TryGetValue(player, out save))
            {
                if (player.Character.Id is not { } id || new SqliteAccountStore(Saves.Db).GetCharacter(id) is not { } record)
                    throw new InvalidOperationException("No account for spectre library.");
                string league = player.Character.League ?? "Standard";
                var file = _saves.Values.FirstOrDefault(v => v.Account == record.AccountId && v.League == league).File
                    ?? new SpectreSave(record.AccountId, league);
                _saves[player] = save = (record.AccountId, league, id.ToString("N"), file);
            }
        }
        return save.File.Update(save.Owner, (character, account) => edit(character, account, save.Owner));
    }

    bool Shared(Player player) => Edit(player, (character, _, _) => SpectreBook.IsShared(character.Get(ScopeKey), _defaultScope));

    T Store<T>(Player player, Func<ISavedData, bool, string, T> edit) => Edit(player, (character, account, owner) =>
    {
        bool shared = SpectreBook.IsShared(character.Get(ScopeKey), _defaultScope);
        if (shared) SpectreBook.Join(character, account, owner, IsItemSpectre);
        else SpectreBook.Leave(character, account, owner);
        var store = shared ? account : character;
        string imported = ImportedKey + (shared ? ".account" : "");
        if (character.Get(imported) is null)
        {
            var known = Read(CharacterSaves.ModuleData(Program.CharacterName(player), GameBankKey));
            if (shared) known = [.. Read(character.Get(LibraryKey)), .. known];
            store.Change(LibraryKey, json => SpectreBook.Merge(json, known));
            character.Change(imported, _ => "1");
        }
        return edit(store, shared, owner);
    });

    /// <summary>The character's choice of library: its own, or the account's in this league. Each keeps its spectres.</summary>
    string SetScope(Player player, string value)
    {
        if (SpectreBook.ParseScope(value) is not { } scope) return "Usage: /spectres scope character|account";
        Edit(player, (character, _, _) => character.Change(ScopeKey, _ => scope));
        Store(player, (_, _, _) => true);
        return $"The spectre library is now shared by {ScopeText(player)}.";
    }

    static List<string> Read(string? json) => SpectreBook.Read(json);

    /// <summary>The library, newest first. The first time a character uses it, the character's game bank is merged in,
    /// and with the account scope also the character's own library (from the character scope).</summary>
    List<string> Library(Player player) => Store(player, (store, _, _) => Read(store.Get(LibraryKey)));

    void Remember(Player player, string variety) => Store(player, (store, _, _) =>
        store.Change(LibraryKey, json => SpectreBook.Remember(json, variety)));

    // ---- corpse-item spectres: the library keeps the items themselves ----
    // Raising a spectre from a real corpse item stores that item (count + 1). Laying one takes a stored item out until
    // its spectre is gone, or until its corpse is used or left behind unraised: one item, one spectre, nothing lost.

    /// <summary>A corpse this mod laid from a stored item, not raised yet.</summary>
    sealed record Laid(string Variety, object Instance, SpawnedMonster Corpse);

    readonly Dictionary<Player, List<Laid>> _laid = new(ReferenceEqualityComparer.Instance);

    static bool IsItemSpectre(string varietyId) =>
        Monsters.Find(varietyId) is { } variety && IsItemisedCorpseBody(variety);

    Dictionary<string, int> Stored(Player player) => Store(player, (store, shared, _) =>
        shared ? SpectreBook.SharedStored(store) : SpectreBook.ReadStored(store.Get(ItemsKey)) ?? []);

    void ChangeStored(Player player, string variety, int delta) => Store(player, (store, shared, owner) =>
    {
        if (shared) SpectreBook.ChangeSharedStored(store, owner, variety, delta);
        else store.Change(ItemsKey, json => SpectreBook.ChangeStored(SpectreBook.ReadStored(json) ?? [], variety, delta));
        return true;
    });

    // Snapshot once per list or placement. Other characters can keep a spectre across logout.
    Dictionary<string, int>? InUse(Player player)
    {
        bool shared = Shared(player);
        (Guid Account, string League, string Owner, SpectreSave File) save;
        Dictionary<string, Player> online;
        lock (Gate)
        {
            if (!_saves.TryGetValue(player, out save)) return null;
            online = [];
            foreach (var (current, data) in _saves)
                if (data.File == save.File && !online.TryAdd(data.Owner, current)) return null;
        }

        string[] Live(Player current)
        {
            var fighters = current.Summons.Fighters.Values.Where(f => f.Definition.Kind == "Spectre")
                .Select(f => f.Monster.Variety?.Id).OfType<string>().ToArray();
            lock (Gate) return [.. fighters, .. _laid.GetValueOrDefault(current, []).Select(l => l.Variety)];
        }

        try
        {
            Dictionary<string, int> used = [];
            if (shared || save.File.Update(save.Owner, (c, _) => c.Get(ImportedKey + ".account") is not null))
            {
                foreach (var other in new SqliteAccountStore(Saves.Db).CharactersOf(save.Account))
                {
                    string owner = other.Id.ToString("N");
                    if (owner == save.Owner || other.League != save.League) continue;
                    var personal = save.File.Update(owner, (c, _) => c.Get(ImportedKey + ".account") is null
                        ? null : SpectreBook.ReadStored(c.Get(ItemsKey)) ?? []);
                    if (personal is null) continue;
                    var varieties = online.TryGetValue(owner, out var current) && current.Summons.Restored
                        ? Live(current) : SpectreBook.SavedVarieties(CharacterSaves.ModuleData(other.Name, "Game.SummonedMinions"));
                    SpectreBook.ReserveBorrowed(used, varieties, personal);
                }
                if (!shared)
                {
                    var pool = save.File.Update(save.Owner, (_, account) => SpectreBook.SharedStored(account));
                    foreach (string variety in used.Keys)
                        used[variety] = Math.Max(0, used[variety] - pool.GetValueOrDefault(variety));
                }
            }
            var own = player.Summons.Restored ? Live(player)
                : SpectreBook.SavedVarieties(CharacterSaves.ModuleData(Program.CharacterName(player), "Game.SummonedMinions"));
            SpectreBook.ReserveBorrowed(used, own, []);
            return used;
        }
        catch (InvalidOperationException) { return null; } // roster changed while being read
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Records newly raised spectres and settles laid corpses; true when the library changed.</summary>
    bool Check(Player player, double seconds)
    {
        HashSet<uint> seen;
        bool first;
        lock (Gate)
        {
            var (since, last) = _watch.GetValueOrDefault(player, (0, null!));
            if (_disposed || player.LeavingArea || player.Closed) return false;
            since += seconds;
            _watch[player] = (since >= CheckSeconds ? 0 : since, last);
            if (last is not null && since < CheckSeconds) return false;
            first = last is null;
            seen = last ?? [];
        }
        (uint Id, string Variety, bool Carried)[] raised;
        try
        {
            raised = [.. player.Summons.Fighters.Where(f => f.Value.Definition.Kind == "Spectre" && f.Value.Monster.Variety?.Id is not null)
                .Select(f => (f.Key, f.Value.Monster.Variety!.Id, f.Value.RestoredInArea))];
        }
        catch (InvalidOperationException) { return false; }   // changed while read: the next check sees it
        // Only newly raised spectres, not ones carried into this area: one forgotten while it still stands stays forgotten.
        var freshRaised = raised.Where(r => !r.Carried && !seen.Contains(r.Id)).Select(r => r.Variety).ToList();
        lock (Gate)
        {
            if (!_watch.TryGetValue(player, out var watch)) return false;
            _watch[player] = (watch.Since, [.. raised.Select(r => r.Id)]);
        }
        // The first look (after login or a mod reload) only learns what already stands: not raised now, not counted twice.
        if (first) return false;

        // A spectre gone (died, unsummoned, replaced) can free a stored item, and the Summoned tab lists them all.
        bool roster = !seen.SetEquals(raised.Select(r => r.Id));
        // Raise Spectre socketed or not, its limit, entering or leaving town: the Raise buttons follow.
        var raise = (RaiseSkill(player)?.Limit ?? 0, InTown(player));
        bool raiseChanged;
        lock (Gate) { raiseChanged = _raise.GetValueOrDefault(player) != raise; _raise[player] = raise; }
        bool changed = SettleLaid(player, freshRaised) | roster | raiseChanged;
        var fresh = freshRaised.Distinct().ToList();
        if (fresh.Count == 0) return changed;
        var library = Library(player);
        var added = fresh.Where(variety => !library.Contains(variety, StringComparer.Ordinal)).ToList();
        foreach (string variety in added) Remember(player, variety);
        return changed || added.Count > 0;
    }

    /// <summary>A new corpse-item spectre comes from one of our laid corpses (now used) or from a real item (stored, + 1).
    /// A laid corpse used otherwise, or left behind in another area, returns its item (that corpse is used up).</summary>
    bool SettleLaid(Player player, List<string> freshRaised)
    {
        var items = freshRaised.Where(IsItemSpectre).ToList();
        var stored = new List<string>();
        bool changed = false;
        // The list is edited in place under the lock, so a corpse laid meanwhile (LayCorpse) is never dropped.
        lock (Gate)
        {
            if (!_laid.TryGetValue(player, out var laid)) laid = [];
            foreach (string variety in items)
            {
                int mine = laid.FindIndex(l => l.Variety == variety && ReferenceEquals(l.Instance, player.Instance) && l.Corpse.CorpseConsumed);
                if (mine >= 0) { _owners.Remove(laid[mine].Corpse); laid.RemoveAt(mine); }
                else stored.Add(variety);
            }
            foreach (var l in laid.ToList())
            {
                bool here = ReferenceEquals(l.Instance, player.Instance);
                if (here && !l.Corpse.CorpseConsumed) continue;
                // Left unraised in another area: used up there so it cannot be raised later for a second spectre.
                if (!here) l.Corpse.CorpseConsumed = true;
                _owners.Remove(l.Corpse);
                laid.Remove(l);
                changed = true;
            }
        }
        foreach (string variety in stored) ChangeStored(player, variety, +1);
        return changed || stored.Count > 0;
    }

    /// <summary>Unload (/mod_reload, /mod_disable): corpses laid and not raised are used up, as when their player leaves,
    /// so none can be raised later for a second spectre from one stored item.</summary>
    public void Dispose()
    {
        lock (Gate)
        {
            foreach (var l in _laid.Values.SelectMany(l => l)) l.Corpse.CorpseConsumed = true;
            _disposed = true;
            _laid.Clear();
            _owners.Clear();
            _placing.Clear();
            _watch.Clear();
            _raise.Clear();
            _saves.Clear();
        }
    }

    /// <summary>The library numbered as /spectres shows it. Two types with one name (a Savage Crab of the Coast and
    /// another) show their type to tell them apart.</summary>
    List<(int Number, string Variety, string Name, bool Item, int Stored, int Available, bool Favorite)> Entries(Player player)
    {
        var favorites = Store(player, (store, _, _) => Read(store.Get(FavoritesKey))).ToHashSet(StringComparer.Ordinal);
        var all = Library(player);
        var library = SpectreBook.Ordered(all, favorites);
        var stored = Stored(player);
        var used = stored.Count == 0 ? null : InUse(player);
        var names = SpectreBook.Names(library, variety => Monsters.Find(variety)?.Name ?? variety);
        return [.. library.Select((variety, i) =>
        {
            bool item = IsItemSpectre(variety);
            int count = item ? stored.GetValueOrDefault(variety) : 0;
            return (i + 1, variety, names[i], item, count, item && used is not null ? Math.Max(0, count - used.GetValueOrDefault(variety)) : 0, favorites.Contains(variety));
        })];
    }

    static string Describe((int Number, string Variety, string Name, bool Item, int Stored, int Available, bool Favorite) e) =>
        SpectreBook.Describe(e.Number, e.Name, e.Item, e.Stored, e.Available, e.Favorite);

    string Forget(Player player, int number)
    {
        var entries = Entries(player);
        if (number < 1 || number > entries.Count) return $"Usage: /spectres forget <number from 1 to {entries.Count}>";
        var gone = entries[number - 1];
        Store(player, (store, shared, owner) =>
        {
            store.Change(LibraryKey, json => SpectreBook.Without(json, gone.Variety));
            if (gone.Favorite) store.Change(FavoritesKey, json => SpectreBook.Without(json, gone.Variety));
            if (gone.Item && gone.Stored > 0)
            {
                if (shared) SpectreBook.ChangeSharedStored(store, owner, gone.Variety, -gone.Stored);
                else store.Change(ItemsKey, json => SpectreBook.ChangeStored(SpectreBook.ReadStored(json) ?? [], gone.Variety, -gone.Stored));
            }
            return true;
        });
        if (!gone.Item || gone.Stored == 0) return $"Forgot {gone.Name}.";
        return $"Forgot {gone.Name} and its {gone.Stored} stored corpse item(s).";
    }

    string Favorite(Player player, int number)
    {
        var entries = Entries(player);
        if (number < 1 || number > entries.Count) return $"Usage: /spectres fav <number from 1 to {entries.Count}>";
        var e = entries[number - 1];
        Store(player, (store, _, _) => store.Change(FavoritesKey, json => SpectreBook.ToggleFavorite(json, e.Variety)));
        return e.Favorite ? $"{e.Name} is no longer a favorite." : $"{e.Name} is a favorite: it is listed first.";
    }

    string ScopeText(Player player) => Shared(player) ? "this account's characters in this league" : "this character";

    async Task Run(Player player, string[] args)
    {
        if (args.Length >= 1 && args[0].Equals("forget", StringComparison.OrdinalIgnoreCase))
        {
            await player.Commands!.Reply(args.Length == 2 && int.TryParse(args[1], out int n) ? Forget(player, n) : Forget(player, 0));
            await Push(player);
            return;
        }
        if (args.Length >= 1 && (args[0].Equals("fav", StringComparison.OrdinalIgnoreCase) || args[0].Equals("favorite", StringComparison.OrdinalIgnoreCase)))
        {
            await player.Commands!.Reply(args.Length == 2 && int.TryParse(args[1], out int n) ? Favorite(player, n) : Favorite(player, 0));
            await Push(player);
            return;
        }
        if (args.Length >= 1 && args[0].Equals("scope", StringComparison.OrdinalIgnoreCase))
        {
            await player.Commands!.Reply(args.Length == 2 ? SetScope(player, args[1])
                : $"The spectre library is shared by {ScopeText(player)}. /spectres scope character|account changes it.");
            await Push(player);
            return;
        }
        if (args.Length == 1 && args[0].Equals("panel", StringComparison.OrdinalIgnoreCase))
        {
            if (_bridge.IsPluginReady(player)) await _bridge.SendStateAsync(player, State(player, "", openPanel: true));
            else await player.Commands!.Reply("The panel needs the Spectre Manager client half (LECE); /spectres works without it.");
            return;
        }

        var entries = Entries(player);
        string query = string.Join(' ', args).Trim();
        if (int.TryParse(query, out int index))
        {
            if (index < 1 || index > entries.Count) { await player.Commands!.Reply($"The library has {entries.Count} spectre(s)."); return; }
            await player.Commands!.Reply(await Lay(player, entries[index - 1].Variety));
            return;
        }

        var shown = entries.Where(e => query.Length == 0 || e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || e.Variety.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (query.Length > 0 && shown.Count == 1) { await player.Commands!.Reply(await Lay(player, shown[0].Variety)); return; }
        if (entries.Count == 0) { await player.Commands!.Reply("The spectre library is empty: raise a spectre to add it."); return; }
        if (shown.Count == 0) { await player.Commands!.Reply($"No spectre in the library matches \"{query}\"."); return; }
        await player.Commands!.Reply(SpectreBook.ListReply($"Spectre library ({ScopeText(player)}), /spectres <number> spawns one: ",
            [.. shown.Select(Describe)]));
    }

    SpectreManagerState State(Player player, string message, bool openPanel = false)
    {
        var entries = Entries(player);
        var summoned = Summoned(player).Select(s =>
        {
            var e = entries.FirstOrDefault(e => e.Variety == s.Variety);
            return new SpectreManagerSummon(s.Id, e.Name ?? Monsters.Find(s.Variety)?.Name ?? s.Variety,
                Monsters.Find(s.Variety)?.AnimatedObject ?? "", e.Number, e.Favorite);
        }).ToList();
        int limit = RaiseSkill(player)?.Limit ?? 0;
        return new([.. entries.Select(e => new SpectreManagerEntry(e.Number, e.Name, e.Item, e.Stored, e.Available, Monsters.Find(e.Variety)?.AnimatedObject ?? "", e.Favorite, e.Variety))],
            ScopeText(player), message, openPanel, summoned, limit > 0 && !InTown(player) && player.PlayerLife > 0, limit, Shared(player));
    }

    /// <summary>The player's spectres standing now, oldest first (not their own summons, nor ones waiting to re-form).</summary>
    static List<(uint Id, string Variety)> Summoned(Player player)
    {
        try
        {
            var fighters = player.Summons.Fighters;
            return [.. fighters.Values
                .Where(f => f.Definition.Kind == "Spectre" && f.Monster.Variety?.Id is not null && !f.Monster.Dead
                    && (f.Monster.SummonerId is not { } parent || !fighters.ContainsKey(parent)))
                .OrderBy(f => f.SummonedAt)
                .Select(f => (f.Id, f.Monster.Variety!.Id))];
        }
        catch (InvalidOperationException) { return []; }   // changed while read: the next push has it
    }

    /// <summary>The socketed Raise Spectre the player can cast, and how many spectres it allows; null when none.</summary>
    static (ushort Id, int Limit)? RaiseSkill(Player player)
    {
        foreach (var g in GemSkillEffects(player))
        {
            if (SummonData.Find(SkillsFor(player).EffectId(g.Effect)) is not { Family: "Spectre" } definition) continue;
            var gem = SupportedSkill(player, g.Id);
            if (!gem.RequirementsMet || GemSkillInstanceDisabled(player, g.Effect, g.Id) is not null) continue;
            int limit = SummonLimit(player, definition, gem);
            if (limit > 0) return (g.Id, limit);
        }
        return null;
    }

    /// <summary>Lays the corpse and casts the player's Raise Spectre on it, as a click on the corpse would. At the limit,
    /// <paramref name="replace"/> (a summoned spectre the player chose) goes first; without one the window asks.</summary>
    async Task<string> Raise(Player player, string varietyId, uint replace)
    {
        if (RaiseSkill(player) is not { } skill) return "Raise Spectre is not socketed in a usable item (or its requirements are not met).";
        if (InTown(player) || player.PlayerLife <= 0) return "Spectres can be raised only outside town, while alive.";
        var summoned = Summoned(player);
        if (SpectreBook.LimitRefusal(summoned.Count, skill.Limit, replace) is { } wait) return wait;
        if (replace != 0 && (summoned.Count < skill.Limit || !summoned.Any(s => s.Id == replace)))
            return "The summoned spectres changed. Choose a replacement again.";
        var (message, corpse) = await LayCorpse(player, varietyId);
        if (corpse == 0 || _disposed || player.Closed || player.LeavingArea) return message;
        if (replace != 0 && !Unsummon(player, replace))
            return "The spectre to replace is gone. The corpse is at your feet.";
        await OnUseObject(player, new InstanceTransfer.UseSkillOnObject(corpse, skill.Id, 0, 0x0408), AreaTime(player));
        return "";
    }

    /// <summary>Unsummons a spectre as the game does when one goes past the limit (its death effects included).</summary>
    static bool Unsummon(Player player, uint id)
    {
        using (ProjectileMutation(player, advance: false))
        {
            if (!player.Summons.Fighters.TryGetValue(id, out var fighter) || fighter.Definition.Kind != "Spectre"
                || fighter.Monster.Dead || fighter.Monster.SummonerId is { } parent && player.Summons.Fighters.ContainsKey(parent)) return false;
            RetireSummonWithDeathEffectsLocked(player, fighter, AreaTime(player));
        }
        SaveSummons(player);
        return true;
    }

    /// <summary>Keeps an open panel current.</summary>
    Task Push(Player player, string message = "") =>
        _bridge.IsPluginReady(player) ? _bridge.SendStateAsync(player, State(player, message)) : Task.CompletedTask;

    /// <summary>The panel's buttons: list, lay, forget or favorite by number; the result goes to chat, the library to the panel.</summary>
    async Task OnRequest(Player player, SpectreManagerRequest request)
    {
        var entries = Entries(player);
        // The panel's page can be older than the library (a favorite or a new spectre reorders it): its monster type
        // finds the card's spectre wherever it is now (0: gone).
        if (request.Variety.Length > 0) request = request with { Number = entries.FindIndex(e => e.Variety == request.Variety) + 1 };
        if (request.Action == SpectreManagerProtocol.Info)
        {
            await SendInfo(player, request, entries);
            return;
        }
        bool known = request.Number >= 1 && request.Number <= entries.Count;
        string message = request.Action switch
        {
            SpectreManagerProtocol.Unsummon => Unsummon(player, request.Id) ? "" : "That spectre is no longer summoned.",
            SpectreManagerProtocol.Scope => SetScope(player, request.Value),
            SpectreManagerProtocol.Lay or SpectreManagerProtocol.Raise or SpectreManagerProtocol.Forget or SpectreManagerProtocol.Favorite
                when !known => "That spectre is no longer in the library.",
            SpectreManagerProtocol.Lay => await Lay(player, entries[request.Number - 1].Variety),
            SpectreManagerProtocol.Raise => await Raise(player, entries[request.Number - 1].Variety, request.Replace),
            SpectreManagerProtocol.Forget => Forget(player, request.Number),
            SpectreManagerProtocol.Favorite => Favorite(player, request.Number),
            _ => "",
        };
        if (message.Length > 0 && player.Commands is { } commands) await commands.Reply(message);
        await _bridge.SendStateAsync(player, State(player, ""));
    }

    /// <summary>The info window of a summoned spectre (<see cref="SpectreManagerRequest.Id"/>) or a library one (Number).
    /// Always answers: the client's popup waits for it.</summary>
    async Task SendInfo(Player player, SpectreManagerRequest request,
        List<(int Number, string Variety, string Name, bool Item, int Stored, int Available, bool Favorite)> entries)
    {
        SpectreManagerInfo info;
        try
        {
            if (request.Id != 0)
            {
                string? variety = Summoned(player).FirstOrDefault(s => s.Id == request.Id).Variety;
                string name = entries.FirstOrDefault(e => e.Variety == variety).Name ?? (variety is null ? "" : Monsters.Find(variety)?.Name ?? variety);
                info = (variety is null ? null : SpectreReport.Summoned(player, request.Id, name))
                    ?? Unavailable("That spectre is no longer summoned.");
            }
            else if (request.Number >= 1 && request.Number <= entries.Count)
            {
                var e = entries[request.Number - 1];
                info = SpectreReport.Library(player, e.Variety, e.Name, RaiseSkill(player)?.Id, e.Item);
            }
            else info = Unavailable("That spectre is no longer in the library.");
        }
        catch (Exception)
        {
            info = Unavailable("Could not calculate this spectre's stats.");
        }
        await _bridge.SendInfoAsync(player, info);

        static SpectreManagerInfo Unavailable(string why) => new("Spectre", why, [], [], []);
    }

    async Task<string> Lay(Player player, string varietyId) => (await LayCorpse(player, varietyId)).Message;

    /// <summary>Lays a spectral corpse at the player's feet: the result line, and the corpse's id (0: none laid).</summary>
    async Task<(string Message, uint Id)> LayCorpse(Player player, string varietyId)
    {
        lock (Gate)
        {
            if (_disposed || player.Closed || player.LeavingArea || !_saves.TryGetValue(player, out var save)
                || _placing.Any(p => _saves.TryGetValue(p, out var pending) && pending.File == save.File)
                || !_placing.Add(player))
                return ("Cannot place another corpse right now.", 0);
        }
        try { return await Place(player, varietyId); }
        finally { lock (Gate) _placing.Remove(player); }
    }

    async Task<(string Message, uint Id)> Place(Player player, string varietyId)
    {
        if (Monsters.Find(varietyId) is not { Supported: true } variety) return ($"{varietyId} is not a monster this server can place.", 0);
        if (InTown(player) || player.PlayerLife <= 0) return ("Spectral corpses can be spawned only outside town, while alive.", 0);

        bool item = IsItemSpectre(varietyId);
        if (item)
        {
            if (!player.Summons.Restored) return ("Wait for your spectres to return.", 0);
            if (SpectreBook.ItemRefusal(variety.Name, Stored(player).GetValueOrDefault(varietyId), InUse(player)?.GetValueOrDefault(varietyId) ?? int.MaxValue) is { } refusal)
                return (refusal, 0);
        }

        lock (Gate)
            if (_laid.TryGetValue(player, out var existing) && existing.Count >= 32)
                return ("Use an existing corpse before placing more.", 0);
        var at = NextToPlayer(player, bodySize: 0);
        byte level = (byte)Math.Clamp(InstancePacks(player)?.AreaLevel ?? 1, 1, 100);
        var instance = player.Instance;
        Func<bool> current = () => !_disposed && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && ReferenceEquals(instance, player.Instance) && player.Layout.WalkableFor(at.X, at.Y, 0);
        var area = player.Area;
        uint id = await PlaceSpectralCorpse(player, variety, at, level, current);
        if (id == 0) return ($"Could not spawn a {variety.Name} corpse here.", 0);
        if (!area.Monsters.TryGetValue(id, out var corpse)) return ("The corpse is no longer available.", 0);
        lock (Gate)
        {
            if (_disposed || !_placing.Contains(player) || !ReferenceEquals(instance, player.Instance))
            {
                corpse.CorpseConsumed = true;
                return ("The area changed.", 0);
            }
            _owners[corpse] = player;
            if (!_laid.TryGetValue(player, out var laid)) _laid[player] = laid = [];
            laid.Add(new(varietyId, instance, corpse));
        }
        return (item ? $"Spawned a spectral {variety.Name} corpse at your feet (one stored item in use until its spectre is gone)."
            : $"Spawned a spectral {variety.Name} corpse at your feet.", id);
    }
}
