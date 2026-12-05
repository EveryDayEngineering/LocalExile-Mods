using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;

/// <summary>Namesmith: names. /rename gives the item on your cursor a name of your own; rare items that drop and rare
/// monsters get generated names from names.json (patterns over word lists, far more than the game's two-word names).
/// Item names use the game's own custom-name field (kept with the item, shown where its rare name was). Monster names
/// need the hand-over GameEvents.MonsterName (the EX-citing Build has it); without it the rest still works.</summary>
public sealed class NamesmithMod : IMod
{
    sealed record RenameChoices(bool Enabled = true, int MaxLength = 40, string[]? Rarities = null, bool Markup = false);
    sealed record ItemChoices(bool Enabled = true, double Chance = 100, string[]? Kinds = null);
    sealed record MonsterChoices(bool Enabled = true, double Chance = 100, string[]? Rarities = null, bool Friendly = false, bool Named = false);
    sealed record Choices(RenameChoices? Rename = null, ItemChoices? Items = null, MonsterChoices? Monsters = null);

    sealed record Pattern(int Weight, string Text);
    sealed record Theme(string[] Match, string[] Epithet);
    sealed class Words
    {
        public List<Pattern> Patterns = [];
        public Dictionary<string, string[]> Lists = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string[]> Nouns = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string[]> Classes = new(StringComparer.OrdinalIgnoreCase);
        public List<Theme> Themes = [];
        public int ThemeChance = 45;
    }

    const byte CursorRow = 12;   // the item held on the cursor (PlayerInventories.Cursor)
    Choices _choices = new();
    Words? _items, _monsters;
    Action<string> _log = _ => { };

    RenameChoices R => _choices.Rename ?? new();
    ItemChoices I => _choices.Items ?? new();
    MonsterChoices M => _choices.Monsters ?? new();

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _choices = mod.Settings<Choices>();
        _log = mod.Log;
        LoadWords(Path.Combine(mod.Folder, "names.json"));
        GameEvents.Command(id, "rename", "/rename <name> (name the item on your cursor; /rename clear takes your name off again)", Rename);
        GameEvents.Command(id, "namesmith", "/namesmith [item|monster] [count] (shows names it would make)", Samples);
        GameEvents.GroundItemPreparing.Add(id, NameItem);
        GameEvents.CurrencyCrafted.Add(id, OnCurrencyCrafted);
        // Monster names: the hand-over is found by name, so a server without it still loads the mod.
        if (typeof(GameEvents).GetField("MonsterName", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is { } monsterName
            && monsterName.GetType().GetMethod("Add") is { } add)
        {
            var method = GetType().GetMethod(nameof(NameMonster), BindingFlags.Instance | BindingFlags.NonPublic)!;
            add.Invoke(monsterName, [id, Delegate.CreateDelegate(add.GetParameters()[1].ParameterType, this, method)]);
            mod.Log("monster names on (GameEvents.MonsterName)");
        }
        else mod.Log("monster names off: this server has no GameEvents.MonsterName (the EX-citing Build has it); items and /rename work");
    }

    // ---- names.json ----

