using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Storage;
using CharacterRecord = GameServer.Core.Accounts.Character;

/// <summary>
/// Save states for testing and practice: a character and the stash are copied into the save database and put back on
/// request. A state is the character's whole save and account record, or every tab of the league's stash.
///
/// A character in game is not written over while its connection lives: the connection's own last save would undo it.
/// Loading the character being played ends the connection instead, and the state goes in at <see cref="GameEvents.CharacterAtRest"/>, after
/// that last save and before the character's next login reads it.
/// </summary>
public sealed class StateControlMod : IMod
{
    sealed record Choices(int FillAmount, int QuestPassivePoints);
    sealed record CharacterState(CharacterRecord Record, CharacterSaves.Save Save, DateTimeOffset At);
    sealed record StashState(AccountStash.Save Header, Dictionary<int, List<CharacterSaves.SavedPlacement>> Tabs, DateTimeOffset At);

    // The keys keep the mod's first name (Save States), so the states kept before the rename still load.
    const string CharacterKey = "mod/savestates/character/", StashKey = "mod/savestates/stash/", UndoKey = "mod/savestates/stash-undo/";
    const int MostCharacters = 24;

    // The characters whose state goes in when they have left the game, by character id.
    // With when the load asked: CharacterAtRest does not run when the last save failed, so a state older than PendingFor
    // is dropped, not loaded at some later logout.
    readonly ConcurrentDictionary<Guid, (CharacterState State, DateTimeOffset Asked)> _pending = new();
    static readonly TimeSpan PendingFor = TimeSpan.FromMinutes(2);
    // The characters to rename once they have left the game (/scon rename_character), by character id.
    readonly ConcurrentDictionary<Guid, (string Name, DateTimeOffset Asked)> _renames = new();
    Choices _choices = new(1000, 24);
    Action<string> _log = _ => { };