    void LoadWords(string file)
    {
        _items = _monsters = null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file))!;
            _items = Read(root["items"]!.AsObject());
            _monsters = Read(root["monsters"]!.AsObject());
            _log($"names.json: {_items.Patterns.Count} item patterns, {_monsters.Patterns.Count} monster patterns");
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            _log($"names.json could not be read ({e.Message}): generated names are off, /rename works");
        }
    }

    static Words Read(JsonObject o)
    {
        static string[] Strings(JsonNode? n) => [.. (n as JsonArray ?? []).Select(x => (string?)x ?? "").Where(x => x.Length > 0)];
        var w = new Words();
        foreach (var (key, value) in o)
        {
            switch (key)
            {
                case "patterns":
                    foreach (var p in (value as JsonArray ?? []).OfType<JsonObject>())
                        if ((string?)p["text"] is { Length: > 0 } text && (int?)p["weight"] is > 0 and var weight) w.Patterns.Add(new(weight, text));
                    break;
                case "nouns": foreach (var (k, v) in value as JsonObject ?? []) w.Nouns[k] = Strings(v); break;
                case "classes": foreach (var (k, v) in value as JsonObject ?? []) w.Classes[k] = Strings(v); break;
                case "themes":
                    foreach (var (_, v) in value as JsonObject ?? [])
                        w.Themes.Add(new(Strings(v?["match"]), Strings(v?["epithet"])));
                    break;
                case "themeChance": w.ThemeChance = (int?)value ?? 45; break;
                default: if (value is JsonArray) w.Lists[key] = Strings(value); break;
            }
        }
        if (w.Patterns.Count == 0) throw new FormatException("no patterns");
        return w;
    }

    // ---- making a name ----

    static string Pick(string[]? list, Random rng) => list is { Length: > 0 } ? list[rng.Next(list.Length)] : "";

    /// <summary>A pattern with every {token} filled: {noun} from the kind's nouns, {compound} a front and a back word,
    /// {name} from syllables, {epithet} sometimes from the theme, any other token from the list of that name.</summary>
    static string Make(Words w, Random rng, string? kind = null, string[]? themeEpithets = null)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int roll = rng.Next(w.Patterns.Sum(p => p.Weight));
            string pattern = w.Patterns[^1].Text;
            foreach (var p in w.Patterns) { if (roll < p.Weight) { pattern = p.Text; break; } roll -= p.Weight; }
            var result = new StringBuilder();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool ok = true;
            for (int i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] != '{') { result.Append(pattern[i]); continue; }
                int end = pattern.IndexOf('}', i);
                if (end < 0) { result.Append(pattern[i..]); break; }
                string token = pattern[(i + 1)..end];
                i = end;
                string word = token switch
                {
                    "noun" => Pick(kind is not null && w.Nouns.TryGetValue(kind, out var nouns) ? nouns : w.Nouns.GetValueOrDefault("default"), rng),
                    "compound" => Compound(w, rng),
                    "name" => Syllables(w, rng),
                    "epithet" when themeEpithets is { Length: > 0 } && rng.Next(100) < w.ThemeChance => Pick(themeEpithets, rng),
                    _ => Pick(w.Lists.GetValueOrDefault(token), rng),
                };
                // The same word twice ("Grim Blade of the Grim King") or a missing list: try another pattern.
                if (word.Length == 0 || !used.Add(word)) { ok = false; break; }
                result.Append(word);
            }
            if (ok && result.Length > 0) return result.ToString();
        }
        return "";
    }

    static string Compound(Words w, Random rng)
    {
        string front = Pick(w.Lists.GetValueOrDefault("front"), rng), back = Pick(w.Lists.GetValueOrDefault("back"), rng);
        if (front.Length == 0 || back.Length == 0 || front.Equals(back, StringComparison.OrdinalIgnoreCase)) return "";
        // "Bonee..." reads badly: a back word starting with the front's last letter drops it.
        if (char.ToLowerInvariant(front[^1]) == char.ToLowerInvariant(back[0])) back = back[1..];
        return front + back.ToLowerInvariant();
    }

    static string Syllables(Words w, Random rng)
    {
        string start = Pick(w.Lists.GetValueOrDefault("start"), rng), end = Pick(w.Lists.GetValueOrDefault("end"), rng);
        if (start.Length == 0 || end.Length == 0) return "";
        string middle = rng.Next(100) < 35 ? Pick(w.Lists.GetValueOrDefault("middle"), rng) : "";
        string name = start + middle.ToLowerInvariant() + end.ToLowerInvariant();
        // No letter three times in a row, where the pieces meet.
        var clean = new StringBuilder();
        foreach (char c in name)
            if (clean.Length < 2 || char.ToLowerInvariant(clean[^1]) != char.ToLowerInvariant(c) || char.ToLowerInvariant(clean[^2]) != char.ToLowerInvariant(c)) clean.Append(c);
        return clean.ToString();
    }

    /// <summary>The kind of item (names.json "classes": a kind and the words its item class holds), or null.</summary>
    string? KindOf(Item item)
    {
        if (_items is null || Program.Items.ByHash(item.TypeHash) is not { } type) return null;
        string cls = type.Class.Replace(" ", "").ToLowerInvariant();
        foreach (var (kind, words) in _items.Classes)
            if (words.Any(word => cls.Contains(word, StringComparison.Ordinal)))
                // "bow" is in no other class name, but "ring" is in nothing else either; "body" before "armour" words.
                return kind;
        return null;
    }

    // ---- rare items that drop or are crafted ----

    Item NameItem(Player player, Item item) => NameItem(item, Random.Shared, replace: false);

    Item NameItem(Item item, Random rng, bool replace)
    {
        if (!I.Enabled || _items is null || item.Rarity != ItemRarity.Rare) return replace && item.CustomName is not null ? item with { CustomName = null } : item;
        if (!replace && item.CustomName is { Length: > 0 }) return item;
        if (I.Chance < 100 && rng.NextDouble() * 100 >= I.Chance)
            return replace && item.CustomName is not null ? item with { CustomName = null } : item;
        if (KindOf(item) is not { } kind || I.Kinds is { Length: > 0 } kinds && !kinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return replace && item.CustomName is not null ? item with { CustomName = null } : item;
        string name = Make(_items, rng, kind);
        if (name.Length == 0) return replace && item.CustomName is not null ? item with { CustomName = null } : item;
        return item with { CustomName = name };
    }

    void OnCurrencyCrafted(CurrencyCraftedContext ctx)
    {
        var before = ctx.Before;
        var after = ctx.Result;
        // Scouring / downgrading away from Rare drops the old rare's custom name.
        if (before.Rarity == ItemRarity.Rare && after.Rarity != ItemRarity.Rare)
        {
            if (after.CustomName is { Length: > 0 }) ctx.Result = after with { CustomName = null };
            return;
        }
        // Upgrading to Rare (Alchemy, Regal, Binding, Essence, Chance) or rerolling a Rare's name (Chaos, Essence, Vaal brick).
        if (after.Rarity == ItemRarity.Rare && (before.Rarity != ItemRarity.Rare || !before.NameWords.SequenceEqual(after.NameWords)))
            ctx.Result = NameItem(after, ctx.Random, replace: true);
    }

    // ---- rare monsters ----

    string? NameMonster(Player player, string variety, MonsterRarity rarity, int level, bool friendly, string? name)
    {
        if (!M.Enabled || _monsters is null || friendly && !M.Friendly || name is { Length: > 0 } && !M.Named) return null;
        var rarities = M.Rarities ?? ["rare"];
        if (!rarities.Contains(rarity.ToString(), StringComparer.OrdinalIgnoreCase)) return null;
        if (M.Chance < 100 && Random.Shared.NextDouble() * 100 >= M.Chance) return null;
        string id = variety.ToLowerInvariant();
        var theme = _monsters.Themes.FirstOrDefault(t => t.Match.Any(m => id.Contains(m, StringComparison.Ordinal)));
        string made = Make(_monsters, Random.Shared, null, theme?.Epithet);
        return made.Length == 0 ? null : made;
    }

    // ---- /rename ----

    async Task Rename(Player player, string[] args)
    {
        var r = R;
        if (!r.Enabled) { await player.Commands!.Reply("Namesmith: renaming is off (setting rename.enabled)."); return; }
        if (args.Length == 0)
        {
            await player.Commands!.Reply($"Namesmith: pick an item up onto your cursor, then /rename <name> (up to {r.MaxLength} characters). /rename clear takes the name off; /rename random gives it a made-up one.");
            return;
        }
        var world = Program.WorldOf(player);
        if (world.ItemIdIn(CursorRow) == 0) { await player.Commands!.Reply("Namesmith: hold the item on your cursor first (click it in your inventory), then type the command."); return; }
        string text = string.Join(' ', args).Trim();
        bool clear = args.Length == 1 && args[0].Equals("clear", StringComparison.OrdinalIgnoreCase);
        bool random = args.Length == 1 && args[0].Equals("random", StringComparison.OrdinalIgnoreCase);
        if (!clear && !random)
        {
            text = new string([.. text.Where(c => !char.IsControl(c) && (r.Markup || c is not ('<' or '>' or '{' or '}')))]).Trim();
            if (text.Length == 0 || text.Length > Math.Max(1, r.MaxLength))
            { await player.Commands!.Reply($"Namesmith: a name is 1 to {r.MaxLength} characters."); return; }
        }
        string? refused = null, given = null;
        var done = await world.CraftInSlot(CursorRow, item =>
        {
            var rarities = r.Rarities ?? ["normal", "magic", "rare", "unique"];
            if (!rarities.Contains(item.Rarity.ToString(), StringComparer.OrdinalIgnoreCase))
            { refused = $"{item.Rarity.ToString().ToLowerInvariant()} items cannot be renamed here (setting rename.rarities)"; return null; }
            if (clear)
            {
                if (item.CustomName is not { Length: > 0 }) { refused = "it has no name of yours to take off"; return null; }
                return new CraftResult(item with { CustomName = null }, []);
            }
            if (random)
            {
                text = _items is null ? "" : Make(_items, Random.Shared, KindOf(item) ?? "default");
                if (text.Length == 0) { refused = "no name could be made (names.json)"; return null; }
            }
            given = text;
            return new CraftResult(item with { CustomName = text }, []);
        }, "namesmith rename");
        if (done is null) { await player.Commands!.Reply($"Namesmith: {refused ?? "that item could not be renamed"}."); return; }
        _log($"{Program.CharacterName(player)}: {(clear ? "name cleared" : $"item named \"{given}\"")}");
        await player.Commands!.Reply(clear ? "Namesmith: your name is off the item."
            : $"Namesmith: it is now \"{given}\"."
                + (!done.Item.Identified ? " (Identify the item to see the name.)" : ""));
    }

    async Task Samples(Player player, string[] args)
    {
        bool monster = args.Length > 0 && args[0].StartsWith("mon", StringComparison.OrdinalIgnoreCase);
        int count = args.Length > 1 && int.TryParse(args[1], out int n) ? Math.Clamp(n, 1, 20) : 8;
        var words = monster ? _monsters : _items;
        if (words is null) { await player.Commands!.Reply("Namesmith: names.json could not be read (see the server log)."); return; }
        string[] kinds = [.. words.Nouns.Keys];
        var names = Enumerable.Range(0, count).Select(_ => Make(words, Random.Shared, monster || kinds.Length == 0 ? null : kinds[Random.Shared.Next(kinds.Length)]))
            .Where(x => x.Length > 0);
        await player.Commands!.Reply($"Namesmith ({(monster ? "monsters" : "items")}): {string.Join(" | ", names)}");
    }
}