    static SqliteAccountStore Accounts => new(Saves.Db);
    static JsonSerializerOptions Json => CharacterSaves.Opts;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _log = mod.Log;
        GameEvents.CharacterAtRest.Add(id, player =>
        {
            if (player.Character.Id is { } renamed && _renames.TryRemove(renamed, out var rename))
            {
                string old = Accounts.GetCharacter(renamed)?.Name ?? "?";
                if (DateTimeOffset.UtcNow - rename.Asked > PendingFor) _log($"{old}: not renamed to {rename.Name}: asked at {rename.Asked:u}, before its last save");
                else if (Accounts.FindCharacter(rename.Name) is { } taken && taken.Id != renamed) _log($"{old}: not renamed: {rename.Name} is taken");
                else if (!Accounts.RenameCharacter(renamed, rename.Name)) _log($"{old}: not renamed to {rename.Name}: the save database refused it");
                else { CharacterEquipmentState.Replaced(old); _log($"{old} is now {rename.Name}"); }
            }
            if (player.Character.Id is not { } character || !_pending.TryRemove(character, out var pending)) return Task.CompletedTask;
            var state = pending.State;
            if (DateTimeOffset.UtcNow - pending.Asked > PendingFor) _log($"{state.Record.Name}: state of {state.At:u} not loaded: the load was asked at {pending.Asked:u}, before its last save");
            else _log(Restore(state) is { } why ? $"{state.Record.Name}: not loaded at rest: {why}" : $"{state.Record.Name}: state of {state.At:u} loaded");
            return Task.CompletedTask;
        });
        GameEvents.CommandsBuilding.Add(id, AddCommands);
    }

    // Every command is /scon <what> [...]: the mod's own prefix first, so it never clashes with gm-commands or LocalExile.
    ChatCommands AddCommands(ChatCommands commands, Player player)
    {
        var subs = Subcommands(player);
        string usage = "/scon <command> (State Control). Commands: " + string.Join(" | ", subs.Values.Select(v => v.Usage))
            + ". A save name is letters, digits, _ and -; without one the name is \"default\".";
        return commands.Add("scon", usage, async args =>
        {
            if (args.Length == 0 || !subs.TryGetValue(args[0], out var sub))
            {
                await player.Commands!.Reply((args.Length == 0 ? "" : $"State Control: no command \"{args[0]}\". ") + usage);
                return;
            }
            await sub.Run(args[1..]);
        });
    }

    /// <summary>A save's name as typed: null when it has anything but letters, digits, _ and -, or is over 40 long.</summary>
    static string? SlotName(string[] args) => args.Length == 0 ? "default"
        : args.Length == 1 && args[0].Length is > 0 and <= 40 && args[0].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? args[0].ToLowerInvariant() : null;

    const string BadName = "State Control: a save name is one word of letters, digits, _ and -, at most 40 long.";

    Dictionary<string, (string Usage, Func<string[], Task> Run)> Subcommands(Player player) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["save_character"] = ("save_character [name] (keep this character as it is now under that name)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            // What waits in memory (experience, moved items) is written first: the state is the save as it is now.
            Program.SaveUnsavedProgressNow("save state");
            string? why = Saves.Atomically(() =>
            {
                if (StateOf(record) is not { } state) return "it has no save yet";
                Put(CharacterScope(record.AccountId), slot, JsonSerializer.Serialize(state, Json));
                return null;
            });
            _log($"{record.Name}: {(why is null ? $"state saved as {slot}" : "not saved: " + why)}");
            await player.Commands!.Reply(why is null ? $"State Control: {record.Name} saved as \"{slot}\". /scon load_character {slot} puts it back." : $"State Control: not saved: {why}.");
        }),
        ["load_character"] = ("load_character [name] (put the character saved under that name back as it was; if it is the one you play, you return to character selection)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            string? text = Get(CharacterScope(record.AccountId), slot)
                // A state kept before saves had names: the character's own, as "default".
                ?? (slot == "default" ? Saves.Db.GetMeta(CharacterKey + id.ToString("N")) : null);
            if (text is not { Length: > 0 } || JsonSerializer.Deserialize<CharacterState>(text, Json) is not { } state)
            { await player.Commands!.Reply($"State Control: no character is saved as \"{slot}\". {Listed("characters", CharacterScope(record.AccountId))}"); return; }
            await LoadCharacters(player, id, [state], $"\"{slot}\"");
        }),
        ["saveall_characters"] = ("saveall_characters [name] (keep every character of this account as it is now, as one set under that name)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            Program.SaveUnsavedProgressNow("save state");
            var saved = Saves.Atomically(() =>
            {
                var states = Accounts.CharactersOf(record.AccountId).Select(StateOf).OfType<CharacterState>().ToList();
                if (states.Count > 0) Put(SetScope(record.AccountId), slot, JsonSerializer.Serialize(states, Json));
                return states;
            });
            _log($"{record.Name}: {saved.Count} character(s) saved as set {slot}");
            await player.Commands!.Reply(saved.Count == 0 ? "State Control: no character of this account has a save yet."
                : $"State Control: {saved.Count} character(s) saved as \"{slot}\" ({string.Join(", ", saved.Select(c => c.Record.Name))}). /scon loadall_characters {slot} puts them back.");
        }),
        ["loadall_characters"] = ("loadall_characters [name] (put every character of the set saved under that name back; you return to character selection if yours is among them)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            List<CharacterState>? states = Get(SetScope(record.AccountId), slot) is { Length: > 0 } text ? JsonSerializer.Deserialize<List<CharacterState>>(text, Json) : null;
            if (states is null && slot == "default")
                // The states kept before saves had names: each character's own.
                states = [.. Accounts.CharactersOf(record.AccountId).Select(c => Saves.Db.GetMeta(CharacterKey + c.Id.ToString("N")))
                    .Where(t => t is { Length: > 0 }).Select(t => JsonSerializer.Deserialize<CharacterState>(t!, Json)).OfType<CharacterState>()];
            if (states is not { Count: > 0 })
            { await player.Commands!.Reply($"State Control: no set of characters is saved as \"{slot}\". {Listed("sets", SetScope(record.AccountId))}"); return; }
            await LoadCharacters(player, id, states, $"set \"{slot}\"");
        }),
        ["save_stash"] = ("save_stash [name] (keep every tab of this league's stash as it is now under that name)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            string key = StashOf(player);
            int items = Saves.Atomically(() =>
            {
                var state = ReadStash(key);
                if (state is null) return -1;
                Put(StashScope(key), slot, JsonSerializer.Serialize(state, Json));
                return Count(state);
            });
            _log($"stash {key}: {(items < 0 ? "nothing to save" : $"{items} item(s) saved as {slot}")}");
            await player.Commands!.Reply(items < 0 ? "State Control: the stash has not been opened yet: nothing to save."
                : $"State Control: stash saved as \"{slot}\" ({items} item(s)). /scon load_stash {slot} puts it back.");
        }),
        ["load_stash"] = ("load_stash [name] (put the stash saved under that name back; undo_stash brings back the one it replaces)", async args =>
        {
            if (SlotName(args) is not { } slot) { await player.Commands!.Reply(BadName); return; }
            string key = StashOf(player);
            string from = Get(StashScope(key), slot) is not null ? SlotKey(StashScope(key), slot) : slot == "default" ? StashKey + key : "";
            int? items = from.Length > 0 ? LoadStash(key, from, keepUndo: true) : null;
            if (items is not null) await ShowStashAgain(player);
            await player.Commands!.Reply(items is not null
                ? $"State Control: stash \"{slot}\" loaded ({items} item(s)); /scon undo_stash brings back the one it replaced."
                : $"State Control: no stash is saved as \"{slot}\". {Listed("stashes", StashScope(key))}");
        }),
        ["undo_stash"] = ("undo_stash (the stash as it was before the last load_stash, clear_stash, remove_tab or organise_stash)", async _ =>
        {
            string key = StashOf(player);
            int? undone = LoadStash(key, UndoKey + key, keepUndo: false);
            if (undone is not null) await ShowStashAgain(player);
            await player.Commands!.Reply(undone is not null
                ? $"State Control: the stash is as it was before ({undone} item(s))."
                : "State Control: nothing to undo.");
        }),
        ["list"] = ("list (the names of what is saved: characters, sets of characters, stashes)", async _ =>
        {
            string key = StashOf(player);
            Guid? account = player.Character.Id is { } id ? Accounts.GetCharacter(id)?.AccountId : null;
            await player.Commands!.Reply("State Control: " + (account is { } a ? Listed("characters", CharacterScope(a)) + " " + Listed("sets", SetScope(a)) + " " : "")
                + Listed("stashes", StashScope(key)));
        }),
        ["delete"] = ("delete character | set | stash <name> (forget one save)", async args =>
        {
            if (args.Length != 2 || SlotName(args[1..]) is not { } slot || args[0].ToLowerInvariant() is not ("character" or "set" or "stash") )
            { await player.Commands!.Reply("State Control: /scon delete character | set | stash <name>."); return; }
            Guid? account = player.Character.Id is { } id ? Accounts.GetCharacter(id)?.AccountId : null;
            string? scope = args[0].ToLowerInvariant() switch
            {
                "stash" => StashScope(StashOf(player)),
                "set" => account is { } a ? SetScope(a) : null,
                _ => account is { } a ? CharacterScope(a) : null,
            };
            bool gone = scope is not null && Saves.Atomically(() => Remove(scope, slot));
            await player.Commands!.Reply(gone ? $"State Control: {args[0].ToLowerInvariant()} \"{slot}\" forgotten." : $"State Control: no {args[0].ToLowerInvariant()} is saved as \"{slot}\".");
        }),
        ["clear_stash"] = ("clear_stash confirm (empty every tab of this league's stash; undo_stash puts it back)", async args =>
        {
            if (args.Length == 0 || !args[0].Equals("confirm", StringComparison.OrdinalIgnoreCase))
            { await player.Commands!.Reply("State Control: /scon clear_stash confirm empties every stash tab of this league. /scon undo_stash puts the items back."); return; }
            string key = StashOf(player);
            int removed = Saves.Atomically(() =>
            {
                if (ReadStash(key) is not { } state) return -1;
                Saves.Db.SetMeta(UndoKey + key, JsonSerializer.Serialize(state, Json));
                WriteStash(key, new(state.Header with { Tabs = [.. state.Header.Tabs.Select(t => t with { Items = [] })] },
                    state.Tabs.ToDictionary(t => t.Key, _ => new List<CharacterSaves.SavedPlacement>()), state.At));
                return Count(state);
            });
            _log($"stash {key}: {(removed < 0 ? "nothing to clear" : $"{removed} item(s) cleared")}");
            if (removed >= 0) await ShowStashAgain(player);
            await player.Commands!.Reply(removed < 0 ? "State Control: the stash has not been opened yet." : $"State Control: {removed} item(s) removed from the stash; /scon undo_stash puts them back.");
        }),
        ["fill_stash"] = ("fill_stash [amount] (put every item its special stash tabs hold into them)", async args =>
        {
            int amount = args.Length > 0 && int.TryParse(args[0], out int wanted) && wanted > 0 ? wanted : _choices.FillAmount;
            if (Game.ItemsFor(player).Error is { } error) { await player.Commands!.Reply(error); return; }
            var stash = Game.PersonalStashOf(player);
            var lines = new List<string>();
            bool gemsDone = false;
            for (int tab = 0; tab < stash.Count; tab++)
            {
                if (!stash.IsShownTab(tab)) continue;
                bool isGemRoot = stash.TabType(tab) == StashRules.Gem && !GemTabs.Any(g => g.Name == stash.NameOf(tab));
                if (isGemRoot && gemsDone) continue;
                lines.AddRange(await Fill(player, stash, tab, amount));
                if (isGemRoot) gemsDone = true;
            }
            lines.AddRange(FillUniqueTabs(player));
            // The tabs it added (gems, uniques) are in the client's tab list only once the list goes out again.
            await Game.SendTabListAgain(player, InstanceStash.Personal);
            await player.Commands!.Reply(lines.Count == 0 ? "State Control: the stash has no special tabs." : $"State Control: {string.Join("; ", lines)}.");
        }),
        ["add_tab"] = ("add_tab <type> [count] [name] (add stash tabs; add_tab list shows the types)", async args =>
        {
            if (args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase) || !TabTypes.TryGetValue(args[0], out var type))
            {
                await player.Commands!.Reply((args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase) ? "" : $"State Control: no tab type \"{args[0]}\". ") +
                    $"/scon add_tab <type> [count] [name], types: {string.Join(", ", TabTypes.Keys)}. Folders are made in the stash: a tab's settings, Folder, Create New Folder.");
                return;
            }
            int count = 1, nameAt = 1;
            if (args.Length > 1 && int.TryParse(args[1], out int n)) { count = n; nameAt = 2; }
            if (count is < 1 or > 50) { await player.Commands!.Reply("State Control: /scon add_tab adds 1 to 50 tabs at a time."); return; }
            string name = args.Length > nameAt ? string.Join(' ', args[nameAt..]).Trim() : "";
            if (name.Length > 64) { await player.Commands!.Reply("State Control: a tab name is at most 64 characters."); return; }
            var stash = Game.PersonalStashOf(player);
            var (r, g, b) = type.Colour;
            IReadOnlyList<int> added;
            try { added = stash.AddTabs(type.Id, count, name.Length > 0 ? name : type.Name, r, g, b); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { await player.Commands!.Reply($"State Control: no tab added: {e.Message}."); return; }
            // One tab with a name of its own keeps it as typed (a premium kind can be renamed; the rest keep "name 1").
            if (count == 1 && name.Length > 0) stash.Rename(added[0], name);
            var names = added.Select(stash.NameOf).ToList();
            // A Map or Unique tab's pages are made when the stash is read: read it again.
            if (type.Id is StashRules.Map or StashRules.Unique) AccountStash.Forget(StashOf(player));
            await Game.SendTabListAgain(player, InstanceStash.Personal);
            await player.Commands!.Reply($"State Control: added {string.Join(", ", names)} ({type.Name}){(StashRules.NotShown(type.Id) ? "; the server does not show this kind's items yet" : "")}.");
        }),
        ["organise_stash"] = ("organise_stash [fresh] confirm (a clean stash: themed, coloured folders with special-tab affinities)", async args =>
        {
            bool fresh = args.Any(a => a.Equals("fresh", StringComparison.OrdinalIgnoreCase));
            if (!args.Any(a => a.Equals("confirm", StringComparison.OrdinalIgnoreCase)))
            {
                await player.Commands!.Reply("State Control: /scon organise_stash confirm rebuilds this league's stash into folders: Dump, Armour, Weapons, Jewellery, " +
                    "Uniques, Currency & Crafting, Mapping, Gems, Flasks & Cards, Projects. Special tabs are kept with what is in them; the items of your " +
                    "normal, premium and quad tabs go into the Dump tabs. /scon organise_stash fresh confirm removes everything first (items too). " +
                    "Either way /scon undo_stash puts the old stash back.");
                return;
            }
            string key = StashOf(player);
            var stash = Game.PersonalStashOf(player);
            if (ReadStash(key) is { } before) Saves.Db.SetMeta(UndoKey + key, JsonSerializer.Serialize(before, Json));
            var lines = OrganiseStash(stash, fresh);
            AccountStash.Forget(key);
            await ShowStashAgain(player);
            _log($"stash {key}: organised ({string.Join("; ", lines)})");
            await player.Commands!.Reply($"State Control: the stash is organised ({string.Join("; ", lines)}). Enter another area or log in again if a tab looks empty; /scon undo_stash puts the old stash back.");
        }),
        ["organize_stash"] = ("organize_stash [fresh] confirm (the same as organise_stash)", args => Subcommands(player)["organise_stash"].Run(args)),
        ["remove_tab"] = ("remove_tab <name> | all confirm (remove stash tabs with what is in them; undo_stash puts them back)", async args =>
        {
            if (args.Length == 0)
            { await player.Commands!.Reply("State Control: /scon remove_tab <name> removes the tabs of that name with their items; /scon remove_tab all confirm removes every tab. /scon undo_stash puts them back."); return; }
            bool all = args[0].Equals("all", StringComparison.OrdinalIgnoreCase);
            if (all && !(args.Length > 1 && args[1].Equals("confirm", StringComparison.OrdinalIgnoreCase)))
            { await player.Commands!.Reply("State Control: /scon remove_tab all confirm removes every tab of this league's stash with its items, and leaves one empty tab. /scon undo_stash puts them back."); return; }
            string name = string.Join(' ', args).Trim();
            string key = StashOf(player);
            var stash = Game.PersonalStashOf(player);
            var tabs = Enumerable.Range(0, stash.Count).Where(t => stash.IsShownTab(t) && (all || stash.NameOf(t).Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            if (tabs.Count == 0) { await player.Commands!.Reply($"State Control: no stash tab is named \"{name}\"."); return; }
            if (ReadStash(key) is { } before) Saves.Db.SetMeta(UndoKey + key, JsonSerializer.Serialize(before, Json));
            var names = new List<string>();
            int items = 0;
            // Folders last: a folder's tabs move out of it, and a removed tab's folder may be removed with it.
            foreach (int t in tabs.OrderBy(t => stash.TabType(t) == StashRules.Folder))
            {
                string was = stash.NameOf(t);
                if (stash.RemoveTab(t) is int n) { items += n; names.Add(was); }
            }
            // The panel is never left without a tab.
            if (stash.VisibleCount == 0 || Enumerable.Range(0, stash.Count).All(t => !stash.IsShownTab(t) || stash.TabType(t) == StashRules.Folder))
                stash.Rename(stash.AddTabs(1, 1, "Stash", 0x7c, 0x54, 0x36)[0], "Stash");
            await Game.SendTabListAgain(player, InstanceStash.Personal);
            _log($"stash {key}: removed {names.Count} tab(s), {items} item(s)");
            await player.Commands!.Reply($"State Control: removed {(all ? $"all {names.Count} tabs" : string.Join(", ", names))} ({items} item(s)). /scon undo_stash puts them back.");
        }),
        ["level"] = ("level <1-100> (set this character's level: its passive points follow, and going down takes back the last passives allocated)", async args =>
        {
            if (args.Length != 1 || !int.TryParse(args[0], out int level) || level is < 1 or > 100)
            { await player.Commands!.Reply("State Control: /scon level <1-100>."); return; }
            int before = player.Pools.Level;
            if (level == before) { await player.Commands!.Reply($"State Control: this character is level {level} already."); return; }
            int allocated = player.Character.Passives.Count;
            if (!await Program.WorldOf(player).SetLevelAsync(level, "State Control"))
            { await player.Commands!.Reply("State Control: the level could not be set (a dead hardcore character keeps its level)."); return; }
            int taken = Math.Max(0, allocated - player.Character.Passives.Count);
            _log($"{Program.CharacterName(player)}: level {before} to {level}");
            await player.Commands!.Reply($"State Control: level {before} to {level}: {Math.Abs(level - before)} passive point(s) {(level > before ? "more" : "fewer")}"
                + (taken > 0 ? $"; the last {taken} passive(s) allocated were taken back" : "") + ".");
        }),
        ["pantheon"] = ("pantheon (every Pantheon god unlocked with all its upgrades)", async _ =>
        {
            var flags = new List<string>();
            foreach (var god in PantheonCatalog.Default.Gods)
            {
                if (god.Disabled || god.UnlockFlag is not { } unlock) continue;
                flags.Add(unlock);
                flags.AddRange(god.Upgrades.Select(u => u.Flag).OfType<string>());
            }
            flags = [.. flags.Distinct()];
            if (flags.Count == 0) { await player.Commands!.Reply("State Control: this server has no Pantheon data."); return; }
            await Program.WorldOf(player).SetQuestFlagsAsync(flags);
            _log($"{Program.CharacterName(player)}: Pantheon completed ({flags.Count} flags)");
            await player.Commands!.Reply($"State Control: every Pantheon god is unlocked with its upgrades. Choose yours in the Pantheon panel (or at Sin).");
        }),
        ["rename_character"] = ("rename_character <new name> (rename this character: 3 to 23 letters, digits, _ or -; you return to character selection)", async args =>
        {
            if (args.Length != 1 || args[0].Length is < 3 or > 23 || !args[0].All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
            { await player.Commands!.Reply("State Control: /scon rename_character <new name>: one word of 3 to 23 letters, digits, _ or -."); return; }
            string name = args[0];
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            if (string.Equals(record.Name, name, StringComparison.Ordinal)) { await player.Commands!.Reply("State Control: that is its name already."); return; }
            if (Accounts.FindCharacter(name) is { } taken && taken.Id != id) { await player.Commands!.Reply($"State Control: the name {name} is taken."); return; }
            // The save is kept under the character's name, so it is renamed once this connection has made its last save.
            _renames[id] = (name, DateTimeOffset.UtcNow);
            _log($"{record.Name}: to be renamed {name} at rest");
            _ = Program.EndAsync(player, "character renamed", $"State Control: {record.Name} is now {name}. Select your character again.");
        }),
        ["make_characters"] = ("make_characters [campaign] (a level 100 character of every ascendancy; campaign: at the end of the story)", async args =>
        {
            bool campaign = args.Length > 0 && args[0].Equals("campaign", StringComparison.OrdinalIgnoreCase);
            if (player.Character.Id is not { } id || Accounts.GetCharacter(id) is not { } record) { await player.Commands!.Reply("State Control: this character has no account record."); return; }
            var choices = Game.Ascendancies.Definitions.Where(d => d.Identity.Family == AscendancyFamily.Normal).ToList();
            int have = Accounts.CharactersOf(record.AccountId).Count;
            if (have + choices.Count > MostCharacters)
            { await player.Commands!.Reply($"State Control: {choices.Count} characters are made, one for each ascendancy, and an account holds {MostCharacters}: this one has {have}. Delete {have + choices.Count - MostCharacters} first."); return; }
            var made = new List<string>();
            foreach (var choice in choices)
                if (Enum.IsDefined((CharacterClass)choice.BaseClass))
                    made.Add(MakeCharacter(record, (CharacterClass)choice.BaseClass, choice, campaign, Game.ItemsFor(player)));
            _log($"{record.Name}: made {string.Join(", ", made)}{(campaign ? " (campaign)" : "")}");
            await player.Commands!.Reply($"State Control: made {string.Join(", ", made)}: level 100{(campaign ? ", at the end of the story" : "")}. They are in the character selection.");
        }),
    };

    // ---- named saves ----

    // A save is a row of the save database's key and value table: this mod's prefix, what it is and whose (an account's
    // characters or sets, a league's stash), and its name. Each scope keeps the list of its names beside it.
    const string Root = "mod/statecontrol/";
    static string CharacterScope(Guid account) => $"{Root}character/{account:N}/";
    static string SetScope(Guid account) => $"{Root}characters/{account:N}/";
    static string StashScope(string stash) => $"{Root}stash/{stash}/";
    static string SlotKey(string scope, string name) => scope + "slot/" + name;

    static List<string> Names(string scope) =>
        Saves.Db.GetMeta(scope + "names") is { Length: > 0 } text ? JsonSerializer.Deserialize<List<string>>(text) ?? [] : [];

    static string? Get(string scope, string name) => Saves.Db.GetMeta(SlotKey(scope, name)) is { Length: > 0 } text ? text : null;

    static void Put(string scope, string name, string value)
    {
        Saves.Db.SetMeta(SlotKey(scope, name), value);
        var names = Names(scope);
        if (!names.Contains(name)) { names.Add(name); names.Sort(StringComparer.Ordinal); Saves.Db.SetMeta(scope + "names", JsonSerializer.Serialize(names)); }
    }

    static bool Remove(string scope, string name)
    {
        var names = Names(scope);
        if (!names.Remove(name) && Get(scope, name) is null) return false;
        Saves.Db.SetMeta(SlotKey(scope, name), "");
        Saves.Db.SetMeta(scope + "names", JsonSerializer.Serialize(names));
        return true;
    }

    static string Listed(string what, string scope) =>
        Names(scope) is { Count: > 0 } names ? $"Saved {what}: {string.Join(", ", names)}." : $"No {what} saved.";

    /// <summary>A character as the database has it now: its save and its account record. Null before its first save.</summary>
    static CharacterState? StateOf(CharacterRecord record) =>
        CharacterSaves.Load(record.Name) is { } save ? new(Accounts.GetCharacter(record.Id) ?? record, save, DateTimeOffset.UtcNow) : null;

    /// <summary>Puts characters back as their states have them. The one being played is put back when its connection
    /// has made its last save: the player returns to character selection. One in game elsewhere is left alone.</summary>
    async Task LoadCharacters(Player player, Guid playing, List<CharacterState> states, string what)
    {
        var told = new List<string>();
        bool leaving = false;
        foreach (var state in states)
        {
            Guid other = state.Record.Id;
            if (other == playing) { _pending[playing] = (state, DateTimeOffset.UtcNow); leaving = true; told.Add(state.Record.Name); }
            else if (Program.InGame.Keys.Any(c => c.Character.Id == other && !c.Closed)) told.Add($"{state.Record.Name} (in game elsewhere: not loaded)");
            else told.Add(Restore(state) is { } why ? $"{state.Record.Name} (not loaded: {why})" : state.Record.Name);
        }
        _log($"loading {what}: {string.Join(", ", told)}");
        if (!leaving) { await player.Commands!.Reply($"State Control: loaded {what}: {string.Join(", ", told)}."); return; }
        // This character's own state waits for its connection's last save: the connection ends now, and is not
        // waited for here, where it would wait for this very command.
        _ = Program.EndAsync(player, "save states loaded", $"State Control: loaded {what}: {string.Join(", ", told)}. Select your character again.");
    }

    // ---- characters ----

    /// <summary>Puts a character's state back: its save and the account record's level and place. Null, or why not.</summary>
    static string? Restore(CharacterState state)
    {
        string? why = Saves.Atomically(() =>
        {
            var accounts = Accounts;
            if (accounts.GetCharacter(state.Record.Id) is not { } now) return "the character no longer exists";
            if (now.AccountId != state.Record.AccountId || now.League != state.Record.League) return "it has moved to another account or league";
            if (now.HardcoreDeath is not null) return "it died in Hardcore";
            // The name is the save's key: a renamed character keeps its new name and gets the state under it.
            CharacterSaves.Write(now.Name, state.Save);
            accounts.UpdateCharacter(now with { Class = state.Record.Class, Level = state.Record.Level, AreaId = state.Record.AreaId, LastTown = state.Record.LastTown });
            CharacterSaves.ForgetExperience(now.Name);
            PlayerInventories.Invalidate(now.Name);
            return null;
        });
        if (why is null) CharacterEquipmentState.Replaced(Accounts.GetCharacter(state.Record.Id)?.Name ?? state.Record.Name);
        return why;
    }

    string MakeCharacter(CharacterRecord owner, CharacterClass cls, AscendancyCatalog.Definition ascendancy, bool campaign, ItemCatalog items)
    {
        var accounts = Accounts;
        string called = new(ascendancy.Name.Where(char.IsLetterOrDigit).ToArray());
        string name = $"{called}_100";
        for (int n = 2; accounts.FindCharacter(name) is not null; n++) name = $"{called}_100_{n}";
        // The ascendancy chosen, with every Labyrinth's points to spend.
        var rules = new AscendancyRules(Game.Ascendancies);
        var chosen = rules.Select(ascendancy.BaseClass, null, ascendancy.Identity);
        foreach (string award in AscendancyRules.AwardKeys) chosen = rules.Award(ascendancy.BaseClass, chosen, award);
        var end = campaign ? CampaignEnd.Value : null;
        var now = DateTimeOffset.UtcNow;
        string town = end?.Town ?? "1_1_town";
        Saves.Atomically(() =>
        {
            accounts.AddCharacter(new CharacterRecord(Guid.NewGuid(), owner.AccountId, name, cls, 100, owner.League, town, now, now, town));
            // Its start kit, as its first login would make it; then what a finished campaign adds.
            PlayerInventories.SetClass(name, Program.Skills.RowOfClass((int)cls));
            PlayerInventories.For(name, items);
            var save = CharacterSaves.Load(name) ?? new CharacterSaves.Save([]);
            int fromFlags = end is null ? 0 : QuestStaticRewards.Load().PassivePoints(end.Flags);
            CharacterSaves.Write(name, save with
            {
                ExtraPassivePoints = (ushort)Math.Max(0, _choices.QuestPassivePoints - fromFlags),
                QuestFlags = end?.Flags ?? save.QuestFlags, Waypoints = end?.Waypoints ?? save.Waypoints, Visited = end?.Waypoints ?? save.Visited,
                Tutorial = end is null ? save.Tutorial : null, MainAscendancy = chosen,
            });
            PlayerInventories.Forget(name);
        });
        return name;
    }

    sealed record Campaign(List<string> Flags, List<string> Waypoints, string? Town);

    /// <summary>The end of the story as the game's own data has it: the quest flags and the town of its
    /// "EpilogueAtlasDemo" start state (CharacterStartQuestState), and every area with a waypoint.</summary>
    static readonly Lazy<Campaign?> CampaignEnd = new(() =>
    {
        if (!GameServer.Core.ClientTables.Has("CharacterStartQuestState") || !GameServer.Core.ClientTables.Has("QuestFlags") || !GameServer.Core.ClientTables.Has("WorldAreas")) return null;
        var presets = GameServer.Core.ClientTables.Table("CharacterStartQuestState").Where(r => r.Text("Id") == "EpilogueAtlasDemo").ToList();
        if (presets.Count == 0) return null;
        var preset = presets[0];
        var flagIds = GameServer.Core.ClientTables.Table("QuestFlags").Select(r => r.Text("Id") ?? "").ToList();
        var areaIds = GameServer.Core.ClientTables.Table("WorldAreas").Select(r => r.Text("Id") ?? "").ToList();
        var flags = preset.Ints("QuestFlags").Where(f => f >= 0 && f < flagIds.Count).Select(f => flagIds[f]).Where(f => f.Length > 0).Distinct().ToList();
        string? town = preset.Ints("Areas").Where(a => a >= 0 && a < areaIds.Count).Select(a => areaIds[a]).FirstOrDefault(a => a.Length > 0);
        return new(flags, [.. WaypointCatalog.Areas.Entries.Select(e => e.Id)], town);
    });

    // ---- the stash ----

    static string StashOf(Player player) => AccountStash.Key(player.Character.Account ?? Program.CharacterName(player), player.Character.League);

    static int Count(StashState state) => state.Tabs.Values.Sum(t => t.Count) + state.Header.Tabs.Sum(t => t.Items.Count);

    /// <summary>The stash as the database has it: its header and each tab's rows. Null before the stash was first opened.</summary>
    static StashState? ReadStash(string key)
    {
        if (Saves.LoadStash(key) is not { } header) return null;
        var tabs = new Dictionary<int, List<CharacterSaves.SavedPlacement>>();
        for (int tab = 0; tab < header.Tabs.Count; tab++)
            if (Saves.LoadStashTab(key, tab) is { } items) tabs[tab] = items;
        return new(header, tabs, DateTimeOffset.UtcNow);
    }

    static void WriteStash(string key, StashState state)
    {
        Saves.PutStash(key, state.Header);
        for (int tab = 0; tab < state.Header.Tabs.Count; tab++)
            Saves.PutStashTab(key, tab, state.Tabs.GetValueOrDefault(tab) ?? []);
        // The stash in memory is the old one: the next use reads the database.
        AccountStash.Forget(key);
    }

    /// <summary>Puts the stash kept under a key back; the stash it replaces is kept for /load_saves undo. Null when
    /// nothing is kept there, else the items now in the stash.</summary>
    static int? LoadStash(string key, string from, bool keepUndo) => Saves.Atomically<int?>(() =>
    {
        if (Saves.Db.GetMeta(from) is not { Length: > 0 } text || JsonSerializer.Deserialize<StashState>(text, Json) is not { } state) return null;
        var current = ReadStash(key);
        if (keepUndo && current is not null) Saves.Db.SetMeta(UndoKey + key, JsonSerializer.Serialize(current, Json));
        else if (!keepUndo) Saves.Db.SetMeta(from, "");
        // Only the tabs go back. The rest of the header is the league's as it is now: its quest flags (every character's
        // trials), gold, other mods' data, and the next item id, which never goes back, or new items would reuse ids.
        if (current is not null)
            state = state with { Header = current.Header with { Tabs = state.Header.Tabs, LastTab = state.Header.LastTab,
                NextItemId = Math.Max(current.Header.NextItemId, state.Header.NextItemId) } };
        WriteStash(key, state);
        return Count(state);
    });

    static readonly System.Reflection.FieldInfo? PreloadedTabsField = typeof(Connection).GetField("StashTabsPreloadedOnly");

    /// <summary>After the stash was replaced in the database: the client drops every tab it has loaded (S→C 0xc1) and gets
    /// the tab list again with them marked not loaded, so the panel asks for each (0xc7) as it shows it.</summary>
    static async Task ShowStashAgain(Player player)
    {
        var stash = Game.PersonalStashOf(player);
        foreach (int tab in player.Connection.StashTabsSent.ToArray())
            await Program.Send(player, InstanceInventories.RemoveInventory(stash.InventoryOf(tab)),
                $"0x00c1 unload stash tab {tab} inventory {stash.InventoryOf(tab)} (State Control: the stash was replaced)");
        player.Connection.StashTabsSent.Clear();
        (PreloadedTabsField?.GetValue(player.Connection) as HashSet<int>)?.Clear();
        await Game.SendTabListAgain(player, InstanceStash.Personal);
    }

    /// <summary>The tab kinds /add_tab makes: a StashType row (AccountStash.Types), the name new tabs get, and a colour.</summary>
    // /scon organise_stash: the folders, in order, each with its colour, tabs, and special-tab affinities.
    static readonly (string Folder, (byte R, byte G, byte B) Colour, (byte Type, string Name)[] Tabs)[] Layout =
    [
        ("Dump", (0x8a, 0x7a, 0x66), [(7, "Dump 1"), (7, "Dump 2"), (7, "Dump 3")]),
        ("Armour", (0x46, 0x82, 0xb4), [(7, "Helmets"), (7, "Body Armours"), (7, "Gloves"), (7, "Boots"), (7, "Shields"), (7, "Quivers")]),
        ("Weapons", (0xb4, 0x32, 0x32), [(7, "One Hand Swords / Thrusting One Hand Swords"), (7, "One Hand Axes"), (7, "One Hand Maces / Sceptres"),
            (7, "Claws"), (7, "Daggers"), (7, "Wands"), (7, "Bows"), (7, "Staves"), (7, "Two Hand Swords"), (7, "Two Hand Axes"), (7, "Two Hand Maces")]),
        ("Jewellery", (0xd4, 0xaf, 0x37), [(7, "Rings"), (7, "Amulets"), (7, "Belts"), (7, "Jewels"), (7, "Trinkets / Tinctures / Charms"), (7, "Idols")]),
        ("Uniques", (0xe0, 0x7a, 0x1f), [(StashRules.Unique, "Uniques"), (7, "Unique Copies")]),
        ("Currency & Crafting", (0xe6, 0xc8, 0x50), [(StashRules.Currency, "Currency"), (StashRules.Essence, "Essences"), (StashRules.Delve, "Fossils & Resonators"),
            (StashRules.Blight, "Oils"), (22, "Breach"), (7, "Incubators")]),
        ("Mapping", (0x7b, 0x5c, 0xd6), [(StashRules.Map, "Maps"), (StashRules.Fragment, "Fragments & Scarabs"), (15, "Delirium"), (14, "Ultimatum"),
            (7, "Contracts / Blueprints / Expedition Logbooks")]),
        ("Gems, Flasks & Cards", (0x2a, 0xb0, 0x9e), [(StashRules.Gem, "Gems"), (17, "Flasks"), (6, "Divination Cards")]),
        ("Projects", (0x5a, 0xa8, 0x4a), [(7, "Misc 1"), (7, "Misc 2"), (7, "Misc 3"), (1, "Project 1"), (1, "Project 2"), (1, "Project 3"), (1, "Project 4")]),
    ];

    // The StashTabAffinityId row of each special tab type, and of the quad tabs the deposit should prefer.
    static readonly Dictionary<byte, byte> TypeAffinity = new()
    {
        [StashRules.Currency] = 3, [StashRules.Unique] = 4, [StashRules.Map] = 5, [6] = 6, [StashRules.Essence] = 8, [StashRules.Fragment] = 9,
        [StashRules.Delve] = 12, [StashRules.Blight] = 13, [14] = 14, [15] = 15, [22] = 16, [17] = 17, [StashRules.Gem] = 18,
    };
    static readonly Dictionary<string, byte> NameAffinity = new(StringComparer.OrdinalIgnoreCase) { ["Incubators"] = 1 };

    /// <summary>A kept special tab in its folder's colour: a new tab of its kind with everything moved over at its exact
    /// coordinates, the old one removed. Map and Unique tabs keep their own (their items are on pages), and so does a tab
    /// whose items do not all move.</summary>
    static int Recoloured(AccountStash stash, int old, byte type, string name, (byte R, byte G, byte B) colour)
    {
        if (type is StashRules.Map or StashRules.Unique) return old;
        int fresh = stash.AddTabs(type, 1, name, colour.R, colour.G, colour.B)[0];
        var moved = new List<(int X, int Y, uint NewId)>();
        foreach (var it in stash.Inventory(old).Items.ToList())
        {
            if (stash.Take(old, it.Id) is not { } taken) continue;
            var put = stash.Place(fresh, it.X, it.Y, taken, Game.ShapeOf, out _);
            if (put is { Placed: var placed, Displaced: null })
            {
                moved.Add((it.X, it.Y, placed.Id));
                continue;
            }
            if (put is { Placed: var unexpected }) stash.Take(fresh, unexpected.Id);
            stash.Place(old, it.X, it.Y, taken, Game.ShapeOf, out _);
            for (int j = moved.Count - 1; j >= 0; j--)
            {
                var (ox, oy, nid) = moved[j];
                if (stash.Take(fresh, nid) is { } back) stash.Place(old, ox, oy, back, Game.ShapeOf, out _);
            }
            stash.RemoveTab(fresh);
            return old;
        }
        stash.RemoveTab(old);
        return fresh;
    }

    static bool IsSpecial(byte type) => type is not (0 or 1 or 2 or 7 or StashRules.Folder);

    /// <summary>Rebuilds the stash into <see cref="Layout"/>: special tabs kept with their items (fresh: none kept), every other tab
    /// removed and its items moved into the Dump tabs (more Dump tabs when they fill), the rest made, named, coloured, put in
    /// their folders in order, special tabs with their affinity. Returns what it did, for the reply.</summary>
    static List<string> OrganiseStash(AccountStash stash, bool fresh) => Saves.Atomically(() =>
    {
        var lines = new List<string>();
        var moving = new List<Item>();
        int removed = 0;
        var shown = Enumerable.Range(0, stash.Count).Where(stash.IsShownTab).ToList();
        // Folders first: their tabs move out, and the new folders are made below.
        foreach (int t in shown.Where(t => stash.TabType(t) == StashRules.Folder)) stash.DeleteFolder(t);
        var keep = new Dictionary<byte, Queue<int>>();
        foreach (int t in shown.Where(t => stash.TabType(t) is byte type && type != StashRules.Folder))
        {
            byte type = stash.TabType(t)!.Value;
            if (!fresh && IsSpecial(type)) { (keep.TryGetValue(type, out var q) ? q : keep[type] = new()).Enqueue(t); continue; }
            if (!fresh)
                foreach (var it in stash.Inventory(t).Items.ToList())
                    if (stash.Take(t, it.Id) is { } taken) moving.Add(taken.Item);
            if (stash.RemoveTab(t) is not null) removed++;
        }
        lines.Add($"{removed} tab(s) removed{(fresh ? " with their items" : "")}");
        var order = new List<int>();
        var dumps = new List<int>();
        int dumpFolder = -1;
        foreach (var (folderName, (r, g, b), tabs) in Layout)
        {
            var made = new List<int>();
            foreach (var (type, name) in tabs)
            {
                int tab;
                if (keep.TryGetValue(type, out var q) && q.Count > 0) tab = Recoloured(stash, q.Dequeue(), type, name, (r, g, b));
                else tab = stash.AddTabs(type, 1, name, r, g, b)[0];
                stash.Rename(tab, name);
                if (TypeAffinity.TryGetValue(type, out byte affinity) || NameAffinity.TryGetValue(name, out affinity))
                    stash.SetAffinities(tab, [(affinity, true)]);
                made.Add(tab);
                if (name.StartsWith("Dump", StringComparison.Ordinal)) dumps.Add(tab);
            }
            // Special tabs the layout does not name (a second currency tab...) go with the first of their kind.
            foreach (var (type, q) in keep)
                if (tabs.Any(x => x.Type == type))
                    while (q.Count > 0) made.Add(q.Dequeue());
            if (made.Count == 0) continue;
            if (stash.MoveToFolder(made[0], made[0]) is int folder)
            {
                stash.Rename(folder, folderName);
                if (folderName == "Dump") dumpFolder = folder;
                foreach (int tab in made.Skip(1)) stash.MoveToFolder(tab, folder);
                order.Add(folder);
            }
            order.AddRange(made);
        }
        // Special tabs of kinds the layout has no place for stay, after the rest.
        foreach (var q in keep.Values) while (q.Count > 0) order.Add(q.Dequeue());
        // The items of the removed tabs into the Dump tabs, more Dump tabs when those are full.
        int placed = 0, lost = 0;
        foreach (var item in moving)
        {
            Item remaining = item;
            bool done = false;
            for (int i = 0; !done; i++)
            {
                if (i >= dumps.Count)
                {
                    if (dumps.Count >= 20) break;
                    int extra = stash.AddTabs(7, 1, $"Dump {dumps.Count + 1}", 0x8a, 0x7a, 0x66)[0];
                    stash.Rename(extra, $"Dump {dumps.Count + 1}");
                    if (dumpFolder >= 0) stash.MoveToFolder(extra, dumpFolder);
                    order.Insert(order.IndexOf(dumps[^1]) + 1, extra);
                    dumps.Add(extra);
                }
                var res = stash.AddStacked(dumps[i], remaining, Game.ShapeOf, out _);
                if (res is { Left: 0 }) done = true;
                else if (res is { Left: > 0 } partial && partial.Left < remaining.StackSize)
                    remaining = remaining with { StackSize = (ushort)partial.Left };
            }
            if (done) placed++; else lost++;
        }
        if (moving.Count > 0) lines.Add($"{placed} item(s) moved into the Dump tabs{(lost > 0 ? $", {lost} did not fit (undo_stash has them)" : "")}");
        stash.SetPositions(order.Select((tab, at) => ((ushort)tab, (ushort)at)));
        lines.Add($"{Layout.Length} folders, {order.Count - Layout.Length} tabs");
        return lines;
    });

    static readonly Dictionary<string, (byte Id, string Name, (byte, byte, byte) Colour)> TabTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["normal"] = (0, "Normal", (0x7c, 0x54, 0x36)), ["premium"] = (1, "Premium", (0x7c, 0x54, 0x36)), ["quad"] = (7, "Quad", (0x7c, 0x54, 0x36)),
        ["currency"] = (StashRules.Currency, "Currency", (0xaa, 0x9e, 0x82)), ["map"] = (StashRules.Map, "Map", (0x60, 0x60, 0x60)),
        ["fragment"] = (StashRules.Fragment, "Fragment", (0xc8, 0xc8, 0xc8)), ["essence"] = (StashRules.Essence, "Essence", (0x9a, 0x6a, 0xc8)),
        ["divination"] = (6, "Divination", (0x0e, 0xba, 0xff)), ["unique"] = (StashRules.Unique, "Unique", (0xaf, 0x60, 0x25)),
        ["delve"] = (StashRules.Delve, "Delve", (0x6a, 0x80, 0x9a)), ["blight"] = (StashRules.Blight, "Blight", (0x3a, 0x8a, 0x3a)),
        ["ultimatum"] = (14, "Ultimatum", (0xaa, 0x30, 0x30)), ["delirium"] = (15, "Delirium", (0xd8, 0xd8, 0xd8)),
        ["flask"] = (17, "Flask", (0x6a, 0x9a, 0xc8)), ["gem"] = (StashRules.Gem, "Gem", (0x1a, 0xa2, 0x9b)), ["breach"] = (22, "Breach", (0x9a, 0x4a, 0xc8)),
    };

    /// <summary>The unique tabs /fill_stash keeps: the account's own, rolled as they come, and two it adds with every
    /// value at its worst and at its best.</summary>
    static readonly (string Name, int Roll)[] UniqueTabs = [("", 0), ("Unique worst rolls", -1), ("Unique best rolls", 1)];

    static List<string> FillUniqueTabs(Player player)
    {
        var told = new List<string>();
        string key = StashOf(player);
        var stash = Game.PersonalStashOf(player);
        static List<int> Parents(AccountStash s) => [.. Enumerable.Range(0, s.Count).Where(t => s.IsShownTab(t) && s.TabType(t) == StashRules.Unique)];
        if (Parents(stash).Count == 0) return told;
        bool added = Saves.Atomically(() =>
        {
            bool made = false;
            foreach (var (name, roll) in UniqueTabs)
                if (roll != 0 && !Parents(stash).Any(t => stash.NameOf(t) == name))
                {
                    stash.Rename(stash.AddTabs(StashRules.Unique, 1, name, 0xaf, 0x60, 0x25)[0], name);
                    made = true;
                }
            return made;
        });
        // A unique tab's pages are made when the stash is read: read it again with the new tabs.
        if (added) { AccountStash.Forget(key); stash = Game.PersonalStashOf(player); }
        var uniques = Game.UniquesFor(player);
        var mods = Game.ItemsFor(player).Mods;
        foreach (var (name, roll) in UniqueTabs)
        {
            int parent = Parents(stash).Where(t => roll == 0 ? UniqueTabs.All(u => u.Name != stash.NameOf(t)) : stash.NameOf(t) == name).DefaultIfEmpty(-1).First();
            if (parent < 0) continue;
            try
            {
                var fill = Saves.Atomically(() =>
                {
                    var res = stash.FillUniques(parent, uniques, Game.ShapeOf);
                    if (roll != 0)
                        foreach (int page in stash.UniqueChildren(parent))
                            foreach (var held in stash.Inventory(page).Items.ToList())
                            {
                                var rolled = Rolled(held.Item, roll, uniques, mods);
                                if (!SameRolls(held.Item, rolled))
                                    stash.Change(page, held.Id, _ => rolled);
                            }
                    return res;
                });
                told.Add($"{stash.NameOf(parent)}: {fill.Added} unique(s){(fill.Skipped.Count > 0 ? $", {fill.Skipped.Count} the server cannot make" : "")}");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { told.Add($"{stash.NameOf(parent)}: {e.Message}"); }
        }
        told.Add("enter another area to see the unique tabs");
        return told;
    }

    static bool SameRolls(Item a, Item b)
    {
        if (a.DefenceBaseRoll != b.DefenceBaseRoll || a.Mods.Count != b.Mods.Count) return false;
        for (int i = 0; i < a.Mods.Count; i++)
            if (a.Mods[i].Hash != b.Mods[i].Hash || a.Mods[i].Section != b.Mods[i].Section
                || !a.Mods[i].Values.SequenceEqual(b.Mods[i].Values))
                return false;
        return true;
    }

    /// <summary>The item at its worst (-1) or its best (1): every implicit and explicit value at that end of its range,
    /// the unique's own range where it has one, else the modifier's, and armour's base defence roll with it. The best is
    /// the highest number, or the lowest where less is better; a value that picks something stays. The same rules as
    /// gm-commands' /item_max.</summary>
    static Item Rolled(Item item, int roll, UniqueCatalog uniques, ModCatalog mods)
    {
        var own = uniques.RollsOf(item);
        return item with
        {
            DefenceBaseRoll = !item.Components.Contains("Armour") ? item.DefenceBaseRoll : roll > 0 ? Item.MaximumDefenceBaseRoll : (byte)0,
            Mods = new List<ItemMod>(item.Mods.Select(m => m.Section is not (ModSection.Implicit or ModSection.Explicit) || mods.ByHash(m.Hash) is not { } mod ? m : m with
            {
                Values = new List<int>(m.Values.Select((value, stat) =>
                {
                    if (stat >= mod.Stats.Count || PicksSomething(Program.Stats.Name(mod.Stats[stat].Id) ?? "")) return value;
                    var (min, max) = own?.Invoke(mod, m.Section, stat) ?? mod.RangeAt(stat);
                    return (roll > 0) == LessIsBetter(Program.Stats.Name(mod.Stats[stat].Id) ?? "") ? Math.Min(min, max) : Math.Max(min, max);
                })),
            })),
        };
    }

    /// <summary>A stat whose value says which one and not how much: a granted support gem and its socket, a Timeless
    /// Jewel's seed, conqueror and version, Thread of Hope's ring, a veiled modifier's seed.</summary>
    static bool PicksSomething(string stat) => stat.Contains("_index", StringComparison.Ordinal)
        || stat.StartsWith("local_unique_jewel_alternate_tree_", StringComparison.Ordinal)
        || stat.StartsWith("unique_jewel_grants_notable_hash_part_", StringComparison.Ordinal)
        || stat is "local_jewel_variable_ring_radius_value" or "veiled_mod_seed";

    /// <summary>A stat where less is better: damage the character takes, what a skill costs, flask charges used,
    /// requirements, and ailments, curses and self-damage on the character. Told by the stat's name.</summary>
    static bool LessIsBetter(string stat) => LowerIsBetter.IsMatch(stat) && !OnEnemies.IsMatch(stat);

    static readonly System.Text.RegularExpressions.Regex LowerIsBetter = new(
        @"damage_taken_(from_hits_|over_time_|from_crit_)?\+|_cost_\+|charges_used_\+|requirements?_\+"
        + @"|^(local_)?self_.*(duration|effect)_\+%|(curse|chill|shocked)_effect(iveness)?_on_self_\+%|ailment_on_self_duration_\+%"
        + @"|against_self|^self_.*damage_on_.*skill_use|life_taken_per_minute|reservation_efficiency_-2%_per_1|^-%_of_your",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // "Enemies take increased damage" is damage taken too, and there more is better.
    static readonly System.Text.RegularExpressions.Regex OnEnemies = new(
        @"enem(y|ies).*damage_taken|ailment_types|chilling_areas", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The gem tabs /fill_stash keeps: every gem of a colour as it drops, and again at level 20 with 20% quality.</summary>
    static readonly (string Name, int Colour, bool Levelled, byte R, byte G, byte B)[] GemTabs =
    [
        ("Red gems", 1, false, 0xc8, 0x3c, 0x3c), ("Red gems 20/20", 1, true, 0xc8, 0x3c, 0x3c),
        ("Green gems", 2, false, 0x3c, 0xb4, 0x50), ("Green gems 20/20", 2, true, 0x3c, 0xb4, 0x50),
        ("Blue gems", 3, false, 0x3c, 0x78, 0xc8), ("Blue gems 20/20", 3, true, 0x3c, 0x78, 0xc8),
        ("White gems", 4, false, 0xc8, 0xc8, 0xc8), ("White gems 20/20", 4, true, 0xc8, 0xc8, 0xc8),
    ];

    /// <summary>Fills one special tab with what it holds, by the stash's own rules, and shows the change.</summary>
    static async Task<List<string>> Fill(Player player, AccountStash stash, int tab, int amount)
    {
        var told = new List<string>();
        byte? type = stash.TabType(tab);
        string name = stash.NameOf(tab);
        if (type is null or 0 or 1 or 7) return told;   // the general tabs hold anything
        if (type == StashRules.Flask)
        {
            if (stash.FillFlasks(tab, Game.ItemsFor(player), Game.ShapeOf, out string why) is not { } flasks) { told.Add($"{name}: {why}"); return told; }
            if (flasks.Added.Count > 0) await Game.SendTabChange(player, stash, tab, [], flasks.Added, $"0x00bf stash tab {tab}: /fill_stash, {flasks.Added.Count} flask(s)");
            told.Add($"{name}: {flasks.Added.Count} flask(s)");
        }
        else if (type == StashRules.Unique) { }   // the unique tabs are filled together (FillUniqueTabs)
        else if (type == StashRules.Gem && GemTabs.Any(g => g.Name == name)) { }   // filled with the first gem tab, below
        else if (type == StashRules.Gem)
        {
            foreach (var (tabName, colour, levelled, r, g, b) in GemTabs)
            {
                int at = Enumerable.Range(0, stash.Count).FirstOrDefault(t => stash.IsShownTab(t) && stash.TabType(t) == StashRules.Gem && stash.NameOf(t) == tabName, -1);
                bool added = at < 0;
                if (added) { at = stash.AddTabs(StashRules.Gem, 1, tabName, r, g, b)[0]; stash.Rename(at, tabName); }
                var kinds = Game.ItemsFor(player);
                var wanted = new[] { false, true }.SelectMany(support => kinds.FullShopGems(colour, support)).Select(g => ItemCatalog.Create(g.Type) with
                {
                    GemVariant = g.Variant.Index, Quality = (byte)(levelled ? 20 : 0),
                    GemExperience = levelled && kinds.Gem(g.Type) is { } info ? info.ExperienceFor(Math.Min(20, info.MaxLevel)) : 0,
                });
                if (stash.FillCells(at, wanted, i => $"{i.TypeHash:x8}:{i.GemVariant}", Game.ShapeOf, out string gemWhy) is not { } put) { told.Add($"{tabName}: {gemWhy}"); continue; }
                if (!added && put.Added.Count > 0) await Game.SendTabChange(player, stash, at, [], put.Added, $"0x00bf stash tab {at}: /fill_stash, {put.Added.Count} gem(s)");
                told.Add($"{tabName}: {put.Added.Count} gem(s){(put.Skipped > 0 ? $", {put.Skipped} found no room" : "")}");
            }
            return told;
        }
        else
        {
            var catalog = Game.ItemsFor(player);
            Item? Create(uint hash) => catalog.ByHash(hash) is { Supported: true } made ? ItemCatalog.Create(made) : null;
            var preExistingIds = new HashSet<uint>(stash.Inventory(tab).Items.Select(i => i.Id));
            string? fillWhy = null;
            var (fill, now) = Saves.Atomically(() =>
            {
                if (stash.FillSlots(tab, amount, Create, Game.ShapeOf, out fillWhy) is not { } filled)
                    return ((AccountStash.SlotFill?)null, new List<InventoryItem>());
                var updatedById = new Dictionary<uint, InventoryItem>();
                foreach (var item in filled.Changed) updatedById[item.Id] = item;
                foreach (var item in filled.Added) updatedById[item.Id] = item;
                // The server fills a card's slot to one complete set; a card tab holds as many as any other slot.
                if (type == StashRules.Divination)
                {
                    int target = Math.Min(amount, StashRules.SlotStack);
                    foreach (var i in stash.Inventory(tab).Items.ToList())
                    {
                        if (i.Item.StackSize == target) continue;
                        if (stash.Change(tab, i.Id, card => card with { StackSize = (ushort)target }) is { } changed)
                            updatedById[changed.Id] = changed;
                    }
                }
                return ((AccountStash.SlotFill?)filled, updatedById.Values.ToList());
            });
            if (fill is null) { told.Add($"{name}: {fillWhy}"); return told; }
            if (now.Count > 0)
            {
                var gone = now.Where(i => preExistingIds.Contains(i.Id)).Select(i => i.Id).ToList();
                await Game.SendTabChange(player, stash, tab, gone, now, $"0x00bf stash tab {tab}: /fill_stash {amount}, {now.Count} slot(s)");
            }
            told.Add($"{name}: {now.Count} kind(s)");
        }
        return told;
    }
}
